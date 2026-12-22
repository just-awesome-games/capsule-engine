using Capsule.Physics;

namespace Capsule.Tiles;

// How a tile set's cells collide, whatever world they register with: a profile per colliding tile, one more per other
// facing of a shaped one, and the profile each slot and facing names. Profile 0 collides as nothing.
internal sealed class TileCollision
{
    private readonly Profile[] _profiles;

    // The profile of each slot at each TileTransform, slot by slot.
    internal int[] Lookup { get; }

    private TileCollision(Profile[] profiles, int[] lookup)
    {
        _profiles = profiles;
        Lookup = lookup;
    }

    // The collision of set, whose tiles collide as shapes says, or null when no tile is on a layer.
    internal static TileCollision? Of(TileSet set, Shape2D?[] shapes)
    {
        ReadOnlySpan<TileType> tiles = set.TileTypes;
        List<Profile> profiles = [default];
        int[] lookup = new int[set.Slots.Length * TileTransforms.Count];
        for (int index = 0; index < tiles.Length; index++)
        {
            if (tiles[index] is not { Layer: { } layer } tile)
            {
                continue;
            }

            // Only the shape turns. A one-way tile still passes bodies from below.
            Span<int> facings = lookup.AsSpan((1 + index) * TileTransforms.Count, TileTransforms.Count);
            facings.Fill(profiles.Count);
            profiles.Add(new Profile(layer, shapes[index], tile.OneWay, tile.SolidSides));
            for (int transform = 1; shapes[index] is { } shape && transform < TileTransforms.Count; transform++)
            {
                facings[transform] = profiles.Count;
                profiles.Add(new Profile(layer, TileTransforms.Apply(shape, set.TileSize, (TileTransform)transform), tile.OneWay, tile.SolidSides));
            }
        }

        if (profiles.Count == 1)
        {
            return null;
        }

        // A rule tile's looks share its profiles. Repicking a look never changes how a cell collides.
        for (int slot = 1 + tiles.Length; slot < set.Slots.Length; slot++)
        {
            lookup.AsSpan(set.Rules!.EntryOf(slot) * TileTransforms.Count, TileTransforms.Count).CopyTo(lookup.AsSpan(slot * TileTransforms.Count));
        }

        return new TileCollision([.. profiles], lookup);
    }

    // The profiles on world's own layers.
    internal CellProfile2D[] In(CollisionWorld2D world) =>
        Array.ConvertAll(_profiles, profile => new CellProfile2D(
            profile.Layer is { } layer ? world.Layer(layer) : null,
            profile.Shape,
            profile.OneWay,
            profile.SolidSides));

    private readonly record struct Profile(string? Layer, Shape2D? Shape, bool OneWay, bool SolidSides);
}
