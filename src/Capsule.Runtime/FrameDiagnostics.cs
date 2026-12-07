using System.Collections.Concurrent;
using System.Diagnostics;
using Capsule.Diagnostics;

namespace Capsule.Runtime;

// Host timing capture written as the CSV EngineBuilder.WithFrameDiagnostics documents. The gen-0
// count is cumulative, and a window of rows reads its own collections as a difference. A row's
// interval and allocations cover the same span, from its frame's start to the next frame's, which
// closes the row. The last row closes at disposal. The host begins and ends each update on Clock
// before it calls BeginUpdate and EndUpdate here.
internal sealed class FrameDiagnostics : IDisposable
{
    // Rows fill one of two buffers. A full buffer is handed to the writer thread and the other takes
    // over. The frame path writes the file once, for the boot trace on the first frame, and never
    // waits on the disk unless the writer falls a full buffer behind. An ungraceful kill loses at most
    // the buffer being filled and the buffer being written.
    internal const int FlushEvery = 300;

    private readonly TextWriter _writer;

    // One row's text, reused so writing a frame's row allocates nothing.
    private readonly char[] _row = new char[192];
    private readonly long[] _stages;
    private readonly long _exitAfterTicks;
    private readonly Func<long> _timestamp;

    // The process's allocation estimate. A thread ending elsewhere can hold it back by its unused
    // allocation, which no test can rule out.
    private readonly Func<long> _processAllocated;

    // Buffers move from _free to the frame path, full to _full, and back to _free once written. One
    // writer thread drains _full in order, which is the order the frames were closed in.
    private readonly BlockingCollection<Row[]> _free = new(boundedCapacity: 2);
    private readonly BlockingCollection<Row[]> _full = new(boundedCapacity: 2);
    private readonly Thread _writerThread;
    private Row[] _rows;

    // The writer thread's failure, which the frame path logs once. The thread then drops what it is handed,
    // and the frame path writes nothing more.
    private string? _fault;
    private bool _failed;
    private bool _framesEnded;

    private int _count;
    private long _sectionStart;

    // The drawn frame whose row waits for the next frame's start, and where its spans began.
    private bool _open;
    private long _frameStart;
    private long _frameAllocated;
    private long _frameProcessAllocated;
    private Row _frame;

    // The frame in progress, which becomes the open one once it draws, or at the next frame's start when it
    // draws nothing.
    private bool _updating;
    private long _updateStart;
    private long _updateAllocated;
    private long _updateProcessAllocated;
    private double _updateMs;
    private double _viewMs;
    private int _steps;
    private long _tick;
    private long _updatedTextureBytes;

    // The frames' update times, which the host begins and ends.
    internal FrameClock Clock { get; }

    // Whether seconds can bound a capture. NaN passes every comparison-based guard and an infinite budget
    // never binds.
    internal static bool IsExitAfter(double seconds) => double.IsFinite(seconds) && seconds > 0d;

    // builderEntered is the timestamp taken when the builder was created, the trace's first stage.
    internal FrameDiagnostics(string path, long builderEntered, double? exitAfterSeconds, Func<long> timestamp, Func<long>? processAllocated = null)
        : this(OpenWriter(path), builderEntered, exitAfterSeconds, timestamp, processAllocated)
    {
    }

    // The capture owns writer and disposes it.
    internal FrameDiagnostics(TextWriter writer, long builderEntered, double? exitAfterSeconds, Func<long> timestamp, Func<long>? processAllocated = null)
    {
        _stages = [builderEntered, -1, -1, -1, -1, -1];
        // A positive duration under one tick still binds. Zero is no budget.
        _exitAfterTicks = exitAfterSeconds is { } seconds ? Math.Max(1L, (long)(seconds * Stopwatch.Frequency)) : 0;
        _timestamp = timestamp;
        _processAllocated = processAllocated ?? (static () => GC.GetTotalAllocatedBytes(precise: false));
        Clock = new FrameClock(timestamp);
        _writer = writer;

        _rows = new Row[FlushEvery];
        _free.Add(new Row[FlushEvery]);

        _writerThread = new Thread(WriteFullBuffers) { IsBackground = true, Name = "capsule-frame-diagnostics" };
        _writerThread.Start();
    }

    // A boot stage, in the order boot passes through them and the trace writes them. The first is the
    // builder's entry, passed in. BeginUpdate takes FirstUpdate, and EndDraw takes FirstDraw as the first
    // frame's recording ends, before it is submitted.
    internal enum Stage
    {
        BuilderEntered,
        HostConstructed,
        DeviceReady,
        SceneAssetsLoaded,
        FirstUpdate,
        FirstDraw,
    }

    // Timestamps stage, keeping the first crossing of it.
    internal void Mark(Stage stage)
    {
        int index = (int)stage;
        if (_stages[index] < 0)
        {
            _stages[index] = _timestamp();
        }
    }

