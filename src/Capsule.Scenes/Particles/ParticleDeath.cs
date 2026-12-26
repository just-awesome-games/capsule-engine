namespace Capsule.Particles;

/// <summary>What ended a particle, for a <see cref="SubEmission"/> to answer.</summary>
public enum ParticleDeath
{
    /// <summary>Any of the others.</summary>
    Any,

    /// <summary>Its life ran out.</summary>
    Expiry,

    /// <summary>A step left it inside the <see cref="ParticleEmitter.KillZone"/> or on its edge.</summary>
    KillZone,

    /// <summary>It met what a <see cref="ParticleCollision.Kill"/> names, inside the kill zone or out.</summary>
    Collision,
}
