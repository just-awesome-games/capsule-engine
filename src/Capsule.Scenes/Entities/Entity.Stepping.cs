namespace Capsule.Scenes;

// Whether the entity steps. It resolves on attach, and again at the top of any step that follows a
// change to the scene's pause or freeze or to any entity's StepMode, or a parent write that changed the
// mode it resolves to.
public partial class Entity
{
    private StepMode _resolvedStepMode = StepMode.Pausable;

    /// <summary>
    /// When this entity and its components step against the scene's <see cref="Scene.Paused"/> and
    /// <see cref="Scene.Freeze"/>. A write takes effect from the next step.
    /// </summary>
    public StepMode StepMode
    {
        get;

        set
        {
            if ((uint)value > (uint)StepMode.UnlessPaused)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The value names no StepMode. Pass one of its declared members.");
            }

            if (value == field)
            {
                return;
            }

            field = value;
            SceneOrNull?.InvalidateHolds();
        }
    }

    // Whether this step skips the entity's step and late step, its components' and its contact and
    // screen settles. It still draws, collides and runs its structural hooks.
    internal bool Held { get; private set; }

    // A parent precedes its children in the scene's list and attaches before them. An inherited mode
    // is one read of the parent's resolved mode.
    internal void ResolveHold(bool paused, bool frozen)
    {
        _resolvedStepMode = ModeUnderParent;
        Held = _resolvedStepMode.Holds(paused, frozen);
    }

    // Whether the mode the entity resolves to under its parent now differs from the one it resolved.
    internal bool HoldMoved => ModeUnderParent != _resolvedStepMode;

    private StepMode ModeUnderParent =>
        StepMode == StepMode.Inherit ? _parent?._resolvedStepMode ?? StepMode.Pausable : StepMode;
}
