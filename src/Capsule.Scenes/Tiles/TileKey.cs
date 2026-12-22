namespace Capsule.Tiles;

/// <summary>A tile of a tile set, as <c>CapsuleAssets</c> names each one a <c>.tileset.json</c> gives a name.</summary>
/// <example>
/// <code>
/// map.SetTile(x, y, CapsuleAssets.Tilesets.GroundTileSet.Ice);
/// map.SetTile(x, y, "ice");
/// </code>
/// </example>
/// <param name="TileSet">The set's path under <c>Assets/</c>, keyed and without <c>.tileset.json</c>: <c>tilesets/ground</c>. Null for the set of whichever map takes the key.</param>
/// <param name="Name">The tile's <see cref="TileType.Name"/> in that set.</param>
public readonly record struct TileKey(string? TileSet, string Name)
{
    /// <summary>The tile a map's own set names <paramref name="name"/>, or its number for a cell of the sheet.</summary>
    public static implicit operator TileKey(string name) => new(null, name);

    /// <summary>Returns <see cref="Name"/>.</summary>
    public override string ToString() => Name;
}
