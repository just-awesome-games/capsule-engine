namespace Capsule.Input;

/// <summary>
/// A handle to one rumble pulse, valid on the <see cref="Rumble"/> that issued it and until that
/// pulse ends, is stopped or is evicted.
/// </summary>
/// <remarks>
/// A mixer call taking a handle to a pulse that has ended does nothing. A caller may hold one
/// indefinitely without checking.
/// </remarks>
public readonly record struct RumbleHandle
{
    private readonly SlotHandle _handle;

    private RumbleHandle(SlotHandle handle) => _handle = handle;

    /// <summary>No pulse. The default value.</summary>
    public static RumbleHandle None => default;

    /// <summary>Whether this is <see cref="None"/> instead of a pulse a mixer issued.</summary>
    public bool IsNone => _handle.IsNone;

    internal int Slot => _handle.Slot;

    internal int Generation => _handle.Generation;

    internal static RumbleHandle Of(int slot, int generation) => new(SlotHandle.Of(slot, generation));
}
