using System.Numerics;
using Capsule.Assets;
using Capsule.Physics;
using Capsule.Scenes;
using Capsule.Tests.Physics;
using Capsule.Tests.Scenes;
using Capsule.Tiles;

namespace Capsule.Tests.Allocation;

/// <summary>
/// A room the size a Capsule game actually ships: a tiled floor and ceiling with platforms, a hill of
/// two slope tiles, a scattering of entity colliders, and one mover walking the length of it.
/// </summary>
/// <remarks>It owns the tile size, layer names and palette every allocation workload paints with.</remarks>
internal static class CollisionWorkload
{
    internal const int TileSize = SceneFixtures.TileSize;
    internal const int TilesWide = 256;
    internal const int TilesHigh = 48;
    internal const int Actors = 120;

    internal const string Solid = "solid";
    internal const string Platform = "platform";
    internal const string Actor = "actor";

    private const int FloorRow = 40;
    private const int RoofRow = 30;

    // The hill's two columns, which the walker reaches during the measured steps.
    private const int HillColumn = 30;

    private static readonly TextureHandle Atlas = SceneFixtures.TerrainAtlas;

    /// <summary>The workloads' tile types: empty, then solid and platform at palette indices 1 and 2.</summary>
    internal static readonly TileType[] Palette =
    [
        new() { Name = Solid, Cell = 0, Layer = Solid },
        new() { Name = Platform, Cell = 1, Layer = Platform, OneWay = true },
        new() { Name = "slope-up", Cell = 0, Layer = Solid, Shape = CollisionFixtures.SlopeUpPoints },
        new() { Name = "slope-down", Cell = 0, Layer = Solid, Shape = CollisionFixtures.SlopeDownPoints },
        new() { Name = "belt", Cell = 1, Layer = Platform, SurfaceVelocity = new Vector2(-30f, 0f) },
    ];

    /// <summary>The starting box of the mover: a character-sized body on the floor.</summary>
    internal static Aabb2D Mover =>
        Aabb2D.FromCorner(new Vector2(4f * TileSize, (FloorRow - 2) * TileSize), new Vector2(12f, 24f));

    internal static int[] Cells()
    {
        int[] cells = new int[TilesWide * TilesHigh];

        for (int x = 0; x < TilesWide; x++)
        {
            for (int y = 0; y <= RoofRow; y++)
            {
                cells[(y * TilesWide) + x] = 1;
            }

            for (int y = FloorRow; y < TilesHigh; y++)
            {
                cells[(y * TilesWide) + x] = 1;
            }

            // A top-face ledge every seventh column, three columns wide.
            if (x % 7 < 3)
            {
                cells[((FloorRow - 5) * TilesWide) + x] = 2;
            }
        }

        cells[((FloorRow - 1) * TilesWide) + HillColumn] = 3;
        cells[((FloorRow - 1) * TilesWide) + HillColumn + 1] = 4;

        return cells;
    }

    internal static CollisionWorld2D World()
    {
        CollisionWorld2D world = new();
        CellProfile2D[] profiles =
        [
            new(null),
            new(world.Layer(Solid)),
            new(world.Layer(Platform), OneWay: true),
            new(world.Layer(Solid), CollisionFixtures.SlopeUp),
            new(world.Layer(Solid), CollisionFixtures.SlopeDown),
        ];
        world.AddGrid(TileSize, TilesWide, TilesHigh, Cells(), profiles);

        CollisionLayer actor = world.Layer(Actor);
        float spacing = (float)TilesWide * TileSize / Actors;
        for (int index = 0; index < Actors; index++)
        {
            world.Add(
                Shape2D.Box(Vector2.Zero, new Vector2(12f, 12f)),
                new Vector2(index * spacing, ((FloorRow - 1 - (index % 3)) * TileSize) + 4f),
                actor);
        }

        return world;
    }

    internal static Scene Room()
    {
        return SceneFixtures.Terrain(SceneFixtures.Painted(TileSize, TilesWide, TilesHigh, Palette, Cells(), Atlas, 2));
    }

    /// <summary>A character-sized grounded body that walks, falls off ledges and turns around at a wall.</summary>
    internal sealed class Walker : Entity
    {
        private float _direction;

        internal BoxCollider2D Collider { get; }

        internal KinematicBody2D Mover { get; }

        internal Walker(Vector2 position, float direction = 1f)
            : base(position)
        {
            _direction = direction;
            Collider = new BoxCollider2D(new Vector2(12f, 24f));
            Collider.Detects = new(Solid, Platform);
            Add(Collider);
            Mover = new KinematicBody2D(Collider) { Mode = BodyMode.Grounded };
            Mover.BlockedBy = new(Solid, Platform);
            Add(Mover);
        }

        protected internal override void OnStep(in StepContext context)
        {
            Mover.Move(new Vector2(_direction * 2f, 4f));

            if (Mover.IsOnWall)
            {
                _direction = -_direction;
            }
        }
    }

    /// <summary>A slab on the platform layer that paces the floor, moved only by writes to its position.</summary>
    internal sealed class Lift : Entity
    {
        private const float Speed = 2f;
        private const float Reach = 64f;

        private readonly float _start;
        private float _direction = 1f;

        internal Lift(Vector2 position)
            : base(position)
        {
            _start = position.X;
            Add(new BoxCollider2D(new Vector2(32f, 8f)) { Layer = Platform });
        }

        protected internal override void OnStep(in StepContext context)
        {
            float x = Position.X + (_direction * Speed);
            if (x <= _start || x >= _start + Reach)
            {
                _direction = -_direction;
            }

            Position = new Vector2(x, Position.Y);
        }
    }

    /// <summary>A falling body moved by the platform layer, walking at a fixed speed.</summary>
    internal sealed class Hauled : Entity
    {
        private readonly KinematicBody2D _mover;
        private readonly float _walk;

        internal int Crushes { get; private set; }

        internal int Shoves { get; private set; }

        internal Hauled(Vector2 position, float walk, BodyMode mode = BodyMode.Floating)
            : base(position)
        {
            _walk = walk;
            BoxCollider2D collider = new(new Vector2(12f, 12f));
            Add(collider);
            _mover = new KinematicBody2D(collider) { Mode = mode };
            _mover.BlockedBy = new(Solid, Platform);
            _mover.MovedBy = new(Platform);
            _mover.Crushed += _ => Crushes++;
            _mover.Shoved += _ => Shoves++;
            Add(_mover);
        }

        protected internal override void OnStep(in StepContext context) => _mover.Move(new Vector2(_walk, 4f));
    }
}
