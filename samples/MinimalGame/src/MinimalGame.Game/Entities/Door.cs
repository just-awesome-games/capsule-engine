namespace MinimalGame.Game.Entities;

/// <summary>A portal the player walks into to leave for another room.</summary>
public sealed class Door : Entity
{
    /// <summary>The whole of <c>textures/portal.png</c>, a stone arch round a violet void.</summary>
    private static readonly Sprite Arch = new(CapsuleAssets.Textures.PortalTexture, new TextureRegion(0, 0, 16, 32));

    /// <summary>The swirl's centre in the arch, where the motes are drawn in.</summary>
    private static readonly Vector2 PortalCentre = new(8f, 17f);

    private static readonly ColorRgba PortalGlow = ColorRgba.FromHex("#c8a0ff");

    private static readonly ColorRgba PlateColor = new(24, 24, 32);

    /// <summary>Where the door leads.</summary>
    [Authorable]
    public SceneExit Exit { get; } = new(Arch.Bounds.Size);

    /// <summary>The name of the room the door leads to, shown on a plate over the arch.</summary>
    [Authorable(Required = true)]
    public TextKey Leads { get; private set; }

    /// <param name="spawn">The doorway's top-left corner.</param>
    public Door(EntitySpawn spawn)
        : base(spawn)
    {
        Add(Exit);

        // Behind the player walking through it, and in front of the hills.
        ZIndex = -5;
        Add(new SpriteRenderer(Arch));

        // Centre the plate over the arch before adding the other visuals to the door.
        Rect arch = GetRenderBounds().Translated(-WorldPosition);
        BoxContainer plate = new(Axis.Horizontal, Anchor.Bottom, new Vector2(arch.Center.X, arch.Top - 2f))
        {
            Parent = this,
            Padding = new Insets(3f, 1f, 3f, 1f),
        };
        plate.Add(new ColorRect { Color = PlateColor });
        new ScreenEntity(Anchor.TopLeft, Vector2.Zero) { Parent = plate }.Add(new Label(CapsuleAssets.Fonts.MenuFont, Leads));

        // Motes drawn in to the portal's heart. Local space keeps them with the door wherever it stands.
        // Each is brightest on the rim, dims on the way in and vanishes on reaching the heart, whatever its
        // speed. The lifetime only bounds a mote that never arrives.
        Add(new ParticleEmitter(Sprite.White, capacity: 24)
        {
            Space = ParticleSpace.Local,
            Offset = PortalCentre,
            Shape = EmitShape.Ring(7f),
            RadialSpeed = (-20f, -16f),
            Rate = 40f,
            Lifetime = (0.5f, 0.5f),
            KillZone = Shape2D.Circle(PortalCentre, 2f),
            Scale = (2f, 2f),
            ScaleOverLifetime = Curve.Linear(1f, 0.5f),
            Color = Glow.FadeToClear(PortalGlow),
            Blend = BlendMode.Additive,
        });
    }
}
