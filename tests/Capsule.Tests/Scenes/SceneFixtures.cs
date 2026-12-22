using System.Numerics;
using Capsule.Assets;
using Capsule.Input;
using Capsule.Physics;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.Tests.Allocation;
using Capsule.Tests.Physics;
using Capsule.Tiles;

namespace Capsule.Tests.Scenes;

internal static partial class SceneFixtures
{
    internal const int TileSize = 16;

    /// <summary>The one texture every fixture draws from, a column of <see cref="TileSize"/> cells.</summary>
    internal static readonly TextureHandle Atlas = new("atlas", ".png");

    /// <summary>The tile atlas the tile, document and workload fixtures name.</summary>
    internal static readonly TextureHandle TerrainAtlas = new("terrain", ".png");

    /// <summary>The viewport span a scene opens at unless a test needs another.</summary>
    internal static readonly Vector2 Viewport = new(320, 180);

    /// <summary>The screen at the origin, one <see cref="Viewport"/> across, that a pinned camera frames.</summary>
    internal static readonly Rect OneScreen = new(Vector2.Zero, Viewport);

    /// <summary>The top half of a tile.</summary>
    internal static readonly Vector2[] HalfHeight = [new(0f, 0f), new(TileSize, 0f), new(TileSize, TileSize / 2f), new(0f, TileSize / 2f)];

    internal delegate void StepHook(Scene scene, in StepContext context);

    /// <summary>A frame of <paramref name="texture"/>, or of <see cref="Atlas"/>, cut from its top-left corner.</summary>
    internal static Sprite Frame(int width, int height, TextureHandle? texture = null) =>
        new(texture ?? Atlas, new TextureRegion(0, 0, width, height));

    /// <summary>Cell <paramref name="index"/> of a strip of 8x8 frames along the top of <see cref="Atlas"/>, pivoted bottom-centre.</summary>
    internal static Sprite Frame(int index, SpriteMarks? marks = null) =>
        new(Atlas, new TextureRegion(index * 8, 0, 8, 8), new Vector2(4f, 8f), marks);

    /// <summary>A document of <paramref name=entities/>, which a hand-built registry composes.</summary>
    internal static SceneDocument Room(params SceneDocumentEntry[] entities) => new([.. entities]);

    /// <summary>One palette entry: <paramref name="name"/> drawing <paramref name="cell"/>.</summary>
    internal static TileType Tile(string name, int cell, string? layer = null) => new() { Name = name, Cell = cell, Layer = layer };

    /// <summary>A row of 8-pixel tiles, each 1 a solid one and each 0 an empty one.</summary>
    internal static TileGrid EightPixelRow(params int[] cells) =>
        new(8, cells.Length, 1, [TileGrid.EmptyTile, Tile("solid", 0)], cells, Atlas, 1);

    internal static TileGrid RoomGrid() =>
        new(TileSize, 3, 2, [TileGrid.EmptyTile, new TileType { Name = "solid", Cell = 0 }], [0, 1, 0, 0, 0, 0], Atlas, 1);

    /// <summary>A scene of one tile map drawn as rows of '#' for solid terrain and '.' for empty.</summary>
    internal static Scene Terrain(params string[] rows) => Terrain(TerrainGrid(rows));

    /// <summary>A scene of one map of <paramref name="grid"/> that collides, spanning it.</summary>
    internal static Scene Terrain(TileGrid grid) => new TerrainScene(Colliding(grid));

    /// <summary>A map of <paramref name="grid"/> that collides through a <see cref="TileMapCollider2D"/>.</summary>
    internal static TileMap Colliding(TileGrid grid)
    {
        TileMap map = new(grid);
        map.Add(new TileMapCollider2D());

        return map;
    }

    /// <summary>
    /// The grid behind <see cref="Terrain"/>. Every '#' is a solid tile on the layer "solid", '-' a one-way
    /// tile, '=' a one-way tile with solid sides and '~' the top half of one, '/' a 45 degree slope rising
    /// to the right and '\' one falling to the right, all on that layer.
    /// </summary>
    internal static TileGrid TerrainGrid(params string[] rows)
    {
        int width = rows[0].Length;
        int[] cells = new int[width * rows.Length];
        for (int y = 0; y < rows.Length; y++)
        {
            for (int x = 0; x < width; x++)
            {
                cells[(y * width) + x] = rows[y][x] switch
                {
                    '#' => 1,
                    '-' => 2,
                    '/' => 3,
                    '\\' => 4,
                    '=' => 5,
                    '~' => 6,
                    _ => 0,
                };
            }
        }

        return new TileGrid(
            TileSize,
            width,
            rows.Length,
            [
                TileGrid.EmptyTile,
                new TileType { Name = "solid", Cell = 0, Layer = "solid" },
                new TileType { Name = "ledge", Cell = 0, Layer = "solid", OneWay = true },
                new TileType { Name = "slope-up", Cell = 0, Layer = "solid", Shape = CollisionFixtures.SlopeUpPoints },
                new TileType { Name = "slope-down", Cell = 0, Layer = "solid", Shape = CollisionFixtures.SlopeDownPoints },
                new TileType { Name = "girder", Cell = 0, Layer = "solid", OneWay = true, SolidSides = true },
                new TileType { Name = "half-girder", Cell = 0, Layer = "solid", Shape = HalfHeight, OneWay = true, SolidSides = true },
            ],
            cells,
            Atlas,
            1);
    }

