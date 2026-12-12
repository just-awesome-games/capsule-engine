using Capsule.Bench.Logic.Cameras;

namespace Capsule.Bench.Logic.Scenes;

/// <summary>1 000 airborne boxes repeating one move against a tile, with eight units of air step and ceiling correction.</summary>
/// <remarks>
/// AirRise and AirRiseOff compare a clear rise with both corrections enabled and disabled.
/// AirWall slides down a wall, AirCrest climbs a lip, AirBonk strikes a ceiling squarely and
/// AirCorner clears a four-unit overlap. AirCornerOff hits the same edge without correction.
/// </remarks>
[Workload(WorkloadKind.Simulation)]
[Workload(WorkloadKind.Simulation, Row = RiseOff)]
[Workload(WorkloadKind.Simulation, Row = Wall)]
[Workload(WorkloadKind.Simulation, Row = Crest)]
[Workload(WorkloadKind.Simulation, Row = Bonk)]
[Workload(WorkloadKind.Simulation, Row = Corner)]
[Workload(WorkloadKind.Simulation, Row = CornerOff)]
public sealed class AirRise : Scene
{
    private const string RiseOff = "AirRiseOff";
    private const string Wall = "AirWall";
    private const string Crest = "AirCrest";
    private const string Bonk = "AirBonk";
    private const string Corner = "AirCorner";
    private const string CornerOff = "AirCornerOff";

    public AirRise()
    {
        Camera = new ParkedCamera(World.ViewportSize / 2f);
        string? row = Workloads.Running;

        // Each eight-tile square has a solid tile at (64, 64). Extra bodies share the same terrain.
        const int columns = 40;
        const int rooms = columns * 25;
        const int width = columns * 8;
        int[] cells = new int[rooms * 8 * 8];
        for (int index = 0; index < rooms; index++)
        {
            int cell = (((index / columns * 8) + 4) * width) + ((index % columns) * 8) + 4;
            cells[cell] = 1;
            if (row == Wall)
            {
                cells[cell - (2 * width)] = 1;
                cells[cell - width] = 1;
                cells[cell + width] = 1;
            }
        }

        TileType[] palette = [TileGrid.EmptyTile, new() { Name = "solid", Layer = CollisionLayers.Solid, Cell = 0 }];
        TileMap map = new(new TileGrid(World.TileSize, width, cells.Length / width, palette, cells, CapsuleAssets.Textures.TerrainTexture, 2));
        map.Add(new TileMapCollider2D());
        Add(map);

        (Vector2 start, Vector2 motion) = row switch
        {
            Wall => (new Vector2(49f - CollisionTolerance.LinearSlop, 48f), new Vector2(3f, 2f)),
            Crest => (new Vector2(48f, 36f), new Vector2(4f, -5f)),
            Bonk => (new Vector2(64f, 82f), new Vector2(0f, -5f)),
            Corner or CornerOff => (new Vector2(53f, 82f), new Vector2(0f, -5f)),
            _ => (new Vector2(32f, 82f), new Vector2(0f, -5f)),
        };

        float correction = row is RiseOff or CornerOff ? 0f : 8f;
        for (int index = 0; index < Workloads.Scaled(rooms); index++)
        {
            int room = index % rooms;
            Vector2 origin = new Vector2(room % columns, room / columns) * (8 * World.TileSize);
            Add(new Jumper(origin + start, motion, correction));
        }
    }

    private sealed class Jumper : Entity
    {
        private readonly KinematicBody2D _body;
        private readonly Vector2 _start;
        private readonly Vector2 _motion;

        internal Jumper(Vector2 start, Vector2 motion, float correction)
            : base(start)
        {
            _start = start;
            _motion = motion;
            BoxCollider2D box = new(new Vector2(15f, 32f - (2f * CollisionTolerance.ContactSkin))) { Layer = CollisionLayers.Actor };
            Add(box);
            _body = new KinematicBody2D(box)
            {
                BlockedBy = new(CollisionLayers.Solid),
                AirStepHeight = correction,
                CeilingCornerCorrection = correction,
            };
            Add(_body);
        }

        protected override void OnStep(in StepContext context)
        {
            Position = _start;
            _body.Move(_motion);
        }
    }
}
