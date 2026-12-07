using System.Diagnostics;
using Capsule.Rendering;
using Capsule.Runtime;
using Capsule.Scenes;

namespace Capsule.Tests.Runtime;

public sealed class FramePacerTests
{
    private const double FiftyAFrame = 1.0 / 50;
    private const double SixtyAFrame = 1.0 / 60;
    private static readonly long Millisecond = Stopwatch.Frequency / 1000;
    private static readonly long Refresh = (long)(SixtyAFrame * Stopwatch.Frequency);

    // Every wake lands late, as a sleep does. The due times still fall one period apart, and no frame
    // drifts more than a millisecond from its place on the schedule.
    [Fact]
    public void Wait_HoldsTheCapsRateThoughEveryWakeRunsLate()
    {
        long now = 0;
        FramePacer pacer = new(() => now, sleep => now += sleep + (Millisecond * 7 / 10));

        long first = pacer.Wait(FiftyAFrame);
        for (int frame = 1; frame <= 100; frame++)
        {
            now += 5 * Millisecond;
            long started = pacer.Wait(FiftyAFrame);

            Assert.InRange(started - first, (frame * 20 * Millisecond) - Millisecond, (frame * 20 * Millisecond) + Millisecond);
        }
    }

    // A frame that ran long starts the schedule over. The frame after it keeps the cap's spacing instead
    // of running at once to make up the lost time.
    [Fact]
    public void Wait_StartsANewScheduleAfterAStallInsteadOfBursting()
    {
        long now = 0;
        FramePacer pacer = new(() => now, sleep => now += sleep);

        pacer.Wait(FiftyAFrame);
        now += 100 * Millisecond;
        long resumed = pacer.Wait(FiftyAFrame);
        long next = pacer.Wait(FiftyAFrame);

        Assert.Equal(100 * Millisecond, resumed);
        Assert.Equal(20 * Millisecond, next - resumed);
    }

    [Theory]
    [InlineData(true, false, 144, 30, false, 144)]
    [InlineData(false, false, 144, 30, false, 30)]
    [InlineData(false, false, 20, 30, false, 20)]
    [InlineData(false, false, 0, 0, false, 0)]
    [InlineData(false, true, 0, 0, false, 60)]
    [InlineData(false, true, 0, 30, false, 30)]
    [InlineData(false, true, 144, 30, true, 0)]
    public void PeriodSeconds_TakesTheLowerCapUnfocusedWakesAtMostOnceAStepMinimizedAndUncapsForTheFlag(
        bool focused, bool minimized, int maxFrameRate, int unfocusedMaxFrameRate, bool uncapped, int framesPerSecond)
    {
        Display display = new() { MaxFrameRate = maxFrameRate, UnfocusedMaxFrameRate = unfocusedMaxFrameRate };

        double period = FramePacer.PeriodSeconds(display, focused, minimized, 1.0 / 60, uncapped);

        Assert.Equal(framesPerSecond == 0 ? 0 : 1.0 / framesPerSecond, period, 12);
    }

    // A frame that waits for the display lasts at least one refresh, whatever its cap. An unknown
    // refresh rate adds nothing.
    [Theory]
    [InlineData(0, true, 60, 60)]
    [InlineData(240, true, 60, 60)]
    [InlineData(30, true, 60, 30)]
    [InlineData(0, false, 60, 0)]
    [InlineData(144, false, 60, 144)]
    [InlineData(0, true, 0, 0)]
    public void FrameSeconds_IsTheLongerOfTheCapsPeriodAndARefreshTheFrameWaitsFor(
        int capFramesPerSecond, bool waitsForRefresh, double refreshRate, int framesPerSecond)
    {
        double period = FramePacer.FrameSeconds(capFramesPerSecond == 0 ? 0 : 1.0 / capFramesPerSecond, waitsForRefresh, refreshRate);

        Assert.Equal(framesPerSecond == 0 ? 0 : 1.0 / framesPerSecond, period, 12);
    }

    // The hold settles where a frame keeps its margin of the refresh, whatever its work is, CPU or GPU. A frame of
    // sixteen milliseconds keeps a quarter of its work and has none to give.
    [Theory]
    [InlineData(1, 0, 13.67)]
    [InlineData(1, 8, 5.42)]
    [InlineData(1, 15, 0)]
    public void Hold_SettlesAtTheMarginAndMissesNoRefresh(int cpuMilliseconds, int gpuMilliseconds, double settledMilliseconds)
    {
        Display60 display = new();

        display.Run(frames: 2000, cpuMilliseconds * Millisecond, gpuMilliseconds * Millisecond);

        Assert.InRange(display.Pacer.Holding / (double)Millisecond, settledMilliseconds - 0.3, settledMilliseconds + 0.3);
        Assert.Equal(0, display.MissedSince(frame: 1000));
    }

    // A wait that returns at once leaves nothing spare, as a platform whose wait does not block does.
    [Fact]
    public void Hold_NeverHoldsAFrameWhoseWaitDoesNotBlock()
    {
        long now = 0;
        FramePacer pacer = new(() => now, sleep => now += sleep);

        for (int frame = 0; frame < 500; frame++)
        {
            now += Millisecond;
            pacer.Hold(now, now, SixtyAFrame);

            Assert.Equal(0, pacer.Holding);
        }
    }

