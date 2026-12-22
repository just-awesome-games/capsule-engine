using Capsule.Animation;
using Capsule.Assets;
using Capsule.Diagnostics;

namespace Capsule.Scenes;

/// <summary>
/// One capability attached to an <see cref="Scenes.Entity"/>, such as a renderer, a collider, an
/// animator, or a game's own.
/// </summary>
/// <remarks>
/// A component has no position of its own and reads its entity's position and scene through the
/// entity. The scene steps components after their entity, in attachment order.
/// </remarks>
public abstract class Component
{
    private bool _started;

    // The sequences CreateSequence made, stopped as the component leaves its scene. Null until the first.
    private List<Sequence>? _sequences;

    // Whether RunStep runs OnEngineStep. The constructor of an engine type that overrides it sets this,
    // and every other component skips a virtual call each step.
    private protected bool EngineSteps;

    // The walks its entity counts it in. FollowSteps keeps them equal to Walks.
    private StepWalks _counted;

    // Which of OnStep and OnLateStep the class overrides, read as the component is built.
    private readonly StepWalks _hooks;

    // One more than the stamp of the component attached before it, which keeps stamps rising along the list.
    internal int AttachStamp { get; set; }

    /// <summary>The entity this component is attached to, or null until it is attached.</summary>
    public Entity? Entity { get; internal set; }

    /// <summary>Whether the entity holding this component has joined a scene.</summary>
    protected bool InScene { get; private set; }

    /// <summary>Creates a component, which steps only when its class overrides <see cref="OnStep"/> or <see cref="OnLateStep"/>.</summary>
    protected Component() => _hooks = ClassTraits.Walks(GetType());

    /// <summary>The run of this component's entity's <see cref="Capsule.Scenes.Entity.Scene"/>.</summary>
    /// <exception cref="InvalidOperationException">
    /// This component is on no entity, is on an entity in no scene outside the entity's removal hooks, or
    /// its scene has not started. Read the run from <see cref="OnAddedToScene"/> onwards.
    /// </exception>
    public Run Run => (Entity?.SceneOrNull ?? Entity?.LeavingScene) is { } scene
        ? scene.Run
        : throw new InvalidOperationException($"{GetType().Name} is on no entity in a scene and has no run yet. {Scene.NoRunYet}");

    /// <summary>The run's deterministic random source, <see cref="Capsule.Run.Random"/>.</summary>
    public RandomSource Random => Run.Random;

    /// <summary>Runs as this component is attached to <paramref name="entity"/>, before any scene hook.</summary>
    /// <remarks>
    /// Attach the components this one brings here. They follow this one in attachment order, and this one
    /// steps first. It runs even when the entity is queued to leave its scene. Throwing leaves this
    /// component unattached, and the parts it attached before the throw stay attached.
    /// </remarks>
    protected internal virtual void OnAttached(Entity entity)
    {
    }

    /// <summary>
    /// Runs as this component is detached from <paramref name="entity"/>, after
    /// <see cref="OnRemovedFromScene"/>, with <see cref="Entity"/> already null.
    /// </summary>
    /// <remarks>Detach what <see cref="OnAttached"/> attached here. Leaving a scene detaches nothing.</remarks>
    protected internal virtual void OnDetached(Entity entity)
    {
    }

    /// <summary>
    /// Advances this component by one fixed step, after its entity has stepped and in attachment order. A
    /// component steps only after <see cref="OnStart"/> has run.
    /// </summary>
    protected internal virtual void OnStep(in StepContext context)
    {
    }

    /// <summary>
    /// Advances this component a second time, after its entity's late step and in attachment order, once
    /// every entity has stepped and contacts have settled. The scene calls this only after
    /// <see cref="OnStart"/>.
    /// </summary>
    protected internal virtual void OnLateStep(in StepContext context)
    {
    }

    /// <summary>
    /// Draws this component's debug geometry through <see cref="Diagnostics.DebugDraw"/>. Called
    /// once per fixed step after the step has fully settled, with every position, contact and the
    /// camera's framing final, and only while a debug overlay is attached.
    /// </summary>
    /// <remarks>
    /// Draw here and change nothing. A run with the overlay must behave as one without it.
    /// </remarks>
    protected internal virtual void OnDebugDraw()
    {
    }

