using System.Numerics;
using System.Runtime.CompilerServices;
using Capsule.Diagnostics;
using Capsule.Scenes;
using Capsule.UI;

namespace Capsule.Rendering;

/// <summary>
/// A component that draws. A scene walks its renderers by draw key, lowest first.
/// </summary>
/// <remarks>
/// A renderer's key is its entity's <see cref="Entity.ZIndex"/> summed up the ancestry, as far as an
/// entity whose <see cref="Entity.ZIndexIsAbsolute"/> is set, plus this renderer's <see cref="ZIndex"/>.
/// Equal keys keep entity order, and attachment order within an entity, which draws a later renderer over
/// an earlier one. A renderer is placed by its entity's <see cref="RenderTransform"/> and carries no turn
/// or size of its own. Coordinates are Y-down, in world units under a world root and canvas pixels under a
/// screen root.
/// </remarks>
public abstract class Renderer : Component
{
    // Whether the frame before dropped all this renderer offered. The next frame then sees whether it can rest.
    private bool _dropped;

    // Whether what this renderer offers a frame follows from its entity's transform and from state whose
    // every write calls Wake. The scene then lets it rest while it stands still out of view.
    private readonly bool _restsWhenStill;

    // Where its scene's rest grid holds this renderer while it rests, and -1 while frames draw it.
    internal int RestSlot { get; private set; } = -1;

    /// <summary>This renderer's offset from its entity's summed <see cref="Entity.ZIndex"/>, zero by default.</summary>
    /// <remarks>The two values add as a <see cref="long"/> and neither is clamped.</remarks>
    /// <exception cref="InvalidOperationException">It is changed inside a <see cref="Draw"/>.</exception>
    public int ZIndex
    {
        get;

        set
        {
            if (field == value)
            {
                return;
            }

            Entity?.SceneOrNull?.Drawing.ThrowIfDrawing("set a renderer's ZIndex");
            Entity?.SceneOrNull?.Drawing.Changing(Entity, band: false);
            field = value;
        }
    }

    /// <summary>Whether this renderer draws, true by default.</summary>
    /// <remarks>
    /// A hidden renderer gives its <see cref="ScreenEntity"/> nothing to fit, and changes nothing else. An
    /// entity or ancestor hidden through <see cref="Entity.Visible"/> also stops it drawing.
    /// </remarks>
    public bool Visible
    {
        get;
        set => Write(ref field, value, fits: true);
    } = true;

    /// <summary>
    /// The material this renderer draws with, and null for its entity's <see cref="Entity.Material"/>, the
    /// default, which is the engine's own sprite shader where the entity names none.
    /// </summary>
    /// <remarks>
    /// Neighbouring sprites draw in one batch when they share a texture and a material instance.
    /// A material held at construction is loaded with the scene. One set later is too where its owner's
    /// class reads its shader and textures from <c>CapsuleAssets</c> or adds it in <c>CollectAssets</c>, and
    /// otherwise loads on its first draw.
    /// <see cref="Entity.Tint"/> and <see cref="Entity.Flash"/> apply whatever the material.
    /// </remarks>
    public Material? Material { get; set; }

    /// <summary>A renderer attached to no entity.</summary>
    protected Renderer()
    {
    }

    private protected Renderer(bool restsWhenStill)
    {
        _restsWhenStill = restsWhenStill;
    }

    /// <summary>
    /// The rect this renderer covers, in the space it draws in: world units under a world root, or
    /// canvas pixels with every anchor resolved under a screen root. It reads the entity's current
    /// world transform.
    /// </summary>
    /// <remarks>
    /// A moving entity reports where the next frame places it, not where the last frame drew it.
    /// <para>
    /// This is the box the renderer claims, not the texels it draws. A sized label with hidden text
    /// still reports its box. It reads empty while attached to no entity, and empty is the default
    /// for a renderer with no rect to report.
    /// </para>
    /// </remarks>
    public virtual Rect Bounds => default;

    /// <summary>
    /// The transform this renderer draws by: its entity's <see cref="Entity.WorldTransform"/> with every
    /// <see cref="ScreenEntity.Anchor"/> above it resolved, in world units under a plain root and canvas pixels
    /// under a screen entity root. Reads <see cref="Transform2D.Identity"/> while attached to no entity.
    /// </summary>
    /// <remarks>
    /// An intent takes its position from <c>RenderTransform.TransformPoint(Offset)</c>, its rotation from
    /// the transform, and its extent from its texels or size times the transform's scale. A renderer
    /// built this way places itself correctly on either layer.
    /// </remarks>
    protected Transform2D RenderTransform
    {
        // Every Draw reads both transforms, and a call for each costs the frame build measurably once a
        // renderer's Draw outgrows the JIT's inlining budget.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Entity is { } entity ? Placed(entity.World, entity) : Transform2D.Identity;
    }

