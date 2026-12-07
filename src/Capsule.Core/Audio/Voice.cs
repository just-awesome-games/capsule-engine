namespace Capsule.Audio;

/// <summary>
/// A handle to one playing sound, valid on the <see cref="AudioMixer"/> that issued it and until
/// that voice stops, expires or is stolen.
/// </summary>
/// <remarks>
/// A mixer call taking a handle to a voice that has ended does nothing. A caller may hold one
/// indefinitely without checking.
/// </remarks>
public readonly record struct Voice
{
    private readonly SlotHandle _handle;

    private Voice(SlotHandle handle) => _handle = handle;

    /// <summary>No voice. A mixer with nothing to steal returns this, and it is the default value.</summary>
    public static Voice None => default;

    /// <summary>Whether this is <see cref="None"/> instead of a voice a mixer issued.</summary>
    public bool IsNone => _handle.IsNone;

    internal int Slot => _handle.Slot;

    internal int Generation => _handle.Generation;

    internal static Voice Of(int slot, int generation) => new(SlotHandle.Of(slot, generation));
}
