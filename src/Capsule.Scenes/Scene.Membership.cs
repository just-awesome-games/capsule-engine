using System.Runtime.InteropServices;
using Capsule.Rendering;

namespace Capsule.Scenes;

public partial class Scene
{
    private readonly EntityTree _tree;

    // The deferred adds and removes, which each entity also marks with PendingScene and RemovalQueued.
    private readonly List<Entity> _pendingAdds = [];
    private readonly List<Entity> _pendingRemoves = [];

    // Attached but not started. Entities start as a batch, and each can search the scene as it starts.
    private readonly List<Entity> _pendingStarts = [];

    // The roots of the detaches landing now, nested when a removal hook starts another.
    private readonly List<Entity> _detachingRoots = [];

    // How many entities have joined under each name, which is the number the next one takes. Scene and Camera
    // name the scene's own panel and its camera's, and an entity asking for either starts at (1).
    private readonly Dictionary<string, int> _nameNumbers = new(StringComparer.Ordinal) { ["Scene"] = 1, ["Camera"] = 1 };

    // How many entities left while they waited to start, their entries still in the wait. One of them
    // that joins again takes a new place in the tree, which its old entry does not follow.
    private int _leftWaiting;

    // An entity joined after one left the wait, and the wait may no longer stand in tree order.
    private bool _waitUnsorted;

    private int _attaching;
    private bool _starting;

    // Whether a step is running, from BeginStep until EndStep finishes. A structural change waits for the drain.
    internal bool Stepping => _stepping;

    // How many slots the tree holds, vacated ones included.
    internal int SlotCount => _tree.Slots.Count;

    /// <summary>
    /// Adds a root entity and its subtree. During a step the add is deferred to the end of the
    /// step.
    /// </summary>
    /// <remarks>
    /// An entity with a parent joins through that parent and is refused here. Before the scene starts the
    /// add only composes: the subtree is in <see cref="Entities"/> and the searches, runs no hook, and
    /// joins as the scene starts. A component that refuses the scene from its entry hook leaves the entity
    /// in the scene with only the components before it registered. A deferred add raises that refusal at
    /// the drain.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The scene has stopped, the entity is already in a scene or queued, the entity has a parent,
    /// a component refused the scene, or it is called inside a <see cref="Renderer.Draw"/>. A plain root holding a
    /// <see cref="UI.ClipRect"/> or a <see cref="UI.ScrollContainer"/> below it is refused, because it draws in the world.
    /// </exception>
    /// <typeparam name="T">The entity's type, which the call site keeps.</typeparam>
    /// <returns>The entity, which a deferred add has not yet placed in the scene.</returns>
    public T Add<T>(T entity)
        where T : Entity
    {
        ArgumentNullException.ThrowIfNull(entity);

        if (entity.Parent is { } parent)
        {
            throw new InvalidOperationException(
                $"A {entity.GetType().Name} is parented under a {parent.GetType().Name}. Add the root of the tree instead.");
        }

        entity.RequireRootable();
        Enqueue(entity);

        return entity;
    }

    /// <summary>
    /// Removes an entity and its subtree. During a step the remove is deferred and idempotent.
    /// </summary>
    /// <remarks>
    /// An entity still queued for addition attaches and detaches in the same drain, and one composed
    /// before the scene started leaves with no hook. Children detach first, deepest and last-parented
    /// first. A child removed by itself becomes a root. Every removal hook runs, and failures propagate
    /// once detachment finishes.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The scene has stopped, the entity is not in it, or it is called inside a <see cref="Renderer.Draw"/>.
    /// </exception>
    public void Remove(Entity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ThrowIfStopped();
        Drawing.ThrowIfDrawing("removed an entity");

        if (!ReferenceEquals(entity.SceneOrNull, this) && !ReferenceEquals(entity.PendingScene, this))
        {
            throw new InvalidOperationException($"This scene does not hold the {entity.GetType().Name} being removed.");
        }

        if (_stepping)
        {
            if (!entity.RemovalQueued)
            {
                entity.RemovalQueued = true;
                _pendingRemoves.Add(entity);
            }

            return;
        }

        Detach(entity);
    }

