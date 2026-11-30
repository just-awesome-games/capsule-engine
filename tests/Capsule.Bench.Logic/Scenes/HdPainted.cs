namespace Capsule.Bench.Logic.Scenes;

/// <summary>
/// A painted world on a 1920 by 1080 surface: three linearly sampled 4096 by 2048 parallax plates and 400 props
/// from a 4096-texel atlas page, under a camera panning along X, every texture compressed as BC7. Its
/// <c>textureBytes</c> is what such a world holds on the device.
/// </summary>
[Workload(WorkloadKind.Rendering, Surface.Hd1080)]
public sealed class HdPainted : Scene
{
    private const float Extent = 20_000f;

    private static readonly TextureHandle[] Plates =
    [
        CapsuleAssets.Painted.SkyTexture,
        CapsuleAssets.Painted.FarTexture,
        CapsuleAssets.Painted.NearTexture,
    ];

    private static readonly TextureHandle[] Props =
    [
        CapsuleAssets.Painted.Props.Prop0Texture,
        CapsuleAssets.Painted.Props.Prop1Texture,
        CapsuleAssets.Painted.Props.Prop2Texture,
        CapsuleAssets.Painted.Props.Prop3Texture,
        CapsuleAssets.Painted.Props.Prop4Texture,
        CapsuleAssets.Painted.Props.Prop5Texture,
        CapsuleAssets.Painted.Props.Prop6Texture,
        CapsuleAssets.Painted.Props.Prop7Texture,
        CapsuleAssets.Painted.Props.Prop8Texture,
        CapsuleAssets.Painted.Props.Prop9Texture,
        CapsuleAssets.Painted.Props.Prop10Texture,
        CapsuleAssets.Painted.Props.Prop11Texture,
        CapsuleAssets.Painted.Props.Prop12Texture,
        CapsuleAssets.Painted.Props.Prop13Texture,
        CapsuleAssets.Painted.Props.Prop14Texture,
        CapsuleAssets.Painted.Props.Prop15Texture,
    ];

    public HdPainted()
    {
        Camera = new Drift();
        float[] factors = [0.1f, 0.4f, 0.8f];
        for (int layer = 0; layer < Plates.Length; layer++)
        {
            Add(new Plate(Plates[layer], factors[layer], layer));
        }

        for (int index = 0; index < Workloads.Scaled(400); index++)
        {
            Vector2 at = new(Unit(index, 1) * Extent, 200f + (Unit(index, 2) * 800f));
            Add(new Prop(Props[index % Props.Length], at, 0.2f + (Unit(index, 3) * 0.3f)));
        }
    }

    protected override void CollectAssets(AssetCollection assets)
    {
        foreach (TextureHandle texture in Plates.Concat(Props))
        {
            assets.Add(texture);
        }
    }

    // A fixed scatter in [0, 1), the same on every run.
    private static float Unit(int index, uint salt)
    {
        uint x = ((uint)index * 0x9E3779B1u) ^ (salt * 0x85EBCA77u);
        x ^= x >> 16;
        x *= 0x7FEB352Du;
        x ^= x >> 15;

        return (x % 100_000) / 100_000f;
    }

    // A plate repeating along X behind the props, its bottom on the view's.
    private sealed class Plate : Entity
    {
        internal Plate(TextureHandle texture, float factor, int layer)
            : base(new Vector2(0f, World.HdViewportSize.Y - 2048f))
        {
            ScrollFactor = new Vector2(factor, 1f);
            ZIndex = layer;
            Add(new SpriteRenderer(new Sprite(texture, new TextureRegion(0, 0, 4096, 2048), Vector2.Zero)) { Tiling = new Vector2(float.PositiveInfinity, 0f) });
        }
    }

    private sealed class Prop : Entity
    {
        internal Prop(TextureHandle texture, Vector2 position, float scale)
            : base(position)
        {
            ZIndex = 3;
            Scale = new Vector2(scale);
            Add(new SpriteRenderer(new Sprite(texture, new TextureRegion(0, 0, 960, 960), new Vector2(480f, 480f))));
        }
    }

    // Pans along X at a fixed speed and turns back at the world's ends.
    private sealed class Drift : Camera
    {
        private float _velocity = 8f;

        internal Drift()
        {
            ViewportSize = World.HdViewportSize;
            Teleport(World.HdViewportSize / 2f);
        }

        protected override void OnLateStep(in StepContext context)
        {
            float half = ViewportSize.X / 2f;
            float next = Center.X + _velocity;
            if (next < half || next > Extent - half)
            {
                _velocity = -_velocity;
            }

            Center += new Vector2(_velocity, 0f);
        }
    }
}