    /// <summary>
    /// <see cref="RenderTransform"/> as of the previous step, which an intent interpolates from. Reads
    /// <see cref="Transform2D.Identity"/> while attached to no entity.
    /// </summary>
    protected Transform2D PreviousRenderTransform
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Entity is { } entity ? PreviousPlaced(entity.PreviousWorld, entity) : Transform2D.Identity;
    }

    // A renderer at rest stands out of the draw order, and frames pass it by without asking it to draw.
    internal bool Resting => RestSlot >= 0;

    // The width this renderer asks of the screen entity it fills, where a renderer that wraps prefers no more
    // than `cap`. One that draws nothing of a size asks for nothing.
    internal virtual float MeasureWidth(float cap) => 0f;

    // The height it asks once its entity is `width` wide.
    internal virtual float MeasureHeight(float width) => 0f;

    // The extent a drawn size axis asks for, which a mirrored axis asks for too and a non-finite one does not.
    private protected static float Extent(float axis) => float.IsFinite(axis) ? Math.Abs(axis) : 0f;

    // Whether reach lies wholly inside region, where nothing drawn within it needs the view's own cull.
    private protected static bool Encloses(in Rect region, in Rect reach) =>
        !reach.IsEmpty && reach.Left >= region.Left && reach.Top >= region.Top && reach.Right <= region.Right && reach.Bottom <= region.Bottom;

    // A renderer joining or leaving an entity changes what the entity fits.
    internal override void OnAttachedTo(Entity entity)
    {
        base.OnAttachedTo(entity);
        ScreenEntity.Remeasure(entity);
    }

    internal override void OnDetachingFrom(Entity entity)
    {
        base.OnDetachingFrom(entity);
        ScreenEntity.Remeasure(entity);
    }

    // Whether the frame before dropped all this renderer offered, and it is one that can rest.
    internal bool MayRest => _dropped;

    // A frame kept nothing this renderer offered.
    internal void NoteDropped() => _dropped = _restsWhenStill;

    // The rest grid files this renderer at a slot, or lets it go at -1. Either way it starts again from
    // awake, and a frame must drop it whole once more before it rests.
    internal void FileAt(int slot)
    {
        RestSlot = slot;
        _dropped = false;
    }

    // What this renderer offers may have changed, and the next frame asks it again. One at rest goes back
    // into the draw order first.
    internal void Wake()
    {
        if (Resting)
        {
            Entity!.SceneOrNull!.Drawing.Recall(this);
        }

        _dropped = false;
    }

    // Writes a value Draw reads and wakes this renderer. fits says whether a screen entity's rect fits the value too.
    // A write that changes nothing leaves a renderer at rest and a layout solved.
    private protected void Write<T>(ref T held, T value, bool fits = false)
    {
        if (EqualityComparer<T>.Default.Equals(held, value))
        {
            return;
        }

        held = value;
        Wake();
        if (fits)
        {
            ScreenEntity.Remeasure(Entity);
        }
    }

    private static Transform2D Placed(in Transform2D world, Entity entity) =>
        world.With(world.Position + entity.SpaceOrigin, world.Scale);

    private static Transform2D PreviousPlaced(in Transform2D world, Entity entity) =>
        world.With(world.Position + entity.PreviousSpaceOrigin, world.Scale);

    /// <summary>
    /// Writes this renderer's intent onto the frame being built. The frame is already cleared and
    /// its camera is set.
    /// </summary>
    /// <remarks>
    /// A frame is built on the first read of <see cref="SceneSimulation.View"/> after a step, and on
    /// the first read before any step. Draw runs at most once per step and never when nothing reads the
    /// view. It only writes <paramref name="view"/>. Game state changes in a step. A
    /// Draw that adds, removes or reparents an entity, attaches or detaches a component, or changes a
    /// ZIndex or <see cref="Scene.YSort"/> throws <see cref="InvalidOperationException"/>.
    /// </remarks>
    protected internal abstract void Draw(FrameView view);

    /// <inheritdoc/>
    protected internal override void OnDebugPanel(DebugPanel panel)
    {
        panel.Toggle("Visible", Visible, value => Visible = value);
        panel.Field("ZIndex", ZIndex);
        panel.Field("Material", (Material ?? Entity?.Material) is { } material ? material.Shader.Name : "default");
    }
}