    internal static EntityRegistry Registry(params (string Type, EntitySpawner Spawner)[] entities)
    {
        List<EntityRegistration> entries = new(entities.Length);
        foreach ((string type, EntitySpawner spawner) in entities)
        {
            entries.Add(new EntityRegistration(type, spawner));
        }

        return new EntityRegistry(entries);
    }

    internal static SceneContent Content(SceneDocument document, EntityRegistry entities) => new(document, entities);

    internal static Scene RoomScene(SceneDocument document, EntityRegistry entities) =>
        new(Content(document, entities));

    internal static TileMap TerrainOf(Scene scene) => Assert.IsType<TileMap>(scene.Entities[0]);

    /// <summary>A simulation of <paramref name="scene"/> with <paramref name="entities"/> already in it.</summary>
    internal static SceneSimulation Simulation(Scene scene, params Entity[] entities)
    {
        foreach (Entity entity in entities)
        {
            scene.Add(entity);
        }

        return new SceneSimulation(scene);
    }

    /// <summary>Starts <paramref name="scene"/> on a default run and returns it.</summary>
    /// <remarks>
    /// A scene joins what it holds only as it starts. A test that reads the collision world, hooks or
    /// registrations right after an add starts its scene first.
    /// </remarks>
    internal static T Started<T>(this T scene)
        where T : Scene
    {
        _ = new SceneSimulation(scene);

        return scene;
    }

    internal static StepContext Step(long tick = 0, Vector2 output = default, double seconds = StepMeasurement.StepSeconds) =>
        new(seconds, new InputState(new InputConfiguration()), tick, output);

    /// <summary>A host running a fresh scene of <paramref name="entities"/> on a default run.</summary>
    internal static SimulationHost Simulate(params ReadOnlySpan<Entity> entities) => Simulate(null, entities);

    /// <summary>A host running a fresh scene of <paramref name="entities"/> on <paramref name="run"/>.</summary>
    internal static SimulationHost Simulate(Run? run, params ReadOnlySpan<Entity> entities)
    {
        Scene scene = new();
        foreach (Entity entity in entities)
        {
            scene.Add(entity);
        }

        return new SimulationHost(scene, run: run);
    }

    /// <summary>The share of the remaining distance a camera smoothed over <paramref name="smoothTime"/> seconds closes in one default step.</summary>
    internal static float Blend(float smoothTime)
    {
        const float step = 1f / StepContext.DefaultStepHertz;

        return step / (smoothTime + step);
    }

    /// <summary>A camera framing <see cref="OneScreen"/>, confined to <paramref name="bounds"/> or that screen.</summary>
    /// <param name="transition">The bounds transition, or null for the camera's default.</param>
    /// <param name="bounds">The confining rect, or null for <see cref="OneScreen"/>.</param>
    internal static (SceneSimulation Simulation, Camera Camera) Pinned(BoundsTransition? transition = null, Rect? bounds = null, Run? run = null)
    {
        HookScene scene = new(start: s =>
        {
            Open(s, Viewport / 2f, Viewport);
            s.Camera.Bounds = bounds ?? OneScreen;
            if (transition is { } standing)
            {
                s.Camera.BoundsTransition = standing;
            }
        });

        return (new SceneSimulation(scene, run: run), scene.Camera);
    }

    /// <summary>A camera one <see cref="Viewport"/> across that follows <paramref name="subject"/>, set up by <paramref name="configure"/>.</summary>
    internal static (SceneSimulation Simulation, Camera Camera) Following(Entity subject, Action<Camera> configure, Run? run = null)
    {
        HookScene scene = new(start: s =>
        {
            s.Camera.ViewportSize = Viewport;
            configure(s.Camera);
            s.Camera.Follow(subject);
        });
        scene.Add(subject);

        return (new SceneSimulation(scene, run: run), scene.Camera);
    }

    /// <summary>Opens <paramref name="scene"/>'s camera on a centre, spanning <paramref name="size"/>.</summary>
    internal static void Open(Scene scene, Vector2 center, Vector2 size)
    {
        scene.Camera.Center = center;
        scene.Camera.ViewportSize = size;
    }

    /// <summary>Draws <paramref name="entity"/> apart from its authored place, by a scroll offset or else a scroll factor.</summary>
    internal static void Scroll(Entity entity, bool byOffset)
    {
        if (byOffset)
        {
            entity.ScrollOffset = new Vector2(0f, -64f);
        }
        else
        {
            entity.ScrollFactor = new Vector2(0.5f, 1f);
        }
    }

