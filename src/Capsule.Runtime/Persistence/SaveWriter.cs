using System.Diagnostics;
using Capsule.Diagnostics;
using Capsule.Persistence;

namespace Capsule.Runtime.Persistence;

// Persists a run's save changes on its own thread, and a step never waits for the medium. Changes coalesce per name
// until the writer takes them, and only the latest lands. A batch starts at most once an interval, which bounds how
// often a slow or rate-limited medium commits. A drain starts one at once. A change the medium refuses goes back to
// pending and is retried with the next batch. The thread starts at the first submit, and a run that never saves holds
// none.
internal sealed class SaveWriter : IDisposable
{
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(1);

    // How long a drain waits for the medium. A phone gives a backgrounded app about five seconds.
    private static readonly TimeSpan DefaultDrainTimeout = TimeSpan.FromSeconds(4);

    private readonly ISaveStorage _storage;
    private readonly long _intervalTicks;
    private readonly TimeSpan _drainTimeout;
    private readonly Lock _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly AutoResetEvent _passEnded = new(false);
    private readonly Action<string, SaveChange> _submit;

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
        _submit = Merge;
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
                saves.Flush(_submit, now);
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
    // Returns whether it ended in time. A change the medium refuses again stays pending.
    internal bool Drain() => Drain(stop: false);

    // Drains and stops the thread, warning when the medium did not finish in time. The writer still finishes the
    // drain's batch after the deadline, and the events stay undisposed for it.
    public void Dispose()
    {
        if (_stopping)
        {
            return;
        }

        bool drained = Drain(stop: true);
        _wake.Set();
        if (!drained)
        {
            Log.Warning($"saves were still being written {_drainTimeout.TotalSeconds:0.#} s after the run ended, and may not have landed");
            return;
        }

        _thread?.Join();
        _wake.Dispose();
        _passEnded.Dispose();
    }

    // A stop is taken with the drain's target, and a stopping writer starts no batch but the one a drain owes.
    private bool Drain(bool stop)
    {
        long target;
        lock (_gate)
        {
            _stopping |= stop;

            // What is pending needs a batch of its own. With nothing pending, the batch in flight is the last.
            _urgent |= _pending.Count > 0;
            target = _thread is null ? 0 : _passesStarted + (_pending.Count > 0 ? 1 : 0);
        }

        _wake.Set();
        long deadline = Stopwatch.GetTimestamp() + (long)(_drainTimeout.TotalSeconds * Stopwatch.Frequency);
        while (true)
        {
            lock (_gate)
            {
                if (_passesEnded >= target)
                {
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
        return true;
    }

    // Under _gate.
    private void Merge(string name, SaveChange change) =>
        _pending[name] = _pending.TryGetValue(name, out SaveChange older) ? Supersede(older, change) : change;

    // A newer change of a name replaces the older one, keeping a set-aside the older still owes, and a write after a
    // delete still owed starts a new document.
    private static SaveChange Supersede(SaveChange older, SaveChange newer) =>
        newer with
        {
            SetAside = newer.SetAside || older.SetAside,
            Fresh = newer.Fresh || older.Fresh || older.Document is null,
        };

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
                foreach ((string name, SaveChange change) in _batch)
                {
                    _pending[name] = _pending.TryGetValue(name, out SaveChange newer) ? Supersede(change, newer) : change;
                }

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
