using System.Numerics;
using Capsule.Animation;
using Capsule.Rendering;

namespace Capsule.Particles;

public sealed partial class ParticleEmitter
{
    /// <inheritdoc/>
    protected internal override void Draw(FrameView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        // Thrown before the cull, which would otherwise make the throw depend on where the particles are.
        ParticleLight? light = Light;
        if (light is not null && view.Space == RenderSpace.Screen)
        {
            throw new InvalidOperationException(
                "A particle light is world-only: the screen layer is never lit. Put the emitter on a world entity, or set its Light to null.");
        }

        bool culls = view.TryGetCullRegion(out Rect region);
        Rect bounds = Bounds;
        bool unculled = !culls || Encloses(region, bounds);

        if (!unculled && (bounds.IsEmpty || !bounds.Intersects(region)))
        {
            return;
        }

        ReadOnlySpan<Sprite> frames = Frames;
        FrameMode mode = frames.Length == 1 ? FrameMode.RandomAtSpawn : FrameMode;

        // A light's size at unit scale. A light that adds nothing is left out, as the view would drop it.
        bool lights = light is { Intensity: > 0f };
        ParticleLight lit = light.GetValueOrDefault();
        Vector2 lightExtent = lights ? PointLight.Extent(lit.Sprite, lit.Radius) : Vector2.Zero;

        Curve scaleOverLifetime = ScaleOverLifetime;
        Gradient color = Color;

        // A held emitter skips its step, and a particle's last motion would otherwise replay on every
        // frame of the hold. Only a particle spawned before this step began draws still.
        bool held = Entity!.Held;
        int step = Entity.Scene.StepsBegun;

        bool local = Space == ParticleSpace.Local;
        Transform2D previousFrame = default;
        Transform2D currentFrame = default;
        float previousTurn = 1f;
        float currentTurn = 1f;
        bool frameFlipX = false;
        bool frameFlipY = false;
        if (local)
        {
            previousFrame = Frame(PreviousRenderTransform);
            currentFrame = Frame(RenderTransform);

            // A mirror conjugates a particle's own turn, as it does a child entity's.
            previousTurn = previousFrame.Mirrored ? -1f : 1f;
            currentTurn = currentFrame.Mirrored ? -1f : 1f;
            frameFlipX = currentFrame.Scale.X < 0f;
            frameFlipY = currentFrame.Scale.Y < 0f;
        }

        // A particle whose path, grown by the farthest reach any particle's sprite has, misses the region draws nothing.
        // It is skipped before its frame is built, because a wide emitter shows only a few of its particles. Slack of a
        // thousandth of the reach and a unit covers rounding where the view's own test reaches the same edge.
        Vector2 reach = new((BoundsRadius * 1.001f) + 1f);

        for (int index = 0; index < _alive; index++)
        {
            ref readonly Particle particle = ref _particles[index];
            bool still = held && particle.SpawnStep != step;

            Vector2 previousPosition = still ? particle.Position : particle.PreviousPosition;
            Vector2 position = particle.Position;
            if (local)
            {
                previousPosition = previousFrame.TransformPoint(previousPosition);
                position = currentFrame.TransformPoint(position);
            }

            if (!unculled && !Rect.Sweep(previousPosition, position, reach).Intersects(region))
            {
                continue;
            }

            float t = (float)particle.Age / particle.Lifetime;
            float scale = particle.Scale * scaleOverLifetime.Evaluate(t);
            ColorRgba tint = color.Evaluate(t);

            // A negative scale mirrors the sprite and its light about the pivot. It folds into the flips, and both
            // intents carry its magnitude.
            bool mirrored = scale < 0f;
            scale = MathF.Abs(scale);
            bool flipX = particle.FlipX ^ frameFlipX ^ mirrored;
            bool flipY = particle.FlipY ^ frameFlipY ^ mirrored;

            float previousRotation = still ? particle.Rotation : particle.PreviousRotation;
            float rotation = particle.Rotation;
            if (local)
            {
                previousRotation = previousFrame.Rotation + (previousTurn * previousRotation);
                rotation = currentFrame.Rotation + (currentTurn * rotation);
            }

            if (!frames.IsEmpty)
            {
                Sprite frame = frames[FrameOf(particle, mode, frames.Length)];
                SpriteIntent intent = new(
                    frame,
                    previousPosition,
                    position,
                    previousRotation,
                    rotation,
                    new Vector2(frame.Region.Width, frame.Region.Height) * scale,
                    flipX,
                    flipY,
                    tint,
                    Blend);

                if (unculled)
                {
                    view.AddUnculled(in intent);
                }
                else
                {
                    view.Add(in intent);
                }
            }

            // The view culls each light on its own.
            if (lights)
            {
                view.Add(new LightIntent(lit.Sprite, previousPosition, position, previousRotation, rotation, lightExtent * scale, flipX, flipY, tint, lit.Intensity));
            }
        }
    }