    // Closes the previous frame's row at this frame's start.
    internal void BeginUpdate()
    {
        long now = Clock.Start;
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long processAllocated = _processAllocated();

        // The first update is the trace's last stage before the draw it feeds.
        if (_stages[(int)Stage.FirstUpdate] < 0)
        {
            _stages[(int)Stage.FirstUpdate] = now;
        }

        OpenUndrawn();
        Close(now, allocated, processAllocated);

        _updating = true;
        _updateStart = now;
        _updateAllocated = allocated;
        _updateProcessAllocated = processAllocated;
    }

    // tick: The run's tick once the update's steps ran, the state the frame shows. textureBytes: the
    // device memory every texture held then, which a frame that draws nothing reports.
    internal void EndUpdate(long tick, long textureBytes = 0)
    {
        _updateMs = FrameClock.Milliseconds(Clock.UpdateEnd - Clock.Start);
        _steps = Clock.Steps;
        _tick = tick;
        _updatedTextureBytes = textureBytes;
    }

    // Opens the frame's build, the first read of the view after a step, which BeginDraw closes.
    internal void BeginView() => _sectionStart = _timestamp();

    internal void BeginDraw()
    {
        long now = _timestamp();
        _viewMs = FrameClock.Milliseconds(now - _sectionStart);
        _sectionStart = now;
    }

    // Ends the frame's sections, leaving its row open for the next frame's start, and returns whether the
    // run's time budget is spent. uploadBytes is what the frame's recording uploaded of its sprite instances,
    // and textureBytes the device memory every texture held once it was recorded.
    internal bool EndDraw(int uploadBytes = 0, long textureBytes = 0)
    {
        long now = _timestamp();
        Open(_viewMs, FrameClock.Milliseconds(now - _sectionStart), uploadBytes, textureBytes);

        if (_stages[^1] < 0)
        {
            _stages[^1] = now;

            // Written after the frame's own timestamps are taken. Resolving the process start costs
            // milliseconds, which then land on the first interval and not on the trace.
            try
            {
                WriteBootTrace();
            }
            catch (IOException failure)
            {
                Fail(failure);
                ReportFault();
            }
        }

        return Spent(now);
    }

    // Whether the run's time budget is spent, asked by a frame that draws nothing. The budget runs
    // from the first drawn frame.
    internal bool Expired => Spent(_timestamp());

    private bool Spent(long now) => _exitAfterTicks > 0 && _stages[^1] >= 0 && now - _stages[^1] >= _exitAfterTicks;

    // Closes the open row at now and writes nothing. The window host calls it as it quits. The run's end and
    // the window's close then cost no frame.
    internal void EndFrames()
    {
        if (_framesEnded)
        {
            return;
        }

        _framesEnded = true;
        OpenUndrawn();
        Close(_timestamp(), GC.GetAllocatedBytesForCurrentThread(), _processAllocated());
    }

    // Every full buffer is written before the partial one. A graceful exit loses nothing and the rows
    // stay in frame order.
    public void Dispose()
    {
        EndFrames();
        _full.CompleteAdding();
        _writerThread.Join();
        if (!_failed)
        {
            try
            {
                Write(_rows, _count);
            }
            catch (IOException failure)
            {
                Fail(failure);
            }
        }

        ReportFault();

        // A writer that failed can fail again as it closes, and its failure is already logged.
        try
        {
            _writer.Dispose();
        }
        catch (IOException) when (_failed)
        {
        }

        _free.Dispose();
        _full.Dispose();
    }

    // This is not the frame's thread. It must not crash, and the frame path logs the failure. It goes on
    // handing buffers back, which keeps the frame path from waiting on one.
    private void WriteFullBuffers()
    {
        foreach (Row[] rows in _full.GetConsumingEnumerable())
        {
            if (!_failed)
            {
                try
                {
                    Write(rows, rows.Length);
                }
                catch (Exception failure)
                {
                    Fail(failure);
                }
            }

            _free.Add(rows);
        }
    }

