using System.Numerics;

namespace Capsule.Tests.Core;

public sealed class DeterministicMathAnglesTests
{
    [Theory]
    [InlineData(MathF.Tau - 0.125f, 0.125f, 0.25f)]
    [InlineData(0.125f, MathF.Tau - 0.125f, -0.25f)]
    [InlineData(0f, MathF.PI, MathF.PI)]
    [InlineData(0f, -MathF.PI, -MathF.PI)]
    public void AngleDifference_ChoosesTheShortestSignedTurn(float from, float to, float expected) =>
        Assert.Equal(expected, DeterministicMath.AngleDifference(from, to));

    [Fact]
    public void AngleDifference_RemainsFiniteWhenFiniteAnglesHaveAnOverflowingGap()
    {
        float turn = DeterministicMath.AngleDifference(float.MinValue, float.MaxValue);

        Assert.InRange(turn, -MathF.PI, MathF.PI);
        Assert.Equal(-turn, DeterministicMath.AngleDifference(float.MaxValue, float.MinValue));
    }

    [Theory]
    [InlineData(MathF.Tau, 0.25f, 0.125f, MathF.Tau + 0.125f)]
    [InlineData(MathF.Tau, 0.25f, 0.5f, MathF.Tau + 0.25f)]
    [InlineData(0.125f, -0.125f, 0.25f, -0.125f)]
    [InlineData(1f, -1f, 0f, 1f)]
    public void RotateToward_ClosesTheGapWithinTheStepAndKeepsTheContinuousAngle(float current, float target, float maxDelta, float expected) =>
        Assert.Equal(expected, DeterministicMath.RotateToward(current, target, maxDelta));

    [Theory]
    [InlineData(-1f)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NaN)]
    public void RotateToward_RejectsAnInvalidTurnBudget(float maxDelta) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => DeterministicMath.RotateToward(0f, 1f, maxDelta));

    [Fact]
    public void FromAngle_UsesClockwiseRadiansOnTheScreen()
    {
        Vector2 direction = DeterministicMath.FromAngle(MathF.PI / 2f);

        Assert.InRange(direction.X, -6e-8f, 6e-8f);
        Assert.Equal(1f, direction.Y);
    }
}
