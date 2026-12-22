using System.Diagnostics;
using Capsule.Diagnostics;
using Capsule.Persistence;

namespace Capsule.Runtime.Persistence;

// Persists a run's save changes on its own thread, and a step never waits for the medium. Changes coalesce per name
// until the writer takes them, and only the latest lands. A batch starts at most once an interval, which bounds how
// often a slow or rate-limited medium commits. A drain starts one at once. A change the medium refuses goes back to
// pending and is retried with the next batch, which the end of the run starts at once. The thread starts at the first
// submit, and a run that never saves holds none.
internal sealed class SaveWriter : IDisposable
{
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(1);

    // How long a drain waits for the medium. A phone gives a backgrounded app about five seconds.
    private static readonly TimeSpan DefaultDrainTimeout = TimeSpan.FromSeconds(4);

    // Between two attempts at the end of the run. A virus scanner or a sync client holds a file only for a moment.
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(50);

    private readonly ISaveStorage _storage;
    private readonly long _intervalTicks;
    private readonly TimeSpan _drainTimeout;
    private readonly Lock _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly AutoResetEvent _passEnded = new(false);

    // Under _gate: what waits for the next batch, the failures the main thread has to log, and the pass counters a
    // drain waits on.
    private Dictionary<string, SaveChange> _pending = new(StringComparer.Ordinal);
    private readonly List<string> _failures = [];
    private long _passesStarted;
    private long _passesEnded;
    private bool _urgent;
    private bool _stopping;

    // The writer's own: the batch it applies, swapped with _pending, the names that landed, and the names whose
    // failure it has reported.
    private Dictionary<string, SaveChange> _batch = new(StringComparer.Ordinal);
    private readonly List<string> _applied = [];
    private readonly HashSet<string> _failing = new(StringComparer.Ordinal);
    private long _lastPass;
    private bool _commitFailing;

    private Thread? _thread;

    internal SaveWriter(ISaveStorage storage, TimeSpan? interval = null, TimeSpan? drainTimeout = null)
    {
        _storage = storage;
        _intervalTicks = (long)((interval ?? DefaultInterval).TotalSeconds * Stopwatch.Frequency);
        _drainTimeout = drainTimeout ?? DefaultDrainTimeout;
    }

    // On the main thread: hands the store's changes to the writer, stamped from the host's clock because the store in
    // Core reads none, then logs what the medium refused since.
    internal void Submit(SaveStore saves)
    {
        if (saves.IsDirty && !_stopping)
        {
            DateTimeOffset now = DateTimeOffset.Now;
            lock (_gate)
            {
                saves.Flush(_pending, now);
            }

            if (_thread is null)
            {
                _thread = new Thread(Work) { IsBackground = true, Name = "Capsule save writer" };
                _thread.Start();
            }
            else
            {
                _wake.Set();
            }
        }

        ReportFailures();
    }

    // On the main thread: starts a batch of everything pending at once and waits for it up to the drain timeout.
    // Returns whether everything landed. A change the medium refuses again stays pending.
    internal bool Drain() => Drain(DrainDeadline());

    // Drains until everything lands or the drain timeout passes, then stops the thread, warning of a loss. The writer
    // still finishes the last drain's batch after the deadline, and the events stay undisposed for it.
    public void Dispose()
    {
        if (_stopping)
        {
            return;
        }

        long deadline = DrainDeadline();
        bool landed = Drain(deadline);
        while (!landed && Stopwatch.GetTimestamp() < deadline)
        {
            Thread.Sleep(RetryDelay);
            landed = Drain(deadline);
        }

        lock (_gate)
        {
            _stopping = true;
        }

        _wake.Set();
        if (!landed)
        {
            Log.Warning($"saves were still being written {_drainTimeout.TotalSeconds:0.#} s after the run ended, and may not have landed");
            return;
        }

        _thread?.Join();
        _wake.Dispose();
        _passEnded.Dispose();
    }

    private long DrainDeadline() => Stopwatch.GetTimestamp() + (long)(_drainTimeout.TotalSeconds * Stopwatch.Frequency);

