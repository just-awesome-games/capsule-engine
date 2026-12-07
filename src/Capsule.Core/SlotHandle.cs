namespace Capsule;

// A slot index in the low bits and its generation above them, the packing Voice and RumbleHandle share. A
// generation advances when its slot is freed. A handle to the slot's earlier occupant cannot address the
// one living there now.
internal readonly record struct SlotHandle(int Packed)
{
    private const int SlotBits = 8;
    private const int MaxGeneration = 0xFFFFFF;

    internal bool IsNone => Packed == 0;

    internal int Slot => Packed & ((1 << SlotBits) - 1);

    internal int Generation => Packed >>> SlotBits;

    // Generations start at 1. A live handle never packs to zero.
    internal static SlotHandle Of(int slot, int generation) => new((generation << SlotBits) | slot);

    internal static int NextGeneration(int generation) => generation >= MaxGeneration ? 1 : generation + 1;
}
