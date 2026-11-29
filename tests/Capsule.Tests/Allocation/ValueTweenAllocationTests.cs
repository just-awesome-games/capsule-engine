using System.Numerics;
using Capsule.Animation;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Allocation;

[Collection(StageAllocationCollection.Name)]
public sealed class ValueTweenAllocationTests(ITestOutputHelper output)
{
    // A run restarted from where it stands every few steps, finishing on the way, must allocate nothing.
    [Fact]
    public void RunningAndRetargeting_AllocatesNothingPerStep()
    {
        ColorRgba last = default;
        ValueTween<ColorRgba> tween = new(color => last = color);
        int finished = 0;
        tween.Finished += () => finished++;
        bool lit = false;
        void Turn()
        {
            if (!tween.IsRunning)
            {
                lit = !lit;
                tween.To(lit ? ColorRgba.White : ColorRgba.Black, 3, Ease.OutCubic);
            }
        }

        SceneFixtures.Holder holder = new(Vector2.Zero, new Animation.SpriteAnimatorFixtures.Driver(Turn));
        holder.Add(tween);
        using SimulationHost run = SceneFixtures.Simulate(holder);

        long bytes = StepMeasurement.Measure(run.Simulation).Sum(static sample => sample.StepBytes);

        StepMeasurement.Report(output, "a value tween easing a colour back and forth", bytes);
        Assert.Equal(tween.Value, last);
        Assert.True(finished > 0);
    }
}
