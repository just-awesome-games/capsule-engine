using Capsule.Bench.Logic.Components;

namespace Capsule.Bench.Logic.Scenes;

/// <summary>
/// 100 000 still renderers scattered in no spatial order across 16 parallax layers of a world 40 views wide and
/// 24 high, under a camera that pans across it: what a painted world pays for what surrounds the view.
/// </summary>
/// <remarks>
/// One in a hundred is a point light, one a label and one a polygon, and the rest are sprites. Row
/// <c>PaintedWorldParked</c> holds the camera still. In rows <c>PaintedWorldNudged</c> and
/// <c>PaintedWorldFaded</c> and <c>PaintedWorldTinted</c> each layer's renderers are children of one root per
/// layer, and the camera holds still. <c>PaintedWorldNudged</c> moves every root one unit once a second, which
/// wakes the whole world at once. <c>PaintedWorldFaded</c> changes one root's tint every step, which wakes a
/// sixteenth of it every step. <c>PaintedWorldTinted</c> shifts every root's colour every step at full alpha,
/// as a day passing would.
/// </remarks>
[Workload(WorkloadKind.Simulation)]
[Workload(WorkloadKind.Simulation, Row = Parked)]
[Workload(WorkloadKind.Simulation, Row = Nudged)]
[Workload(WorkloadKind.Simulation, Row = Faded)]
[Workload(WorkloadKind.Simulation, Row = Tinted)]
public sealed class PaintedWorld : Scene
{
    private const string Parked = "PaintedWorldParked";
    private const string Nudged = "PaintedWorldNudged";
    private const string Faded = "PaintedWorldFaded";
    private const string Tinted = "PaintedWorldTinted";
    private const int Layers = 16;
    private static readonly Vector2 Extent = World.ViewportSize * new Vector2(40f, 24f);

    private readonly Entity[] _roots = [];

    public PaintedWorld()
    {
        bool pans = Workloads.Running is not (Parked or Nudged or Faded or Tinted);
        Camera = new Pan(pans ? new Vector2(4f, 2f) : Vector2.Zero);
        if (Workloads.Running is Nudged or Faded or Tinted)
        {
            _roots = new Entity[Layers];
            for (int layer = 0; layer < Layers; layer++)
            {
                _roots[layer] = Add(new LayerRoot(layer));
            }
        }

        Vector2[] triangle = [new(0f, 0f), new(12f, 0f), new(6f, 10f)];
        int count = Workloads.Scaled(100_000);
        for (int index = 0; index < count; index++)
        {
            int layer = (int)(Hash(index, 3) % Layers);
            Vector2 at = new Vector2(Hash(index, 1) % 100_000 / 100_000f, Hash(index, 2) % 100_000 / 100_000f) * Extent * Factor(layer);
            Renderer renderer = (index % 100) switch
            {
                0 => new PointLight { Radius = 40f, Color = new ColorRgba(255, 200, 140) },
                1 => new Label(BitmapFont.Default, "prop"),
                2 => new ColorPolygon(triangle) { Color = new ColorRgba(80, 120, 60) },
                _ => new SpriteRenderer(SpriteField.Tile),
            };
            Placed placed = new(at, layer, renderer);
            if (_roots.Length > 0)
            {
                placed.Parent = _roots[layer];
            }
            else
            {
                placed.ScrollFactor = new Vector2(Factor(layer));
                Add(placed);
            }
        }
    }

    protected override void OnStep(in StepContext context)
    {
        if (Workloads.Running == Nudged && context.Tick % 60 == 0)
        {
            float step = context.Tick % 120 == 0 ? 1f : -1f;
            foreach (Entity root in _roots)
            {
                root.Position += new Vector2(step, 0f);
            }
        }
        else if (Workloads.Running == Faded)
        {
            _roots[0].Tint = ColorRgba.White with { A = (byte)(128 + (context.Tick % 128)) };
        }
        else if (Workloads.Running == Tinted)
        {
            byte shade = (byte)(128 + (context.Tick % 128));
            foreach (Entity root in _roots)
            {
                root.Tint = new ColorRgba(shade, shade, 255);
            }
        }
    }

    private static float Factor(int layer) => 0.4f + (layer * 0.04f);

    // A deterministic scatter. Every run places the same world.
    private static uint Hash(int index, uint salt)
    {
        uint x = ((uint)index * 0x9E3779B1u) ^ (salt * 0x85EBCA77u);
        x ^= x >> 16;
        x *= 0x7FEB352Du;
        x ^= x >> 15;
        x *= 0x846CA68Bu;
        x ^= x >> 16;

        return x;
    }

    private sealed class LayerRoot : Entity
    {
        internal LayerRoot(int layer)
            : base(Vector2.Zero)
        {
            ZIndex = layer;
            ScrollFactor = new Vector2(Factor(layer));
        }
    }

    private sealed class Placed : Entity
    {
        internal Placed(Vector2 position, int layer, Renderer renderer)
            : base(position)
        {
            ZIndex = layer;
            Add(renderer);
        }
    }

    // Pans at a fixed velocity and turns back at the world's edges.
    private sealed class Pan : Camera
    {
        private Vector2 _velocity;

        internal Pan(Vector2 velocity)
        {
            _velocity = velocity;
            ViewportSize = World.ViewportSize;
            Teleport(Extent / 2f);
        }

        protected override void OnLateStep(in StepContext context)
        {
            Vector2 next = Center + _velocity;
            Vector2 half = ViewportSize / 2f;
            if (next.X < half.X || next.X > Extent.X - half.X)
            {
                _velocity.X = -_velocity.X;
            }

            if (next.Y < half.Y || next.Y > Extent.Y - half.Y)
            {
                _velocity.Y = -_velocity.Y;
            }

            Center += _velocity;
        }
    }
}