    // Held and not queued for removal, by itself or with an ancestor.
    internal bool Contains(Entity entity) => ReferenceEquals(entity.SceneOrNull, this) && !IsRemovalPending(entity);

    // Whether Remove was called on the entity itself this step.
    internal bool IsRemovalRequested(Entity entity) => entity.RemovalQueued;

    internal bool IsDetaching(Entity entity)
    {
        if (_detachingRoots.Count == 0)
        {
            return false;
        }

        for (Entity? above = entity; above is not null; above = above.Parent)
        {
            foreach (Entity root in _detachingRoots)
            {
                if (ReferenceEquals(above, root))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Whether a removal queued this step takes the entity, directly or through an ancestor.
    internal bool IsRemovalPending(Entity entity)
    {
        if (_pendingRemoves.Count == 0)
        {
            return false;
        }

        for (Entity? above = entity; above is not null; above = above.Parent)
        {
            if (above.RemovalQueued)
            {
                return true;
            }
        }

        return false;
    }

    internal void ReserveMembers(int entities)
    {
        _tree.Reserve(entities);
        _detachingRoots.EnsureCapacity(entities);
        _pendingAdds.EnsureCapacity(entities);
        _pendingStarts.EnsureCapacity(entities);
        _pendingRemoves.EnsureCapacity(entities);
        if (_written.Length < entities)
        {
            Array.Resize(ref _written, entities);
        }

        StepList.Reserve(entities);
        LateStepList.Reserve(entities);
    }

    // Drain queues while lifecycle hooks grow them. Dropped entities are not retried next step.
    private void DrainPending()
    {
        // The step's walks are over. The list takes the places parent writes moved entities to.
        _tree.Follow();

        while (_pendingAdds.Count > 0 || _pendingRemoves.Count > 0 || _pendingStarts.Count > 0)
        {
            int processed = 0;
            try
            {
                while (processed < _pendingAdds.Count)
                {
                    Entity pending = _pendingAdds[processed];

                    // Counted before the attach. A failed attach is then not retried.
                    processed++;
                    pending.PendingScene = null;
                    Attach(pending);
                }
            }
            finally
            {
                _pendingAdds.RemoveRange(0, processed);
            }

            processed = 0;
            try
            {
                while (processed < _pendingRemoves.Count)
                {
                    Entity pending = _pendingRemoves[processed];
                    processed++;
                    Detach(pending);
                }
            }
            finally
            {
                for (int index = 0; index < processed; index++)
                {
                    _pendingRemoves[index].RemovalQueued = false;
                }

                _pendingRemoves.RemoveRange(0, processed);
            }

            // Start pending after draining both queues so the batch starts together.
            StartPending();
        }
    }

    // Enqueue for addition. A child parented under a held entity joins directly.
    internal void Enqueue(Entity entity)
    {
        RequireEnqueueable(entity);

        if (_stepping)
        {
            _pendingAdds.Add(entity);
            entity.PendingScene = this;
            return;
        }

        Attach(entity);
    }

    // Every refusal Enqueue makes, for a caller that must refuse before it changes anything.
    internal void RequireEnqueueable(Entity entity)
    {
        ThrowIfStopped();
        Drawing.ThrowIfDrawing("added an entity");

        if (entity.IdleInPool)
        {
            throw new InvalidOperationException(
                $"This {entity.GetType().Name} is idle in its pool. Take it from the pool instead of adding it.");
        }

        if (entity.SceneOrNull is not null)
        {
            throw new InvalidOperationException(
                $"A {entity.GetType().Name} is already in a scene. Remove it before adding it elsewhere.");
        }

        if (entity.PendingScene is { } pending)
        {
            throw new InvalidOperationException(
                $"A {entity.GetType().Name} is queued to join the {pending.GetType().Name}, and the {GetType().Name} cannot add it. Remove it from the {pending.GetType().Name}, and add it here once it has left.");
        }
    }

    private void Attach(Entity entity)
    {
        // Idempotent: the drain may hand over an entity that already attached.
        if (entity.SceneOrNull is not null)
        {
            return;
        }

        // A scene that has not started composes. It joins what it holds as it starts.
        if (!_started)
        {
            Compose(entity);
            return;
        }

        _attaching++;
        try
        {
            AttachTree(entity);
        }
        finally
        {
            _attaching--;
        }

        // Start immediately if attached outside a step. During a step, EndStep starts all together.
        // A join hook that adds more waits for the outermost attach, which keeps the starts parent-first.
        if (!_stepping && _attaching == 0)
        {
            StartPending();
        }
    }

    // Puts the entity and its subtree in the tree and the scene's reach, and runs no hook.
    private void Compose(Entity entity)
    {
        Place(entity);
        foreach (Entity child in entity.Children)
        {
            if (child.SceneOrNull is null)
            {
                Compose(child);
            }
        }
    }

    private void Place(Entity entity)
    {
        _tree.Insert(entity);
        entity.SceneOrNull = this;
        entity.PendingScene = null;
        Drawing.Arrived(entity);
    }

    // Joins every entity composed before the scene started, in tree order. A hook that adds attaches
    // that entity at once, and one that removes a composed entity before its turn leaves it unjoined.
    private void JoinComposed()
    {
        _tree.Settle();
        _attaching++;
        try
        {
            List<Entity> slots = _tree.Slots;
            int index = 0;
            while (index < slots.Count)
            {
                if (slots[index] is not { Joined: false } composed)
                {
                    index++;
                    continue;
                }

                int moves = _tree.Moves;
                JoinTree(composed);

                // An entity a hook adds joins past the last slot, and one it removes leaves a hole. Only a
                // read of the order or a parent write moves the ones still waiting, perhaps to an earlier slot.
                index = moves == _tree.Moves ? index + 1 : 0;
            }
        }
        finally
        {
            _attaching--;
        }
    }

    // The number the next entity joining under name takes, 0 for the first, whose name stays bare.
    internal int NextNameNumber(string name)
    {
        ref int next = ref CollectionsMarshal.GetValueRefOrAddDefault(_nameNumbers, name, out _);

        return next++;
    }

    // Holds a place for name at preload, where the scene may allocate. Its first join then allocates
    // nothing.
    internal void ReserveName(string name) => _nameNumbers.TryAdd(name, 0);

    private void AttachTree(Entity entity)
    {
        Place(entity);
        JoinTree(entity);
    }

    // Joins an entity the scene already holds, then its children. A child is placed first if the scene
    // does not hold it yet.
    private void JoinTree(Entity entity)
    {
        entity.Joined = true;
        entity.NameNumber = NextNameNumber(entity.RequestedName);

        // Resolved against this step's state. A join during the step then settles its screen notifiers
        // as the rest of the tree does.
        entity.ResolveHold(_pausedThisStep, _frozenThisStep);

        // A join never interpolates. The parent saves first, and a child's World composes against a
        // parent already collapsed onto its current transform.
        entity.SavePrevious();

        StepList.Changed(entity);
        LateStepList.Changed(entity);

        // Enter components before the entity hook. Components attached from OnAddedToScene notify separately.
        entity.EnterScene();
        entity.OnAddedToScene();

        _pendingStarts.Add(entity);
        entity.WaitsToStart = true;
        _waitUnsorted |= _leftWaiting > 0;

        // A hook may add or remove a child. The index advances only while its slot still holds the one just visited.
        // A hook that removed this entity, or an ancestor, ends the walk. The children left with it.
        int child = 0;
        while (ReferenceEquals(entity.SceneOrNull, this) && child < entity.Children.Length)
        {
            Entity next = entity.Children[child];
            if (!next.Joined)
            {
                if (next.SceneOrNull is null)
                {
                    Place(next);
                }

                JoinTree(next);
            }

            if (child < entity.Children.Length && ReferenceEquals(entity.Children[child], next))
            {
                child++;
            }
        }
    }

    // A parent write moves the entity's subtree as one run of the tree order, and its draw keys are worked
    // out again for that run alone. A write that changed the mode the entity resolves to, which its subtree
    // follows, makes the next step resolve every hold. The step walk reads the list, which follows at the drain.
    internal void Reparented(Entity entity)
    {
        Entity last = _tree.LastHeldUnder(entity);
        Drawing.Moving(entity, last);
        if (entity.HoldMoved)
        {
            InvalidateHolds();
        }

        _tree.Reparented(entity, last);

        if (!_stepping || _drained)
        {
            _tree.Follow();
        }
    }

    // OnStart may attach more, and this loop drains those too.
    private void StartPending()
    {
        if (_starting)
        {
            return;
        }

        _starting = true;

        try
        {
            // Starts run in tree order, lowest label first, and a start may add entities that belong
            // before ones still waiting. The wait is two runs in label order: the batch as it stood, from
            // `first` up to `batch`, and the entities that joined since, from `second` up to `placed`.
            // The next start is the lower head, and what lies before each head has started.
            int first = 0;
            int batch = 0;
            int second = 0;
            int placed = 0;
            int reorders = _tree.Reorders - 1;
            try
            {
                while (true)
                {
                    Span<Entity> waiting = CollectionsMarshal.AsSpan(_pendingStarts);
                    if (reorders != _tree.Reorders || _waitUnsorted)
                    {
                        // A parent write relabels the subtree it moves, and one that left the wait and
                        // joined again took a new label. The starts of the second run change places with the
                        // batch still waiting, and whatever waits and is still held sorts as one batch again.
                        reorders = _tree.Reorders;
                        waiting[first..batch].Reverse();
                        waiting[batch..second].Reverse();
                        waiting[first..second].Reverse();
                        first += second - batch;

                        int kept = first;
                        for (int index = first; index < waiting.Length; index++)
                        {
                            if (ReferenceEquals(waiting[index].SceneOrNull, this))
                            {
                                waiting[kept++] = waiting[index];
                            }
                        }

                        _pendingStarts.RemoveRange(kept, waiting.Length - kept);
                        _leftWaiting = 0;
                        _waitUnsorted = false;
                        waiting = CollectionsMarshal.AsSpan(_pendingStarts);
                        waiting[first..].Sort(static (left, right) => left.Order.CompareTo(right.Order));
                        batch = second = placed = waiting.Length;
                    }

                    // Arrivals usually append in order. Bound a reversed burst to one run's worth
                    // of shifts before sorting the unstarted arrivals by their unique tree labels.
                    int shiftsLeft = waiting.Length - second;
                    for (; placed < waiting.Length; placed++)
                    {
                        Entity arrival = waiting[placed];
                        int slot = placed;
                        while (slot > second && waiting[slot - 1].Order > arrival.Order)
                        {
                            slot--;
                        }

                        shiftsLeft -= placed - slot;
                        if (shiftsLeft < 0)
                        {
                            waiting[second..].Sort(static (left, right) => left.Order.CompareTo(right.Order));
                            placed = waiting.Length;
                            break;
                        }

                        waiting[slot..placed].CopyTo(waiting[(slot + 1)..]);
                        waiting[slot] = arrival;
                    }

                    Entity pending;
                    if (first < batch && (second == waiting.Length || waiting[first].Order < waiting[second].Order))
                    {
                        pending = waiting[first++];
                    }
                    else if (second < waiting.Length)
                    {
                        pending = waiting[second++];
                    }
                    else
                    {
                        break;
                    }

                    // Skip entities that attached and detached or were removed before their turn.
                    pending.WaitsToStart = false;
                    if (Contains(pending))
                    {
                        pending.RunStart();
                    }
                }

                // A join never interpolates, wherever the batch's start hooks left each entity. The
                // whole batch has started first, which covers a start that moved a peer.
                for (int index = 0; index < _pendingStarts.Count; index++)
                {
                    if (Contains(_pendingStarts[index]))
                    {
                        _pendingStarts[index].SavePrevious();
                    }
                }
            }
            finally
            {
                // What a failed start left waiting stays for the next batch.
                _pendingStarts.RemoveRange(batch, second - batch);
                _pendingStarts.RemoveRange(0, first);
            }
        }
        finally
        {
            _starting = false;
        }
    }

    // Detach the entity and release its parent so it can be reparented or added as a root.
    private void Detach(Entity entity)
    {
        _detachingRoots.Add(entity);
        try
        {
            DetachTree(entity);
            entity.Unparent();
        }
        finally
        {
            _detachingRoots.RemoveAt(_detachingRoots.Count - 1);
        }
    }

    // Detach children before the entity, deepest and last-parented first. A hook may reparent, and
    // the list is re-read on every pass.
    private void DetachTree(Entity entity)
    {
        for (int child = entity.Children.Length - 1; child >= 0; child--)
        {
            if (child < entity.Children.Length)
            {
                DetachTree(entity.Children[child]);
            }
        }

        if (ReferenceEquals(entity.SceneOrNull, this))
        {
            DetachAt(entity.SceneSlot);
        }
    }

    private void DetachAt(int index)
    {
        Entity entity = _tree.Vacate(index);

        Drawing.Left(entity);
        entity.AwaitsSave = false;
        StepList.Left(entity);
        LateStepList.Left(entity);
        if (entity.WaitsToStart)
        {
            entity.WaitsToStart = false;
            _leftWaiting++;
        }

        bool joined = entity.Joined;
        // A hook that adds the entity back and removes it again nests a detach, and the outer hook keeps its scene.
        Scene? outerLeaving = entity.LeavingScene;
        entity.LeavingScene = this;
        entity.SceneOrNull = null;
        entity.Joined = false;

        try
        {
            // An entity composed before the scene started and never joined has no hook to run.
            if (joined)
            {
                entity.LeaveScene();
            }
        }
        finally
        {
            entity.LeavingScene = outerLeaving;

            // Returns even when a removal hook throws. A hook that re-added the entity leaves it
            // taken, and it returns on its next detach.
            if (entity.Pool is { } pool && entity.SceneOrNull is null && entity.PendingScene is null)
            {
                pool.Return(entity);
            }
        }
    }

    private void ReleaseEntities(ref List<Exception>? failures)
    {
        // A removal hook may read the scene and compact it. Each pass re-checks the slot.
        _tree.Settle();
        List<Entity> slots = _tree.Slots;
        for (int index = slots.Count - 1; index >= 0; index--)
        {
            if (index >= slots.Count || slots[index] is null)
            {
                continue;
            }

            try
            {
                DetachAt(index);
            }
            catch (Exception exception)
            {
                (failures ??= []).Add(exception);
            }
        }

        _tree.Settle();
    }

    private void Release(List<Exception>? failures)
    {
        ReleaseEntities(ref failures);
        ClearPendingState();
        ThrowCleanupFailures(failures);
    }

    private void ClearPendingState()
    {
        // Adds a failed step left queued never join. Each is free to join elsewhere, and a pooled one is idle again.
        foreach (Entity entity in _pendingAdds)
        {
            entity.PendingScene = null;
            if (entity.Pool is { } pool && entity.SceneOrNull is null)
            {
                pool.Return(entity);
            }
        }

        foreach (Entity waiting in _pendingStarts)
        {
            waiting.WaitsToStart = false;
        }

        foreach (Entity removing in _pendingRemoves)
        {
            removing.RemovalQueued = false;
        }

        _leftWaiting = 0;
        _waitUnsorted = false;
        _pendingStarts.Clear();
        _pendingAdds.Clear();
        _pendingRemoves.Clear();
        ForgetWritten();
        _tree.Reset();
        StepList.Clear();
        LateStepList.Clear();
        Drawing.Clear();
        Physics.ClearContactReporters();
        Visibility.Clear();
    }

    private void ThrowIfStopped()
    {
        if (_stopped)
        {
            throw new InvalidOperationException($"A stopped {GetType().Name} cannot be changed or request another transition.");
        }
    }
}
