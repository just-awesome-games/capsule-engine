using System.Diagnostics;
using System.Globalization;
using Capsule.Runtime;

namespace Capsule.Tests.Runtime;

// The CSV is a documented contract: a commented boot trace, then a header, then a row per frame.
// Nothing here needs a window or a device. A row's thread bytes read the test thread's own counter. Its process
// bytes read a counter the spec advances, since another thread ending can hold the process's estimate back.
public sealed class FrameDiagnosticsTests
{
    internal const string Header = "tick,intervalMs,updateMs,viewMs,drawMs,steps,gen0,bytes,processBytes,heapBytes,uploadBytes,textureBytes";

    private static readonly string[] BootStages =
        ["builderEntered", "hostConstructed", "deviceReady", "sceneAssetsLoaded", "firstUpdate", "firstDraw"];

    // Every stage is timestamped before the first draw. Each is a millisecond count that grew
    // over the boot. A negative or unordered one means a stage went unmarked.
    [Fact]
    public void TheBootTrace_PrecedesTheHeaderAndNamesEveryStageOnceInNonDecreasingMilliseconds()
    {
        using Capture capture = new();
        Assert.False(capture.Frame());

        string[] lines = capture.ReadLines();
        int header = Array.IndexOf(lines, Header);

        Assert.InRange(header, 1, lines.Length - 1);
        Assert.All(lines[..header], line => Assert.StartsWith("# ", line, StringComparison.Ordinal));

        string[][] stages = [.. lines[1..header].Select(line => line[2..].Split(','))];
        double[] milliseconds = [.. stages.Select(stage => double.Parse(stage[1], CultureInfo.InvariantCulture))];

        Assert.Equal(BootStages, stages.Select(stage => stage[0]));
        Assert.Equal(milliseconds.Order(), milliseconds);
        Assert.All(milliseconds, stage => Assert.InRange(stage, 0d, TimeSpan.FromHours(1).TotalMilliseconds));
    }

    // `--frames artifacts/run.csv` on a fresh clone names a directory nothing has made yet, as a
    // frame capture's path may.
    [Fact]
    public void ACapture_CreatesTheDirectoryItsPathNames()
    {
        using TempWorkspace workspace = new("capsule-diagnostics-");
        string path = Path.Combine(workspace.Root, "nested", "deeper", "frames.csv");

        using (FrameDiagnostics diagnostics = new(path, Stopwatch.GetTimestamp(), exitAfterSeconds: null, Stopwatch.GetTimestamp))
        {
            diagnostics.Clock.BeginUpdate(lastDrawMs: 0);
            diagnostics.BeginUpdate();
            diagnostics.Clock.EndUpdate(steps: 1);
            diagnostics.EndUpdate(tick: 1);
            diagnostics.BeginView();
            diagnostics.BeginDraw();
            diagnostics.EndDraw();
        }

        Assert.True(File.Exists(path));
    }