    /// <summary>
    /// Fills this component's section of the debug overlay's panel. Write one
    /// <see cref="DebugPanel.Field(string, string?)"/> per value worth reading, and one
    /// <see cref="DebugPanel.Command"/> or <see cref="DebugPanel.Toggle"/> per action worth
    /// offering.
    /// </summary>
    /// <remarks>
    /// The section is headed by the component's type name and shows fields first, then commands and
    /// toggles, in write order within each group. A command or toggle runs inside the next stepped
    /// tick, ahead of the scene's own step. Called only while the overlay is showing this
    /// component's entity, and only after <see cref="OnStart"/>. Write the panel and change nothing
    /// outside a command. A run whose panel was opened must behave as one whose panel was not.
    /// </remarks>
    protected internal virtual void OnDebugPanel(DebugPanel panel)
    {
    }

    /// <summary>
    /// Runs once, before this component's first step and after everything added alongside it has joined.
    /// Its entity has started and is in a scene by then.
    /// </summary>
    /// <remarks>
    /// Search the scene from here. Attaching to an entity that has already started and is in a
    /// scene runs this immediately. Attaching to an entity out of a scene, or one queued to leave,
    /// waits until that entity is in a scene again. A started component moved to another entity does
    /// not run it again.
    /// </remarks>
    protected internal virtual void OnStart()
    {
    }

    /// <summary>
    /// Runs once the component's entity is in a scene, with <see cref="Entity"/> and its
    /// <see cref="Scenes.Entity.Scene"/> both set. Attaching to an entity the scene has already joined
    /// runs this immediately.
    /// </summary>
    /// <remarks>
    /// Register with the scene here. The scene's other contents may not exist yet. Find them in
    /// <see cref="OnStart"/>.
    /// </remarks>
    protected internal virtual void OnAddedToScene()
    {
    }

    /// <summary>
    /// Runs once the component's entity is no longer in a scene, or once the component is detached from an
    /// entity that was. Release anything registered in <see cref="OnAddedToScene"/> here.
    /// </summary>
    /// <remarks>
    /// As the entity leaves, <see cref="Run"/> and its <see cref="Entity.Scene"/> reach the scene it is leaving. On a
    /// detach, <see cref="Entity"/> is already null and <see cref="Run"/> throws. <see cref="OnDetached"/> follows and
    /// is handed the entity.
    /// </remarks>
    protected internal virtual void OnRemovedFromScene()
    {
    }

    /// <summary>Creates a sequence this component steps, which stops as the component leaves its scene.</summary>
    /// <remarks>
    /// It stops after <see cref="OnRemovedFromScene"/> returns, and the hook can read <see cref="Sequence.IsRunning"/>
    /// to undo what the routine set. It stops as <see cref="Entity.CreateSequence"/>'s does otherwise.
    /// </remarks>
    protected Sequence CreateSequence() => Scenes.Entity.Bind(ref _sequences);

    // The waits a component gives resume their routines in its own step, on the tick its scene is stepping.
    private protected WaitSource CreateWaitSource() => new(this, static component => ((Component)component).Entity?.SceneOrNull?.SteppingTick);

    /// <summary>
    /// Appends assets this component declares beyond those its class's code names. Collection can run before
    /// <see cref="OnStart"/>.
    /// </summary>
    /// <remarks>
    /// Before this hook runs, the collection holds every <c>CapsuleAssets</c> member the code of this class and of
    /// each base class reads, except a class marked <see cref="ManualPreloadsAttribute"/>. Declare here what that
    /// code cannot show, such as an asset chosen by data, from construction-time state. An override appends to
    /// <paramref name="assets"/> and changes nothing else.
    /// </remarks>
    protected internal virtual void CollectAssets(AssetCollection assets)
    {
    }

