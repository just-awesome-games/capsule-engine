using Capsule.Bench.Logic.Cameras;
using Capsule.Bench.Logic.Entities;

namespace Capsule.Bench.Logic.Scenes;

/// <summary>10 000 static sprite entities beside 100 wanderers: the static entities a step should not visit.</summary>
/// <remarks>
/// Row <c>Props10kVariant</c> draws every prop through a variant that maps its frame to another, and row
/// <c>Props10kFilled</c> draws every prop half filled, from each edge in turn: the frame build of sprites that draw
/// a settled frame in place of the one they hold.
/// </remarks>
[Workload(WorkloadKind.Simulation)]
[Workload(WorkloadKind.Simulation, Row = Variant)]
[Workload(WorkloadKind.Simulation, Row = Filled)]
public sealed class Props10k : Scene
{
    private const string Variant = "Props10kVariant";
    private const string Filled = "Props10kFilled";

    private static readonly Sprite Mapped = new(CapsuleAssets.Textures.TerrainTexture, new TextureRegion(4, 0, 4, 4));

    public Props10k()
    {
        Camera = new ParkedCamera();
        SpriteVariant variant = new([Prop.Frame], [Mapped]);

        for (int index = 0; index < Workloads.Scaled(10_000); index++)
        {
            Prop prop = Add(new Prop(new Vector2(4f + ((index % 125) * 5f), 4f + ((index / 125) * 4.4f))));
            if (Workloads.Running == Variant)
            {
                prop.Sprite.Variant = variant;
            }
            else if (Workloads.Running == Filled)
            {
                prop.Sprite.FillOrigin = (FillOrigin)(index % 4);
                prop.Sprite.FillAmount = 0.5f;
            }
        }

        for (int index = 0; index < Workloads.Scaled(100); index++)
        {
            Add(new Wanderer(new Vector2(6f + (index * 6.3f), (index * 37) % World.ViewportSize.Y), 20f + (index % 7)));
        }
    }
}