    private static StreamWriter OpenWriter(string path)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
        }

        return new StreamWriter(path, append: false) { AutoFlush = false };
    }

    // Ends the capture. The frame thread logs the failure once, at its next report.
    private void Fail(Exception failure)
    {
        _failed = true;
        Volatile.Write(ref _fault, $"frame diagnostics: writing the capture failed, and it stops here. {failure.Message}");
    }

    private void ReportFault()
    {
        if (Interlocked.Exchange(ref _fault, null) is { } fault)
        {
            Log.Warning(fault);
        }
    }

    // The Stopwatch timestamp the process began at. StartTime is local wall clock and the markers
    // are a monotonic counter. The two are anchored once.
    private static long ProcessStartTimestamp()
    {
        using Process process = Process.GetCurrentProcess();
        double elapsedSeconds = (DateTime.Now - process.StartTime).TotalSeconds;

        return Stopwatch.GetTimestamp() - (long)(elapsedSeconds * Stopwatch.Frequency);
    }

    // Called on the first frame, before any row reaches the writer thread. One thread touches the
    // writer at a time.
    private void WriteBootTrace()
    {
        long processStart = ProcessStartTimestamp();

        _writer.WriteLine("# capsule boot trace: milliseconds since process start");
        for (int i = 0; i < _stages.Length; i++)
        {
            // A headless run has no device and loads no media, and never crosses those stages.
            if (_stages[i] < 0)
            {
                continue;
            }

            // The stage's name in camel case, such as builderEntered.
            string name = ((Stage)i).ToString();
            NumberText stage = new(_row);
            stage.Add("# ");
            stage.Add([char.ToLowerInvariant(name[0])]);
            stage.Add(name.AsSpan(1));
            stage.Add(",");
            stage.Add(FrameClock.Milliseconds(_stages[i] - processStart), "F3");
            _writer.WriteLine(stage.Written);
        }

        _writer.WriteLine("tick,intervalMs,updateMs,viewMs,drawMs,steps,gen0,bytes,processBytes,heapBytes,uploadBytes,textureBytes");
        _writer.Flush();
    }

    // Opens the row of the frame in progress, its sections timed.
    private void Open(double viewMs, double drawMs, int uploadBytes, long textureBytes)
    {
        _frame = new Row(
            _tick,
            0,
            _updateMs,
            viewMs,
            drawMs,
            _steps,
            GC.CollectionCount(0),
            0,
            0,
            GC.GetTotalMemory(forceFullCollection: false),
            uploadBytes,
            textureBytes);
        _frameStart = _updateStart;
        _frameAllocated = _updateAllocated;
        _frameProcessAllocated = _updateProcessAllocated;
        _open = true;
        _updating = false;
    }

    // Opens the row of an update that drew nothing, such as a minimized or exiting frame, with no view or
    // draw. Rows start at the first drawn frame, whose boot trace and header precede them.
    private void OpenUndrawn()
    {
        if (!_updating)
        {
            return;
        }

        _updating = false;
        if (_stages[^1] >= 0)
        {
            Open(0, 0, 0, _updatedTextureBytes);
        }
    }

    // Writes the open row, its spans ending at now, and hands a full buffer to the writer, first logging what
    // the writer met with the last one.
    private void Close(long now, long allocated, long processAllocated)
    {
        if (!_open)
        {
            return;
        }

        _rows[_count++] = _frame with
        {
            IntervalMs = FrameClock.Milliseconds(now - _frameStart),
            Bytes = allocated - _frameAllocated,
            ProcessBytes = processAllocated - _frameProcessAllocated,
        };
        _open = false;

        // A buffer the quit's row fills stays for Dispose to write. The quit never waits on the writer.
        if (_count == FlushEvery && !_framesEnded)
        {
            ReportFault();
            _full.Add(_rows);
            _rows = _free.Take();
            _count = 0;
        }
    }

    private void Write(Row[] rows, int count)
    {
        for (int i = 0; i < count; i++)
        {
            Row row = rows[i];
            NumberText line = new(_row);
            line.Add(row.Tick);
            line.Add(",");
            line.Add(row.IntervalMs, "F3");
            line.Add(",");
            line.Add(row.UpdateMs, "F3");
            line.Add(",");
            line.Add(row.ViewMs, "F3");
            line.Add(",");
            line.Add(row.DrawMs, "F3");
            line.Add(",");
            line.Add(row.Steps);
            line.Add(",");
            line.Add(row.Gen0);
            line.Add(",");
            line.Add(row.Bytes);
            line.Add(",");
            line.Add(row.ProcessBytes);
            line.Add(",");
            line.Add(row.HeapBytes);
            line.Add(",");
            line.Add(row.UploadBytes);
            line.Add(",");
            line.Add(row.TextureBytes);
            _writer.WriteLine(line.Written);
        }

        _writer.Flush();
    }

    private readonly record struct Row(
        long Tick,
        double IntervalMs,
        double UpdateMs,
        double ViewMs,
        double DrawMs,
        int Steps,
        int Gen0,
        long Bytes,
        long ProcessBytes,
        long HeapBytes,
        int UploadBytes,
        long TextureBytes);
}

// One host frame's sample, in wall-clock milliseconds from its start to the next frame's, and the fixed steps
// it ran.
internal readonly record struct FrameSample(double IntervalMs, double UpdateMs, double DrawMs, int Steps);

// Times each host frame's update, which frame diagnostics write and the overlay's frame pane shows. The host
// reads the clock here twice a frame, and only a development build makes one.
internal sealed class FrameClock(Func<long> timestamp)
{
    // When the frame in progress began, and when its update ended.
    internal long Start { get; private set; }

    internal long UpdateEnd { get; private set; }

    internal int Steps { get; private set; }

    // The frames begun so far.
    internal long Frames { get; private set; }

    // The frame the latest BeginUpdate closed, zero until a second frame begins.
    internal FrameSample Last { get; private set; }

    // lastDrawMs is the cost of the last frame's draw, which the host measured.
    internal void BeginUpdate(double lastDrawMs)
    {
        long now = timestamp();
        if (Frames > 0)
        {
            Last = new FrameSample(Milliseconds(now - Start), Milliseconds(UpdateEnd - Start), lastDrawMs, Steps);
        }

        Start = now;
        Frames++;
    }

    // steps: The fixed steps the update ran, zero on a frame that had not accumulated one.
    internal void EndUpdate(int steps)
    {
        UpdateEnd = timestamp();
        Steps = steps;
    }

    internal static double Milliseconds(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
}
