using System.Numerics;
using Capsule.Rendering;
using Capsule.UI;

namespace Capsule.Scenes;

// Whether the entity draws, the colour and flash it draws with and whether it is lit, each composed down the
// tree and cached with the same lazy staleness as the world transform.
public partial class Entity
{
    // The tint and the visibility composed with every ancestor's. A write above marks them stale, and the
    // next read recomposes them from the nearest valid ancestor down. Invariant: a stale entity's
    // descendants are also stale.
    private ColorRgba _treeTint = ColorRgba.White;
    private bool _shownInTree = true;
    private bool _unlitInTree;

    // The flash composed with every ancestor's, the colour in RGB and the amount in alpha.
    private ColorRgba _treeFlash;

    private bool _appearanceStale = true;

    /// <summary>
    /// Whether this entity and its subtree draw, defaulting to true. A hidden entity still steps, collides, plays sound and
    /// reports to its notifiers, and a <see cref="UI.Focusable"/> in its subtree takes no focus.
    /// </summary>
    public bool Visible
    {
        get;

        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            StaleAppearance(shows: true);

            // A hidden screen entity takes no slot in a container parent.
            if (OnScreen)
            {
                ScreenEntity.Reflow(_parent);
            }
        }
    } = true;

    /// <summary>
    /// The colour multiplied into every renderer beneath this entity, alpha included, after each
    /// ancestor's, where the default white changes nothing.
    /// </summary>
    public ColorRgba Tint
    {
        get;

        set
        {
            if (field == value)
            {
                return;
            }

            bool shows = value.A != field.A;
            field = value;
            StaleAppearance(shows);
        }
    } = ColorRgba.White;

    /// <summary>
    /// How far every sprite drawn beneath this entity is mixed towards <see cref="FlashColor"/>, from
    /// 0 to 1, where the default 0 changes nothing. Lights and lines do not flash.
    /// </summary>
    /// <remarks>
    /// The mix applies after <see cref="Tint"/> and after any material's own shader. A mix of 1 draws each
    /// sprite as a silhouette of the flash colour in the shape its material draws, such as a palette's
    /// opaque slots, and fades with the tint's alpha. An ancestor's flash applies over this entity's.
    /// </remarks>
    public float Flash
    {
        get;

        set
        {
            Guard.InUnit(value, nameof(value));
            if (field == value)
            {
                return;
            }

            field = value;
            StaleAppearance(shows: false);
        }
    }

    /// <summary>
    /// Whether this entity and every entity beneath it draw at their own colours, untouched by the scene's light.
    /// </summary>
    /// <remarks>
    /// Neither <see cref="Scene.Ambient"/> nor any light multiplies an unlit draw, whatever its material. A child
    /// beneath an unlit entity cannot be lit again. A light beneath it still lights, and a material it draws with
    /// can read the light itself through <c>SampleLight</c>.
    /// </remarks>
    public bool Unlit
    {
        get;

        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            StaleAppearance(shows: false);
        }
    }

    /// <summary>The colour <see cref="Flash"/> mixes towards, white by default. Its alpha is ignored.</summary>
    public ColorRgba FlashColor
    {
        get;

        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            StaleAppearance(shows: false);
        }
    } = ColorRgba.White;

    /// <summary>
    /// The material the renderers on this entity draw with where they name none of their own, and null for the
    /// engine's own sprite shader, the default.
    /// </summary>
    /// <remarks>
    /// Unlike <see cref="Tint"/> and <see cref="Flash"/> it does not reach child entities, and each child sets its own.
    /// A material held at construction is loaded with the
    /// scene. One set later is too where this entity's class reads its shader and textures from <c>CapsuleAssets</c> or
    /// adds it in <see cref="CollectAssets"/>, and otherwise loads on its first draw.
    /// </remarks>
    /// <example>
    /// A figure of several parts, recoloured as one:
    /// <code>
    /// avatar.Add(new SpriteRenderer(Body));
    /// avatar.Add(new SpriteRenderer(Hat));
    /// avatar.Material = Palette;
    /// </code>
    /// </example>
    public Material? Material { get; set; }

    /// <summary>Returns the smallest rect covering the renderer bounds of this entity and all its descendants.</summary>
    /// <remarks>
    /// Includes hidden renderers and skips empty <see cref="Renderer.Bounds"/>. The result is in world units
    /// before camera scroll under a world root, or canvas pixels with anchors resolved under a screen root.
    /// An empty result is positioned at this entity's origin in the same space.
    /// </remarks>
    public Rect GetRenderBounds()
    {
        Rect bounds = default;
        Include(this, ref bounds);

        return bounds.IsEmpty ? new Rect(WorldPosition + SpaceOrigin, Vector2.Zero) : bounds;

        static void Include(Entity entity, ref Rect bounds)
        {
            foreach (Component component in entity.Components)
            {
                if (component is Renderer renderer && renderer.Bounds is { IsEmpty: false } drawn)
                {
                    bounds = bounds.IsEmpty ? drawn : Rect.Union(bounds, drawn);
                }
            }

            foreach (Entity child in entity.Children)
            {
                Include(child, ref bounds);
            }
        }
    }

    // Whether this entity and every ancestor is visible. Focus reads this and not the tint. A faded
    // item can still hold the focus.
    internal bool ShownInTree
    {
        get
        {
            ResolveAppearance();
            return _shownInTree;
        }
    }

    // Whether this entity's renderers draw, the tint and flash they draw with and whether they are unlit. The
    // flash is the colour in RGB and the amount in alpha, transparent when nothing here or above flashes. A
    // hidden entity and a fully faded one both draw nothing.
    internal bool TryGetDrawStyle(out ColorRgba tint, out ColorRgba flash, out bool unlit)
    {
        ResolveAppearance();
        tint = _treeTint;
        flash = _treeFlash;
        unlit = _unlitInTree;

        return _shownInTree && tint.A != 0;
    }

    private void ResolveAppearance()
    {
        if (!_appearanceStale)
        {
            return;
        }

        if (_parent is { } parent)
        {
            parent.ResolveAppearance();
            _shownInTree = Visible && parent._shownInTree;
            _unlitInTree = Unlit || parent._unlitInTree;
            _treeTint = Tint == ColorRgba.White ? parent._treeTint : ColorRgba.Multiply(parent._treeTint, Tint);
            _treeFlash = ComposeFlash(parent._treeFlash);
        }
        else
        {
            _shownInTree = Visible;
            _unlitInTree = Unlit;
            _treeTint = Tint;
            _treeFlash = ComposeFlash(default);
        }

        _appearanceStale = false;
    }

    // This entity's mix then the parent's over it, which is one mix: the amount left unmixed is the
    // product of what each leaves, and the colour is each colour weighted by what it contributes.
    private ColorRgba ComposeFlash(ColorRgba parent)
    {
        if (Flash == 0f)
        {
            return parent;
        }

        if (parent.A == 0)
        {
            return FlashColor with { A = Unit(Flash) };
        }

        float above = parent.A / 255f;
        float amount = 1f - ((1f - Flash) * (1f - above));
        float own = Flash * (1f - above) / amount;
        float inherited = above / amount;

        return new ColorRgba(
            Unit(((FlashColor.R * own) + (parent.R * inherited)) / 255f),
            Unit(((FlashColor.G * own) + (parent.G * inherited)) / 255f),
            Unit(((FlashColor.B * own) + (parent.B * inherited)) / 255f),
            Unit(amount));
    }

    private static byte Unit(float value) => (byte)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f);

    // Stops at an entity already stale, because the invariant makes everything beneath it stale too.
    // A parent change re-stales the subtree through the transform's full walk instead. A write that can
    // show or hide the subtree walks it whole and wakes what rests in it, since only what draws can rest
    // and a renderer at rest counts as drawn. Colour, flash and lighting leave it at rest.
    private void StaleAppearance(bool shows)
    {
        if (_appearanceStale && !shows)
        {
            return;
        }

        _appearanceStale = true;
        if (shows && _holdsRest)
        {
            WakeRenderers();
        }

        foreach (Entity child in Children)
        {
            child.StaleAppearance(shows);
        }
    }
}