    /// <summary>The same as a scene hook, spanning <see cref="Viewport"/> unless given a size.</summary>
    internal static Action<Scene> Opens(Vector2 center, Vector2? size = null) =>
        scene => Open(scene, center, size ?? Viewport);

    internal sealed class HookScene(Action<Scene>? start = null, StepHook? step = null, StepHook? lateStep = null)
        : Scene
    {
        internal int Starts { get; private set; }

        /// <summary>Reaches the protected camera setter, which only a scene can call.</summary>
        internal void Install(Camera camera) => Camera = camera;

        /// <summary>Reaches the protected clear colour, ambient and unlit setters, which only a scene can call.</summary>
        internal void Light(ColorRgba clear, ColorRgba ambient, bool unlit = false)
        {
            ClearColor = clear;
            Ambient = ambient;
            Unlit = unlit;
        }

        protected override void OnStart()
        {
            Starts++;
            start?.Invoke(this);
        }

        protected override void OnStep(in StepContext context) => step?.Invoke(this, in context);

        protected override void OnLateStep(in StepContext context) => lateStep?.Invoke(this, in context);
    }

    internal sealed class SpawnScene : Scene
    {
        internal SpawnScene(EntityRegistry entities, params SceneDocumentEntry[] placements)
            : base(Content(Room(placements), entities))
        {
        }
    }

    internal sealed class Room01(SceneContent content) : Scene(content);

    /// <summary>A scene holding nothing, for a run whose first scene must be a registered type.</summary>
    internal sealed class Idle : Scene;

    /// <summary>A scene of one map, spanning it as a scene composing the map from a document does.</summary>
    private sealed class TerrainScene : Scene
    {
        internal TerrainScene(TileMap map)
        {
            Add(map);
            Size = map.Size;
        }
    }

    /// <summary>An 8x8 box with the <see cref="KinematicBody2D"/> that sweeps it.</summary>
    internal sealed class Body : Entity
    {
        internal BoxCollider2D Collider { get; }

        internal KinematicBody2D Mover { get; }

        /// <param name="position">Where the box's corner starts.</param>
        /// <param name="blocksOn">The layer that stops the sweep, or null to be stopped by nothing.</param>
        /// <param name="bodyFirst">Attach the body before its collider, which a whole entity may do.</param>
        internal Body(Vector2 position, string? blocksOn = null, bool bodyFirst = false)
            : base(position)
        {
            Collider = new BoxCollider2D(new Vector2(8f, 8f));
            Mover = new KinematicBody2D(Collider);
            if (blocksOn is not null)
            {
                Mover.BlockedBy = new(blocksOn);
            }

            if (bodyFirst)
            {
                Add(Mover);
                Add(Collider);
                return;
            }

            Add(Collider);
            Add(Mover);
        }
    }

    /// <summary>Moves by its <see cref="Velocity"/> in each step, one unit right unless given another.</summary>
    internal sealed class Drifter(Vector2 position, Vector2 velocity) : Entity(position)
    {
        internal Vector2 Velocity { get; set; } = velocity;

        internal Drifter()
            : this(Vector2.Zero)
        {
        }

        internal Drifter(Vector2 position)
            : this(position, Vector2.UnitX)
        {
        }

        protected internal override void OnStep(in StepContext context) => Position += Velocity;
    }

    /// <summary>A world entity holding <paramref name="held"/>.</summary>
    internal sealed class Holder : Entity
    {
        internal Holder(Vector2 position, Component held)
            : base(position) =>
            Add(held);
    }

    /// <summary>An entity holding <paramref name="pool"/>, which it forwards to its scene's preloads unless told not to.</summary>
    internal sealed class PoolForwarder<T>(EntityPool<T> pool, bool forwards = true) : Entity(Vector2.Zero)
        where T : Entity
    {
        protected internal override void CollectAssets(AssetCollection assets)
        {
            if (forwards)
            {
                pool.CollectAssets(assets);
            }
        }
    }

    internal sealed class Placed(EntitySpawn spawn) : Entity(spawn)
    {
        internal EntitySpawn Spawn { get; } = spawn;
    }

    /// <summary>A renderer counting its draws, each a 1x1 frame at its entity.</summary>
    internal sealed class CountingRenderer : Renderer
    {
        internal int Draws { get; private set; }

        protected internal override void Draw(FrameView view)
        {
            Draws++;
            Entity entity = Entity!;
            view.Add(new SpriteIntent(Frame(1, 1), entity.PreviousTransform.Position, entity.Position, 0f, 0f, Vector2.One, false, false, ColorRgba.White));
        }
    }

    internal sealed class StripeRenderer(ColorRgba color) : Renderer
    {
        protected internal override void Draw(FrameView view)
        {
            Entity entity = Entity!;
            view.Add(new SpriteIntent(
                Frame(1, 64),
                entity.PreviousTransform.Position,
                entity.Position,
                PreviousRotation: 0f,
                Rotation: 0f,
                new Vector2(1f, 64f),
                FlipX: false,
                FlipY: false,
                color));
        }
    }
}
