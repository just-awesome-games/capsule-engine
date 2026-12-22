using System.Numerics;
using Capsule.Input;

namespace Capsule.Tests.Input;

public sealed class SnapshotLatchTests
{
    [Fact]
    public void FramesThatDrainNoStep_AccumulateIntoTheNextStep()
    {
        SnapshotLatch latch = new();

        latch.Observe(DeviceSnapshot.Of(Key.Space));
        latch.Observe(DeviceSnapshot.Of(Key.W));
        latch.Observe(DeviceSnapshot.Of(Key.A));

        Assert.Equal(DeviceSnapshot.Of(Key.Space, Key.W, Key.A), latch.Consume());
    }

    [Fact]
    public void AKeyTappedBetweenSteps_IsHeldForOneStepThenUp()
    {
        SnapshotLatch latch = new();

        latch.Observe(DeviceSnapshot.Of(Key.Space));
        latch.Observe(DeviceSnapshot.Empty);

        Assert.True(latch.Consume().IsDown(Key.Space));
        Assert.True(latch.Consume().IsEmpty);
    }

    [Fact]
    public void SeveralStepsDrainedInOneFrame_SeeTheSameButtonsAndSpendTheWheelOnTheFirst()
    {
        SnapshotLatch latch = new();
        DeviceSnapshot flick = DeviceSnapshot.Of(Key.Space).WithScroll(new Vector2(0f, 3f));

        latch.Observe(flick);

        Assert.Equal(new Vector2(0f, 3f), latch.Consume().Scroll);

        DeviceSnapshot second = latch.Consume();
        Assert.Equal(Vector2.Zero, second.Scroll);
        Assert.True(second.IsDown(Key.Space));
    }

    [Fact]
    public void AWindowFocusLossBetweenSteps_SurvivesToTheNextStep()
    {
        SnapshotLatch latch = new();

        latch.Observe(DeviceSnapshot.Empty.WithWindowFocus(false));
        latch.Observe(DeviceSnapshot.Empty);

        Assert.False(latch.Consume().HasWindowFocus);
        Assert.True(latch.Consume().HasWindowFocus);
    }

    // A pad gone and back between two steps is the driver finding it again, and the step reads it connected.
    [Fact]
    public void APadGoneAndBackBetweenSteps_ReadsConnected()
    {
        SnapshotLatch latch = new();

        latch.Observe(DeviceSnapshot.Empty.WithPad(false));
        latch.Observe(DeviceSnapshot.Empty);

        Assert.True(latch.Consume().HasPad);
    }

    // A remap is a delta like a notch: the next step reads it and a second step in the frame does not.
    [Fact]
    public void ARemapBetweenSteps_SurvivesToTheNextStepAndIsSpentThere()
    {
        SnapshotLatch latch = new();

        latch.Observe(DeviceSnapshot.Empty.WithPointerRemapped(true));
        latch.Observe(DeviceSnapshot.Empty);

        Assert.True(latch.Consume().PointerRemapped);
        Assert.False(latch.Consume().PointerRemapped);
    }

    [Fact]
    public void AReleaseObservedAfterAStep_LandsOnTheFollowingStep()
    {
        SnapshotLatch latch = new();

        latch.Observe(DeviceSnapshot.Of(Key.Space));
        latch.Consume();

        latch.Observe(DeviceSnapshot.Empty);

        Assert.True(latch.Consume().IsEmpty);
    }

    // A stick keeps a push past the press point that a later sample let go of, both axes as one position, and
    // otherwise reads the latest position, never a diagonal no sample held. A trigger always reads the latest.
    // `axis` is a stick's X axis or a trigger, and `observed` holds each sample's X then its stick's Y.
    [Theory]
    [InlineData(PadAxis.LeftStickX, -0.5f, 0f, 1f, 0f, 0.25f, 0f, -0.5f, 0f)]
    [InlineData(PadAxis.LeftStickX, 0.9f, 0f, 0.9f, 0f, 0.2f, 0f)]
    [InlineData(PadAxis.RightStickX, 0f, -0.6f, 0f, -0.6f, 0f, 0f)]
    [InlineData(PadAxis.LeftStickX, 0f, 0f, 0f, 0.4f, 0f, 0f)]
    [InlineData(PadAxis.LeftStickX, 0f, 1f, 1f, 0f, 0f, 1f)]
    [InlineData(PadAxis.LeftTrigger, 0f, 0f, 1f, 0f, 0f, 0f)]
    public void AnAxis_TakesTheLatestPositionUnlessThatDropsAStickPush(PadAxis axis, float expectedX, float expectedY, params float[] observed)
    {
        bool stick = axis < PadAxis.LeftTrigger;
        SnapshotLatch latch = new();
        for (int i = 0; i < observed.Length; i += 2)
        {
            DeviceSnapshot sample = DeviceSnapshot.Empty.WithAxis(axis, observed[i]);
            latch.Observe(stick ? sample.WithAxis(axis + 1, observed[i + 1]) : sample);
        }

        DeviceSnapshot step = latch.Consume();
        Assert.Equal(new Vector2(expectedX, expectedY), new Vector2(step.Axis(axis), stick ? step.Axis(axis + 1) : 0f));
    }

    // The flick lives in the axis itself, which a recording holds. A replay reads the same edges.
    [Fact]
    public void AStickFlickedBetweenSteps_PressesItsDirectionForOneStep()
    {
        InputAction dash = new("Dash");
        InputState input = new(new InputConfiguration().Bind(dash, StickDirection.LeftStickRight));
        SnapshotLatch latch = new();

        latch.Observe(DeviceSnapshot.Empty.WithAxis(PadAxis.LeftStickX, 0.9f));
        latch.Observe(DeviceSnapshot.Empty);
        DeviceSnapshot step = latch.Consume();
        input.Advance(step);

        Assert.Equal(DeviceSnapshot.Empty.WithAxis(PadAxis.LeftStickX, 0.9f), step);
        Assert.True(input.WasPressed(dash));

        input.Advance(latch.Consume());

        Assert.True(input.WasReleased(dash));
    }
}
