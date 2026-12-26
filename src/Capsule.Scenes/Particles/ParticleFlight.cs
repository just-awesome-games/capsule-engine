using System.Numerics;

namespace Capsule.Particles;

// Free flight over whole ticks. It takes a particle where as many single ticks do, to rounding.
internal readonly struct ParticleFlight
{
    private readonly float _kept;
    private readonly float _travel;
    private readonly Vector2 _gained;
    private readonly Vector2 _fallen;

    internal int Ticks { get; }

    internal float Seconds { get; }

    // A tick adds pull to the velocity, then keeps the drag's share of it. The sums over the ticks are geometric series.
    internal ParticleFlight(int ticks, float tickSeconds, Vector2 pull, float drag)
    {
        double kept = 1.0;
        double power = drag;
        for (int left = ticks; left > 0; left >>= 1)
        {
            kept *= (left & 1) != 0 ? power : 1.0;
            power *= power;
        }

        double ratio = drag / (1.0 - drag);
        double travel = drag == 1f ? ticks : ratio * (1.0 - kept);
        double fall = drag == 1f ? ticks * (ticks + 1.0) / 2.0 : ratio * (ticks - travel);

        Ticks = ticks;
        Seconds = ticks * tickSeconds;
        _kept = (float)kept;
        _travel = (float)(travel * tickSeconds);
        _gained = pull * (float)travel;
        _fallen = pull * (float)(fall * tickSeconds);
    }

    internal void Carry(ref Vector2 position, ref Vector2 velocity)
    {
        position += (velocity * _travel) + _fallen;
        velocity = (velocity * _kept) + _gained;
    }
}
