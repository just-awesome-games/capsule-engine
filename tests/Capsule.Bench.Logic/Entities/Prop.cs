namespace Capsule.Bench.Logic.Entities;

/// <summary>A static 4 by 4 sprite that never steps.</summary>
public sealed class Prop : Entity
{
    public static readonly Sprite Frame = new(CapsuleAssets.Textures.TerrainTexture, new TextureRegion(0, 0, 4, 4));

    public SpriteRenderer Sprite { get; }

    public Prop(Vector2 position)
        : base(position) => Sprite = Add(new SpriteRenderer(Frame));
}
