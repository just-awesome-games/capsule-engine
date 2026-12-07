using System.Diagnostics;
using Capsule.Rendering;
using Capsule.Runtime.Platform;

namespace Capsule.Runtime;

// Paces the window's frames by the run's frame cap or by a low-latency hold before each refresh, never both.
// Under a cap, due times fall one period apart. A late wake shortens the next wait, and a frame more than a
// period late starts the schedule over instead of bursting to catch up. Under a hold, each frame starts as
// late as the frames before it leave spare. Every sleep uses the operating system's high-resolution timer
// and never spins. Times are Stopwatch ticks.
internal sealed class FramePacer(Func<long> timestamp, Action<long> sleep)
{
    // The least a frame keeps in hand for a sleep that wakes late and a frame that runs long. It keeps a quarter of
    // its own work where that is more, since a costlier frame swings further.
    private static readonly long LeastMargin = 2 * Stopwatch.Frequency / 1000;

    // How long the hold stops growing after a missed refresh, doubling up to the longest, and how long a run
    // without a miss starts that over.
    private static readonly long ShortestPause = Stopwatch.Frequency;
    private static readonly long LongestPause = 8 * Stopwatch.Frequency;

    private long _period;
    private long _due;
    private long _hold;
    private long _began;
    private long _woke;
    private long _growsFrom;
    private long _pause = ShortestPause;

    internal FramePacer()
        : this(Stopwatch.GetTimestamp, Sleep)
    {
    }

    // The ticks the next frame is held for under low-latency pacing.
    internal long Holding => _hold;

    // Sleeps for ticks on the operating system's high-resolution timer.
    internal static void Sleep(long ticks) => Sdl3.SDL_DelayNS(Nanoseconds(ticks));

    // Wide enough that a period of years cannot overflow, and nothing for a negative one.
    internal static ulong Nanoseconds(long ticks) =>
        ticks <= 0 ? 0 : (ulong)UInt128.Min((UInt128)ticks * 1_000_000_000 / (ulong)Stopwatch.Frequency, ulong.MaxValue);

    // The seconds between frames the display asks for on this frame, 0 for no wait. Unfocused, the
    // lower cap applies. Minimized, the window presents nothing and wakes at most once a step, which
    // keeps the simulation on time. The development flag uncaps every case.
    internal static double PeriodSeconds(Display display, bool focused, bool minimized, double stepSeconds, bool uncapped)
    {
        if (uncapped)
        {
            return 0;
        }

        int cap = display.MaxFrameRate;
        int unfocused = display.UnfocusedMaxFrameRate;
        if (!focused && unfocused > 0 && (cap == 0 || unfocused < cap))
        {
            cap = unfocused;
        }

        double period = cap > 0 ? 1.0 / cap : 0;

        return minimized ? Math.Max(period, stepSeconds) : period;
    }

    // The shortest time between the window's frames: the cap's period, or one refresh while each frame
    // waits for the display, whichever is longer. A refresh rate of 0 is unknown and adds nothing.
    internal static double FrameSeconds(double periodSeconds, bool waitsForRefresh, double refreshRate) =>
        waitsForRefresh && refreshRate > 0 ? Math.Max(periodSeconds, 1 / refreshRate) : periodSeconds;

    // One refresh while each frame waits for one and no cap paces it slower, and 0 otherwise, when no refresh is
    // near enough to start a frame close to.
    internal static double HoldPeriodSeconds(Display display, VSyncMode presented, bool minimized, double capPeriodSeconds)
    {
        double refresh = display.RefreshRate;
        bool waitsForRefresh = presented == VSyncMode.On && !minimized && refresh > 0;

        return display.LowLatency && waitsForRefresh && capPeriodSeconds <= 1 / refresh ? 1 / refresh : 0;
    }

    // Returns the timestamp the next frame's clock reads as its due start when held, or 0 otherwise.
    internal long Pace(long ready, long woke, double capPeriodSeconds, double holdPeriodSeconds)
    {
        if (holdPeriodSeconds > 0)
        {
            _period = 0;
            Hold(ready, woke, holdPeriodSeconds);
            return woke;
        }

        _hold = 0;
        _woke = woke;
        _began = Wait(capPeriodSeconds);
        return 0;
    }

    // Returns once this frame is due, with the timestamp it starts at. A changed period starts a new
    // schedule at once.
    internal long Wait(double periodSeconds)
    {
        long now = timestamp();
        long period = (long)(periodSeconds * Stopwatch.Frequency);
        if (period != _period)
        {
            _period = period;
            _due = now;
        }

        if (period == 0)
        {
            return now;
        }

        long remaining = _due - now;
        if (remaining > 0)
        {
            sleep(remaining);
            now = timestamp();
        }

        _due = now - _due > period ? now + period : _due + period;

        return now;
    }

    // Called once a frame with when the GPU finished it and when the display could take the next. Holds the next
    // frame for as long as the frames before it leave spare. A periodSeconds of 0 holds nothing.
    internal void Hold(long ready, long woke, double periodSeconds)
    {
        long period = (long)(periodSeconds * Stopwatch.Frequency);
        long interval = woke - _woke;
        _woke = woke;
        if (period <= 0)
        {
            _hold = 0;
            return;
        }

        long work = ready - _began;
        long spare = woke - ready;
        long margin = Math.Max(LeastMargin, work / 4);

        // A frame whose own CPU and GPU work ran past its refresh missed it with or without the hold.
        if (_hold > 0 && interval > period * 3 / 2 && work < period)
        {
            _hold /= 2;
            _pause = woke - _growsFrom > LongestPause ? ShortestPause : Math.Min(_pause * 2, LongestPause);
            _growsFrom = woke + _pause;
        }

        if (spare < margin)
        {
            _hold -= margin - spare;
        }
        else if (woke >= _growsFrom)
        {
            _hold += Math.Min((spare - margin) / 8, period / 128);
        }

        _hold = Math.Clamp(_hold, 0, Math.Max(0, period - margin - work));
        if (_hold > 0)
        {
            sleep(_hold);
        }

        _began = timestamp();
    }
}