    private bool Drain(long deadline)
    {
        long target;
        lock (_gate)
        {
            // What is pending needs a batch of its own. With nothing pending, the batch in flight is the last.
            _urgent |= _pending.Count > 0;
            target = _thread is null ? 0 : _passesStarted + (_pending.Count > 0 ? 1 : 0);
        }

        _wake.Set();
        bool landed;
        while (true)
        {
            lock (_gate)
            {
                if (_passesEnded >= target)
                {
                    // A batch refused slowly is tried again at once, and is in flight again by now.
                    landed = _pending.Count == 0 && _passesEnded == _passesStarted;
                    break;
                }
            }

            long remaining = deadline - Stopwatch.GetTimestamp();
            if (remaining <= 0 || !_passEnded.WaitOne(TimeSpan.FromSeconds((double)remaining / Stopwatch.Frequency)))
            {
                ReportFailures();
                return false;
            }
        }

        ReportFailures();
        return landed;
    }

    private void ReportFailures()
    {
        lock (_gate)
        {
            foreach (string failure in _failures)
            {
                Log.Warning(failure);
            }

            _failures.Clear();
        }
    }

    private void Work()
    {
        while (true)
        {
            long started = 0;
            int wait;
            lock (_gate)
            {
                if (_stopping && !_urgent)
                {
                    return;
                }

                wait = Wait();
                if (wait == 0)
                {
                    (_batch, _pending) = (_pending, _batch);
                    _urgent = false;
                    started = ++_passesStarted;
                }
            }

            if (wait != 0)
            {
                _wake.WaitOne(wait);
                continue;
            }

            _lastPass = Stopwatch.GetTimestamp();
            Pass();

            // What did not land goes back under anything submitted since, which is newer.
            lock (_gate)
            {
                foreach ((string name, SaveChange newer) in _pending)
                {
                    SaveChange.Merge(_batch, name, newer);
                }

                (_batch, _pending) = (_pending, _batch);
                _batch.Clear();
                _passesEnded = started;
            }

            _passEnded.Set();
        }
    }

    // Under _gate: milliseconds until the next batch may start, 0 for now, or infinite with nothing pending.
    private int Wait()
    {
        if (_pending.Count == 0)
        {
            return Timeout.Infinite;
        }

        if (_urgent || _passesStarted == 0)
        {
            return 0;
        }

        long remaining = _lastPass + _intervalTicks - Stopwatch.GetTimestamp();
        return remaining <= 0 ? 0 : (int)Math.Ceiling(remaining * 1000.0 / Stopwatch.Frequency);
    }

    // Applies the batch and commits it, leaving in the batch only what did not land. A change that is retried is
    // applied whole again, and every step of it does nothing when it already landed.
    private void Pass()
    {
        _applied.Clear();
        foreach ((string name, SaveChange change) in _batch)
        {
            try
            {
                Apply(name, change);
                _applied.Add(name);
            }
            catch (Exception failure)
            {
                Fail(name, $"save '{name}' could not be persisted, and is retried with the next batch: {failure.Message}");
            }
        }

        try
        {
            _storage.Commit();
        }
        catch (Exception failure)
        {
            if (!_commitFailing)
            {
                _commitFailing = true;
                Report($"saves could not be committed, and are retried with the next batch: {failure.Message}");
            }

            return;
        }

        _commitFailing = false;
        foreach (string name in _applied)
        {
            _batch.Remove(name);
            _failing.Remove(name);
        }
    }

    private void Apply(string name, SaveChange change)
    {
        if (change.SetAside)
        {
            _storage.SetAside(name);
        }

        if (change.Document is null || change.Fresh)
        {
            _storage.Delete(name);
        }

        if (change.Document is { } document)
        {
            _storage.Persist(name, document, change.Metadata);
        }
    }

    // Reports a name's failure once until it lands again.
    private void Fail(string name, string message)
    {
        if (_failing.Add(name))
        {
            Report(message);
        }
    }

    private void Report(string message)
    {
        lock (_gate)
        {
            _failures.Add(message);
        }
    }
}