    // The frame index a particle draws at its age.
    private int FrameOf(in Particle particle, FrameMode mode, int frames) => mode switch
    {
        FrameMode.Clip => _clip?.FrameIndexAt(particle.Age) ?? particle.Age % frames,
        FrameMode.OverLife => _clip is { } clip
            ? clip.FrameIndexAt((int)((long)particle.Age * clip.Duration / particle.Lifetime))
            : (int)((long)particle.Age * frames / particle.Lifetime) % frames,
        _ => particle.SpriteIndex,
    };

    // Replaces min and max with the world box of the local box's corners placed through both frames.
    private static void PlaceBox(in Transform2D previous, in Transform2D current, ref Vector2 min, ref Vector2 max)
    {
        Vector2 lower = min;
        Vector2 upper = max;
        min = new Vector2(float.PositiveInfinity);
        max = new Vector2(float.NegativeInfinity);

        for (int corner = 0; corner < 4; corner++)
        {
            Vector2 point = new((corner & 1) == 0 ? lower.X : upper.X, (corner & 2) == 0 ? lower.Y : upper.Y);
            Vector2 placedPrevious = previous.TransformPoint(point);
            Vector2 placedCurrent = current.TransformPoint(point);
            min = Vector2.Min(min, Vector2.Min(placedPrevious, placedCurrent));
            max = Vector2.Max(max, Vector2.Max(placedPrevious, placedCurrent));
        }
    }

    // The farthest a light reaches from its particle at unit scale: its sprite's farthest corner from the pivot, at the
    // size the radius draws it.
    private static float LightReach(ParticleLight? light)
    {
        if (light is not { Intensity: > 0f } lit)
        {
            return 0f;
        }

        // The light draws its region scaled evenly to its extent, which carries the farthest corner with it.
        Sprite sprite = lit.Sprite;
        Vector2 extent = PointLight.Extent(sprite, lit.Radius);

        return extent.X <= 0f ? 0f : LargestReach(new ReadOnlySpan<Sprite>(in sprite)) * extent.X / sprite.Region.Width;
    }

    // The farthest any frame's region reaches from the pivot it is drawn at, its farthest corner. A flip mirrors the
    // region about the pivot and a turn spins it there, and neither moves that corner farther.
    private static float LargestReach(ReadOnlySpan<Sprite> sprites)
    {
        float max = 0f;
        foreach (Sprite sprite in sprites)
        {
            TextureRegion region = sprite.Region;
            float x = MathF.Max(MathF.Abs(sprite.Pivot.X), MathF.Abs(region.Width - sprite.Pivot.X));
            float y = MathF.Max(MathF.Abs(sprite.Pivot.Y), MathF.Abs(region.Height - sprite.Pivot.Y));
            max = MathF.Max(max, MathF.Sqrt((x * x) + (y * y)));
        }

        return max;
    }
}