    // Which parts of its entity's transform this component supports. Position alone means the component
    // follows world position and answers in authored space. It rejects a scroll factor or offset and any turn or
    // scale up the ancestry. Scale means it can be resized and scrolled but not turned, and Full accepts
    // everything.
    // The entity throws on whichever comes second, the transform write or the attach.
    internal virtual TransformSupport Supports => TransformSupport.Full;

    // Registers whatever the component needs from its entity, such as an interest in its movement.
    internal virtual void OnAttachedTo(Entity entity)
    {
    }

    // Runs as the component leaves its entity, releasing what OnAttachedTo registered.
    internal virtual void OnDetachingFrom(Entity entity)
    {
    }

    // Runs whenever the entity's position is written, including a teleport.
    internal virtual void OnEntityMoved(bool teleport)
    {
    }

    // Whether the component's class overrides OnStep or OnLateStep, or it has engine work each step. An
    // entity whose components all return false skips its component walk, and leaves the step walks when
    // it does not step itself. A component whose answer changes while attached calls FollowSteps.
    internal virtual bool Steps => EngineSteps || _hooks != StepWalks.None;

    // The walks a component that steps takes: those of its hooks, and the step for engine work.
    private StepWalks Walks => !Steps ? StepWalks.None : _hooks | (EngineSteps ? StepWalks.Step : StepWalks.None);

    // Brings the entity's counts of stepping components in line with Walks. A change made inside another
    // change, such as a handler replaying a clip, is counted once.
    internal void FollowSteps()
    {
        StepWalks walks = Walks;
        if (Entity is { } entity && walks != _counted)
        {
            entity.CountSteppers(_counted, walks);
            _counted = walks;
        }
    }

    // Takes the component out of its entity's counts as it leaves.
    internal void LeaveStepCount()
    {
        if (_counted != StepWalks.None)
        {
            Entity!.CountSteppers(_counted, StepWalks.None);
            _counted = StepWalks.None;
        }
    }

    // Safe to call twice. An entity notifies its components when it joins a scene, and Entity.Add notifies
    // a component attached to an entity already in one. Without the flag, a component attached from inside
    // another's OnAddedToScene would be notified twice.
    internal void EnterScene()
    {
        if (InScene)
        {
            return;
        }

        InScene = true;
        OnAddedToScene();
    }

    // Safe to call twice, for the same reason EnterScene is.
    internal void RunStart()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        OnStart();
    }

    // Has OnStart run again as the component next starts, for an engine component whose start is per life.
    private protected void StartAgain() => _started = false;

    // A component that has not started does not step. A component attached to an entity that could not
    // start it, such as one queued to leave the scene, is skipped until a later add starts it.
    internal void RunStep(in StepContext context)
    {
        if (!_started)
        {
            return;
        }

        if (EngineSteps)
        {
            OnEngineStep(context);
        }

        OnStep(context);
    }

    // Runs before OnStep for engine work that a subclass overriding OnStep cannot drop.
    internal virtual void OnEngineStep(in StepContext context)
    {
    }

    // Same rule as RunStep: a component that has not started takes no late step.
    internal void RunLateStep(in StepContext context)
    {
        if (!_started)
        {
            return;
        }

        OnLateStep(context);
    }

    internal void RunDebugDraw()
    {
        if (_started)
        {
            OnDebugDraw();
        }
    }

    internal void RunDebugPanel(DebugPanel panel)
    {
        if (_started)
        {
            OnDebugPanel(panel);
        }
    }

    internal void LeaveScene()
    {
        if (!InScene)
        {
            return;
        }

        InScene = false;
        try
        {
            OnRemovedFromScene();
        }
        finally
        {
            if (!InScene)
            {
                Scenes.Entity.StopAll(_sequences);
            }
        }
    }
}

// The parts of an entity's transform a component can sit under. Every component follows Position.
// Resize accepts a scale up the ancestry and Scroll a scroll factor other than one or an offset other than zero.
[Flags]
internal enum TransformSupport
{
    Position = 0,
    Resize = 1,
    Rotation = 2,
    Scroll = 4,
    Scale = Resize | Scroll,
    Full = Scale | Rotation,
}
