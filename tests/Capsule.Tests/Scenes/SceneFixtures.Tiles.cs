using Capsule.Assets;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Physics;
using Capsule.Tiles;

namespace Capsule.Tests.Scenes;

// Tile maps painted in code.
internal static partial class SceneFixtures
{
    /// <summary>One tile: <paramref name="name"/> drawing <paramref name="cell"/>.</summary>
    internal static TileType Tile(string name, int cell, string? layer = null) => new() { Name = name, Cell = cell, Layer = layer };

    /// <summary>A row of 8-pixel tiles, each 1 a solid one and each 0 an empty one.</summary>
    internal static TileMap EightPixelRow(params int[] cells) =>
        Painted(8, cells.Length, 1, [Tile("solid", 0)], cells, Atlas, 1);

    internal static TileMap RoomMap() =>
        Painted(TileSize, 3, 2, [Tile("solid", 0)], [0, 1, 0, 0, 0, 0], Atlas, 1);

    /// <summary>A scene of one tile map drawn as rows of '#' for solid terrain and '.' for empty.</summary>
    internal static Scene Terrain(params string[] rows) => Terrain(TerrainMap(rows));

    /// <summary>
    /// A map painted row by row. A cell of 0 is empty, and any other is the tile that far down <paramref name="tiles"/>,
    /// counted from 1.
    /// </summary>
    internal static TileMap Painted(
        int tileSize,
        int width,
        int height,
        TileType[] tiles,
        ReadOnlySpan<int> cells,
        TextureHandle? texture = null,
        int columns = 0,
        TileTransform[]? transforms = null)
    {
        TileMap map = new(new TileSet(tileSize, tiles, texture, columns, texture is null ? 0 : 8), width, height);
        for (int cell = 0; cell < cells.Length; cell++)
        {
            if (cells[cell] > 0)
            {
                map.SetTile(cell % width, cell / width, tiles[cells[cell] - 1].Name, transforms?[cell] ?? TileTransform.None);
            }
        }

        return map;
    }

    /// <summary>A scene of <paramref name="map"/>, which collides and which the scene spans.</summary>
    internal static Scene Terrain(TileMap map) => new TerrainScene(Colliding(map));

    /// <summary><paramref name="map"/>, colliding through a <see cref="TileMapCollider2D"/>.</summary>
    internal static TileMap Colliding(TileMap map)
    {
        map.Add(new TileMapCollider2D());

        return map;
    }

    /// <summary>
    /// The map behind <see cref="Terrain(string[])"/>. Every '#' is a solid tile on the layer "solid", '-' a one-way
    /// tile, '=' a one-way tile with solid sides and '~' the top half of one, '/' a 45 degree slope rising
    /// to the right and '\' one falling to the right, all on that layer.
    /// </summary>
    internal static TileMap TerrainMap(params string[] rows) => Painted(
        TileSize,
        rows[0].Length,
        rows.Length,
        [
            Tile("solid", 0, "solid"),
            new TileType { Name = "ledge", Cell = 0, Layer = "solid", OneWay = true },
            new TileType { Name = "slope-up", Cell = 0, Layer = "solid", Shape = CollisionFixtures.SlopeUpPoints },
            new TileType { Name = "slope-down", Cell = 0, Layer = "solid", Shape = CollisionFixtures.SlopeDownPoints },
            new TileType { Name = "girder", Cell = 0, Layer = "solid", OneWay = true, SolidSides = true },
            new TileType { Name = "half-girder", Cell = 0, Layer = "solid", Shape = HalfHeight, OneWay = true, SolidSides = true },
        ],
        [.. string.Concat(rows).Select(static tile => "#-/\\=~".IndexOf(tile, StringComparison.Ordinal) + 1)],
        Atlas,
        1);
}