    // Full buffers are written by a thread the frame never waits on and the last, partial one at
    // exit. Every frame must come out, in frame order, with the steps it ran, the tick they reached
    // and the collection count so far, which never goes down.
    [Fact]
    public void Dispose_WritesEveryFrameInOrder()
    {
        const int frames = 650;

        using Capture capture = new();
        for (int i = 0; i < frames; i++)
        {
            capture.Frame(steps: i % 5);
        }

        string[] rows = capture.ReadLines().Where(IsRow).ToArray();

        Assert.Equal(frames, rows.Length);
        int[] steps = [.. Enumerable.Range(0, frames).Select(i => i % 5)];
        Assert.Equal(steps, rows.Select(row => int.Parse(row.Split(',')[5], CultureInfo.InvariantCulture)));
        Assert.Equal(steps.Select((_, i) => (long)steps[..(i + 1)].Sum()), rows.Select(row => long.Parse(row.Split(',')[0], CultureInfo.InvariantCulture)));
        Assert.All(rows, row => Assert.Equal(Header.Split(',').Length, row.Split(',').Length));

        int[] gen0 = rows.Select(row => int.Parse(row.Split(',')[6], CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(gen0.Order(), gen0);
        Assert.InRange(gen0[0], 0, int.MaxValue);
    }

    // A row times the update, the view's build and the submission apart. Its interval and its
    // allocations run from its frame's start to the next frame's. A frame's row holds what it allocated
    // after its draw, and the last row closes when the capture does. It carries the bytes its recording uploaded
    // and the texture bytes the device held.
    [Fact]
    public void ARow_TimesEachSectionApartAndCountsTheBytesAllocatedUntilTheNextFrame()
    {
        ManualClock clock = new();
        long processAllocated = 0;
        using Capture capture = new(clock: clock, processAllocated: () => processAllocated);

        capture.Frame(updateSeconds: 0.001, viewSeconds: 0.002, drawSeconds: 0.004, uploadBytes: 4096, textureBytes: 1 << 26);
        byte[] allocated = new byte[100_000];
        processAllocated += allocated.Length;
        capture.Frame();
        GC.KeepAlive(allocated);

        string[][] rows = [.. capture.ReadLines().Where(IsRow).Select(static row => row.Split(','))];

        Assert.Equal(["7.000", "1.000", "2.000", "4.000"], rows[0][1..5]);
        Assert.InRange(long.Parse(rows[0][7], CultureInfo.InvariantCulture), allocated.Length, long.MaxValue);
        Assert.Equal("100000", rows[0][8]);
        Assert.InRange(long.Parse(rows[0][9], CultureInfo.InvariantCulture), 1, long.MaxValue);
        Assert.Equal("4096", rows[0][10]);
        Assert.Equal("67108864", rows[0][11]);
        Assert.Equal("0.000", rows[1][1]);
        Assert.InRange(long.Parse(rows[1][7], CultureInfo.InvariantCulture), 0, allocated.Length - 1);
        Assert.Equal("0", rows[1][8]);
    }

    // The window host ends the frames as it quits. What the run allocates after that, as its end and the
    // window's close do, is no row's cost.
    [Fact]
    public void EndFrames_LeavesWhatFollowsOutOfTheLastRow()
    {
        using Capture capture = new();
        capture.Frame();
        capture.EndFrames();
        byte[] allocated = new byte[100_000];

        string[][] rows = [.. capture.ReadLines().Where(IsRow).Select(static row => row.Split(','))];
        GC.KeepAlive(allocated);

        Assert.InRange(long.Parse(Assert.Single(rows)[7], CultureInfo.InvariantCulture), 0, allocated.Length - 1);
    }

    // A last row that fills a buffer at the quit stays with the capture, which still writes every row in order.
    [Fact]
    public void EndFrames_OnAFullBuffer_KeepsEveryRow()
    {
        using Capture capture = new();
        for (int i = 0; i < FrameDiagnostics.FlushEvery * 2; i++)
        {
            capture.Frame();
        }

        capture.EndFrames();

        Assert.Equal(FrameDiagnostics.FlushEvery * 2, capture.ReadLines().Count(IsRow));
    }

    // A minimized or exiting frame updates and draws nothing. Its row keeps the run's ticks, allocations and
    // texture memory whole with no view or submission, and the capture's close ends one as the next frame's
    // start would. Rows start at the first drawn frame, which writes the boot trace and the header.
    [Fact]
    public void AFrameThatDrawsNothing_WritesARowWithNoViewOrSubmission()
    {
        ManualClock clock = new();
        using Capture capture = new(clock: clock);

        capture.Update(steps: 1);
        capture.Frame(viewSeconds: 0.002, drawSeconds: 0.004, textureBytes: 64);
        capture.Update(steps: 2, textureBytes: 64);
        capture.Frame(viewSeconds: 0.002, drawSeconds: 0.004, textureBytes: 48);
        capture.Update(steps: 3, textureBytes: 32);

        string[][] rows = [.. capture.ReadLines().Where(IsRow).Select(static row => row.Split(','))];

        Assert.Equal(["2", "4", "5", "8"], rows.Select(static row => row[0]));
        Assert.Equal(["2.000", "0.000", "2.000", "0.000"], rows.Select(static row => row[3]));
        Assert.Equal(["4.000", "0.000", "4.000", "0.000"], rows.Select(static row => row[4]));
        Assert.Equal(["64", "64", "48", "32"], rows.Select(static row => row[11]));
    }

    [Fact]
    public void EndDraw_ReportsTheBudgetSpentOnceTheDurationHasElapsedSinceTheFirstFrame()
    {
        ManualClock clock = new();
        using Capture capture = new(exitAfterSeconds: 0.05, clock);

        Assert.False(capture.Frame());
        clock.Advance(0.049);
        Assert.False(capture.Frame());
        clock.Advance(0.001);
        Assert.True(capture.Frame());
    }

    // Regression: a duration under one timer tick truncated to zero ticks, which read as no budget.
    [Fact]
    public void EndDraw_ReportsABudgetShorterThanOneTimerTickOnceATickHasPassed()
    {
        ManualClock clock = new();
        using Capture capture = new(exitAfterSeconds: 1e-12, clock);

        Assert.False(capture.Frame());
        clock.Advance(2.0 / Stopwatch.Frequency);
        Assert.True(capture.Frame());
    }

    // A minimized window draws nothing and asks between frames instead. The budget still runs from the
    // first drawn frame.
    [Fact]
    public void Expired_ReportsTheBudgetSpentWithoutADrawOnceTheFirstFrameHasDrawn()
    {
        ManualClock clock = new();
        using Capture capture = new(exitAfterSeconds: 0.05, clock);

        clock.Advance(0.05);
        Assert.False(capture.Expired);
        capture.Frame();
        clock.Advance(0.05);
        Assert.True(capture.Expired);
    }

    private static bool IsRow(string line) => line.Length > 0 && char.IsAsciiDigit(line[0]);

    /// <summary>One capture in a temp file, driven the way the host drives it.</summary>
    private sealed class Capture : IDisposable
    {
        private readonly TempWorkspace _workspace = new("capsule-diagnostics-");
        private readonly string _path;
        private readonly ManualClock? _clock;

        private FrameDiagnostics? _diagnostics;
        private long _tick;

        internal Capture(double? exitAfterSeconds = null, ManualClock? clock = null, Func<long>? processAllocated = null)
        {
            _path = _workspace.PathTo("frames.csv");
            _clock = clock;
            _diagnostics = clock is null
                ? new FrameDiagnostics(_path, Stopwatch.GetTimestamp(), exitAfterSeconds, Stopwatch.GetTimestamp)
                : new FrameDiagnostics(_path, clock.Timestamp, exitAfterSeconds, clock.Read, processAllocated);

            // The host marks each of these before it submits a frame. The rest are taken here.
            _diagnostics.Mark(FrameDiagnostics.Stage.HostConstructed);
            _diagnostics.Mark(FrameDiagnostics.Stage.DeviceReady);
            _diagnostics.Mark(FrameDiagnostics.Stage.SceneAssetsLoaded);
        }

        /// <summary>
        /// Runs one frame that stepped <paramref name="steps"/> times, spending the given seconds of a manual clock in
        /// each section, with <paramref name="uploadBytes"/> uploaded and <paramref name="textureBytes"/> held, and returns
        /// whether the run's time budget is spent.
        /// </summary>
        internal bool Frame(int steps = 1, double updateSeconds = 0, double viewSeconds = 0, double drawSeconds = 0, int uploadBytes = 0, long textureBytes = 0)
        {
            FrameDiagnostics diagnostics = _diagnostics ?? throw new InvalidOperationException("The capture is closed.");

            diagnostics.Clock.BeginUpdate(lastDrawMs: 0);
            diagnostics.BeginUpdate();
            _clock?.Advance(updateSeconds);
            _tick += steps;
            diagnostics.Clock.EndUpdate(steps);
            diagnostics.EndUpdate(_tick);
            diagnostics.BeginView();
            _clock?.Advance(viewSeconds);
            diagnostics.BeginDraw();
            _clock?.Advance(drawSeconds);

            return diagnostics.EndDraw(uploadBytes, textureBytes);
        }

        /// <summary>Runs one frame that stepped <paramref name="steps"/> times and drew nothing, as a minimized window's does.</summary>
        internal void Update(int steps, long textureBytes = 0)
        {
            FrameDiagnostics diagnostics = _diagnostics ?? throw new InvalidOperationException("The capture is closed.");

            diagnostics.Clock.BeginUpdate(lastDrawMs: 0);
            diagnostics.BeginUpdate();
            _tick += steps;
            diagnostics.Clock.EndUpdate(steps);
            diagnostics.EndUpdate(_tick, textureBytes);
        }

        internal bool Expired => (_diagnostics ?? throw new InvalidOperationException("The capture is closed.")).Expired;

        internal void EndFrames() => _diagnostics?.EndFrames();

        internal void Close()
        {
            _diagnostics?.Dispose();
            _diagnostics = null;
        }

        /// <summary>Ends the capture, which closes the file the writer held, and reads what it wrote.</summary>
        internal string[] ReadLines()
        {
            Close();

            return File.ReadAllLines(_path);
        }

        public void Dispose()
        {
            Close();
            _workspace.Dispose();
        }
    }
}
