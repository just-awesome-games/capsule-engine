namespace MinimalGame.Game.Entities;

/// <summary>A low block that travels its placement's path at a steady speed and brightens while a body stands on it.</summary>
public sealed class Shuttle : Entity
{
    private const float TravelSpeed = 48f;
    private static readonly Vector2 Size = new(24f, 8f);
    private static readonly ColorRgba Empty = ColorRgba.FromHex("#5a8870");
    private static readonly ColorRgba Ridden = ColorRgba.FromHex("#8fd4ae");

    /// <summary>
    /// The points the block travels, relative to its placement. A path that ends where it starts loops,
    /// and any other runs to its end and back.
    /// </summary>
    [Authorable]
    public Path2D Path { get; private set; } = new(Vector2.Zero, new Vector2(48f, 0f));

    public Shuttle(EntitySpawn spawn)
        : base(spawn)
    {
        BoxCollider2D deck = new(Size) { Layer = CollisionLayers.Platform };
        ColorRect paint = new(Size) { Color = Empty };
        RiderWatch riders = new(deck);
        riders.Entered += _ => paint.Color = Ridden;
        riders.Exited += _ => paint.Color = riders.Count > 0 ? Ridden : Empty;
        Add(deck);
        Add(paint);
        Add(riders);
        Add(new PathFollower2D(Path) { Speed = TravelSpeed, Loop = Path.Closed ? LoopMode.Repeat : LoopMode.PingPong });
    }
}