    // A refresh missed while holding halves the hold, which stays put for a second before it grows again.
    [Fact]
    public void Hold_BacksOffAMissedRefreshAndPausesGrowth()
    {
        Display60 display = new();
        display.Run(frames: 1000, Millisecond, gpu: 0);
        long settled = display.Pacer.Holding;

        display.StallDisplayOneRefresh();
        Assert.InRange(display.Pacer.Holding, (settled / 2) - Millisecond, (settled / 2) + Millisecond);

        long afterMiss = display.Pacer.Holding;
        display.Run(frames: 50, Millisecond, gpu: 0);
        Assert.Equal(afterMiss, display.Pacer.Holding);

        display.Run(frames: 300, Millisecond, gpu: 0);
        Assert.True(display.Pacer.Holding > afterMiss, "The hold grows again once the pause ends.");
    }

    // A frame whose own work outran the refresh missed it with or without the hold. The hold gives way for it and
    // grows straight back.
    [Fact]
    public void Hold_DoesNotPauseForAFrameThatOutranTheRefreshOnItsOwn()
    {
        Display60 display = new();
        display.Run(frames: 1000, Millisecond, gpu: 0);

        display.Run(frames: 1, 40 * Millisecond, gpu: 0);
        Assert.Equal(0, display.Pacer.Holding);

        display.Run(frames: 50, Millisecond, gpu: 0);
        Assert.True(display.Pacer.Holding > 0);
    }

    [Theory]
    [InlineData(true, VSyncMode.On, false, 60d, 0d, 60d)]
    [InlineData(true, VSyncMode.On, false, 60d, 1d / 60, 60d)]
    [InlineData(true, VSyncMode.On, false, 60d, 1d / 240, 60d)]
    [InlineData(true, VSyncMode.On, false, 60d, 1d / 30, 0d)]
    [InlineData(true, VSyncMode.On, false, 0d, 0d, 0d)]
    [InlineData(true, VSyncMode.On, true, 60d, 0d, 0d)]
    [InlineData(true, VSyncMode.Mailbox, false, 60d, 0d, 0d)]
    [InlineData(true, VSyncMode.Off, false, 60d, 0d, 0d)]
    [InlineData(false, VSyncMode.On, false, 60d, 0d, 0d)]
    public void HoldPeriodSeconds_IsARefreshOnlyWhileFramesWaitForOne(bool lowLatency, VSyncMode presented, bool minimized, double refresh, double capPeriodSeconds, double heldHertz)
    {
        Display display = new Run().Display;
        display.LowLatency = lowLatency;
        display.RefreshRate = refresh;

        Assert.Equal(heldHertz > 0 ? 1 / heldHertz : 0, FramePacer.HoldPeriodSeconds(display, presented, minimized, capPeriodSeconds));
    }

    // A held frame is paced by the hold alone: the cap's schedule, due a whole period after the last frame, adds no
    // second sleep, and the frame's clock reads the moment the display could take it.
    [Fact]
    public void Pace_HoldsOrWaitsForTheCapButNeverBoth()
    {
        long now = 0;
        List<long> sleeps = [];
        FramePacer pacer = new(() => now, sleep =>
        {
            sleeps.Add(sleep);
            now += sleep;
        });

        Assert.Equal(0, pacer.Pace(ready: 0, woke: 0, FiftyAFrame, holdPeriodSeconds: 0));
        long ready = now + Millisecond;
        long woke = now + (2 * Millisecond);
        now = woke;
        long due = pacer.Pace(ready, woke, FiftyAFrame, SixtyAFrame);

        Assert.Equal(woke, due);
        Assert.True(sleeps.Sum() < Refresh, $"Slept {sleeps.Sum()} ticks, past one refresh of {Refresh}.");
    }

    // The sleep converts ticks to nanoseconds in 128 bits: an hour-long period, which overflows a 64-bit product at
    // every platform's tick frequency, converts exactly, and no period wraps to a short or negative sleep.
    [Theory]
    [InlineData(0, 0UL)]
    [InlineData(-5, 0UL)]
    [InlineData(3600, 3_600_000_000_000UL)]
    public void Nanoseconds_ConvertsLongPeriodsWithoutOverflow(long seconds, ulong nanoseconds) =>
        Assert.Equal(nanoseconds, FramePacer.Nanoseconds(seconds * Stopwatch.Frequency));

    // A fixed-rate display: a frame the GPU finishes is taken at the next refresh, and the frame after it starts there.
    private sealed class Display60
    {
        private readonly List<long> _intervals = [];
        private long _now;
        private long _lastWoke;

        internal FramePacer Pacer { get; }

        internal Display60()
        {
            Pacer = new FramePacer(() => _now, sleep => _now += sleep);
        }

        internal void Run(int frames, long cpu, long gpu)
        {
            for (int frame = 0; frame < frames; frame++)
            {
                _now += cpu;
                long ready = _now + gpu;
                long woke = ((ready / Refresh) + 1) * Refresh;
                _now = woke;
                _intervals.Add(woke - _lastWoke);
                _lastWoke = woke;
                Pacer.Hold(ready, woke, SixtyAFrame);
            }
        }

        // The display takes the next frame a refresh late, through nothing the frame did.
        internal void StallDisplayOneRefresh()
        {
            long ready = _now + Millisecond;
            long woke = ((ready / Refresh) + 2) * Refresh;
            _now = woke;
            _lastWoke = woke;
            Pacer.Hold(ready, woke, SixtyAFrame);
        }

        internal int MissedSince(int frame) => _intervals.Skip(frame).Count(static interval => interval > Refresh * 3 / 2);
    }
}
