using Capsule.Bench.Logic.UI;

namespace Capsule.Bench.Logic.Entities;

/// <summary>
/// A sprite under a name plate standing centred on its head, which bobs about its home unless held still. The plate is
/// laid out in the world, or hand-placed on a plain child.
/// </summary>
public sealed class Plated : Entity
{
    private const float Reach = 6f;
    private const int PeriodSteps = 90;

    private static readonly Sprite Frame = new(CapsuleAssets.Textures.TerrainTexture, new TextureRegion(0, 0, 8, 8));
    private static readonly ColorRgba PlateColor = new(24, 24, 32);

    private readonly Vector2 _home;
    private readonly bool _bobs;
    private int _tick;

    public Plated(Vector2 home, int phase, bool bobs, bool laidOut)
        : base(home)
    {
        _home = home;
        _bobs = bobs;
        _tick = phase % PeriodSteps;
        Add(new SpriteRenderer(Frame));

        if (laidOut)
        {
            BoxContainer plate = new(Axis.Horizontal, Anchor.Bottom, new Vector2(4f, -2f)) { Parent = this, Padding = new Insets(2f) };
            plate.Add(new ColorRect { Color = PlateColor });
            _ = new Caption(Anchor.TopLeft, Vector2.Zero, "north") { Parent = plate };
        }
        else
        {
            Entity plate = new(this, new Vector2(-10f, -16f));
            plate.Add(new ColorRect(new Vector2(28f, 14f)) { Color = PlateColor });
            plate.Add(new Label(BitmapFont.Default, "north") { Offset = new Vector2(2f) });
        }
    }

    protected override void OnStep(in StepContext context)
    {
        if (_bobs)
        {
            _tick = (_tick + 1) % PeriodSteps;
            Position = _home + new Vector2(0f, Reach * DeterministicMath.Sin(MathF.Tau * _tick / PeriodSteps));
        }
    }
}
