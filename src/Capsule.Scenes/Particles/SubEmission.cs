namespace Capsule.Particles;

/// <summary>A burst another emitter spawns where a particle dies. The default spawns nothing.</summary>
public readonly record struct SubEmission
{
    /// <summary>The emitter that spawns the burst, null for none.</summary>
    public ParticleEmitter? Into { get; }

    /// <summary>How many particles each death spawns.</summary>
    public int Count { get; }

    /// <summary>The deaths that spawn it.</summary>
    public ParticleDeath Cause { get; }

    /// <summary>
    /// Creates a burst of <paramref name="count"/> particles from <paramref name="into"/> for each death of that
    /// <paramref name="cause"/>.
    /// </summary>
    public SubEmission(ParticleEmitter into, int count, ParticleDeath cause = ParticleDeath.Any)
    {
        ArgumentNullException.ThrowIfNull(into);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);

        Into = into;
        Count = count;
        Cause = cause;
    }

    internal bool Answers(ParticleDeath death) => Cause == ParticleDeath.Any || Cause == death;
}
