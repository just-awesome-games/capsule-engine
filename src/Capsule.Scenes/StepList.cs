using System.Runtime.InteropServices;

namespace Capsule.Scenes;

// The entities of a scene that take one of its step walks, the step or the late step: those whose class
// overrides that walk's hook, and those holding a component that steps in it. A walk visits them in the
// order of their slots in the scene's list, which is tree order and stands still while the scene steps.
// An entity that does nothing costs a step nothing, and one with no late hook costs the late walk nothing.
internal sealed class StepList(Scene scene, bool late)
{
    // A fresh scene's room. A few joins in its first steps then grow nothing.
    private const int FirstRoom = 16;

    // Listed entities in slot order. An entry whose entity has since left the list is passed by, and the
    // next walk closes it.
    private EntityEntry[] _listed = new EntityEntry[FirstRoom];
    private int _count;
    private int _left;

    // Entities whose stepping changed since the list was last walked. The next walk lists each that
    // still steps. An entity marked queued holds one entry, here in its own scene's list.
    private readonly List<Entity> _queued = new(FirstRoom);

    // Entities that began stepping during a walk at a slot it has not reached, which it visits in order.
    private readonly List<Entity> _ahead = new(FirstRoom);

    // The listed entry a walk is visiting, or -1 between walks.
    private int _visiting = -1;

    // The slot of the entity a walk is visiting from _ahead, or -1 while it visits a listed one.
    private int _visitingAhead = -1;
    private int _nextAhead;

    // Each walk keeps its own marks on an entity.
    private readonly Entity.StepMarks _listedMark = late ? Entity.StepMarks.LateListed : Entity.StepMarks.Listed;
    private readonly Entity.StepMarks _queuedMark = late ? Entity.StepMarks.LateQueued : Entity.StepMarks.Queued;
    private readonly Entity.StepMarks _aheadMark = late ? Entity.StepMarks.LateAhead : Entity.StepMarks.Ahead;

    internal void Reserve(int entities)
    {
        if (_listed.Length < entities)
        {
            Array.Resize(ref _listed, entities);
        }

        _queued.EnsureCapacity(entities);
        _ahead.EnsureCapacity(entities);
    }

    // Whether the entity takes this list's walk.
    private bool Steps(Entity entity) => late ? entity.LateSteps : entity.Steps;

    // The entity's stepping, its place in tree order or its scene changed. A walk under way visits one
    // ahead of it that now steps. Every other change lands at the next walk.
    internal void Changed(Entity entity)
    {
        if (!Steps(entity) || !ReferenceEquals(entity.SceneOrNull, scene))
        {
            Unlist(entity);
            return;
        }

        if (entity.Marked(_listedMark))
        {
            return;
        }

        if (!entity.Marked(_queuedMark))
        {
            entity.Mark(_queuedMark, true);
            _queued.Add(entity);
        }

        if (_visiting >= 0 && entity.SceneSlot > Reached() && !entity.Marked(_aheadMark))
        {
            // Rare and few. A scan from the end keeps them in slot order.
            entity.Mark(_aheadMark, true);
            int at = _ahead.Count;
            while (at > _nextAhead && _ahead[at - 1].SceneSlot > entity.SceneSlot)
            {
                at--;
            }

            _ahead.Insert(at, entity);
        }
    }

    // A parent write moved the entity's slot. It leaves the list and is placed again by its new slot.
    internal void Moved(Entity entity)
    {
        if (entity.Marked(_listedMark))
        {
            Unlist(entity);
            Changed(entity);
        }
    }

    // The entity left the scene. Another scene it joins queues it afresh.
    internal void Left(Entity entity)
    {
        if (entity.Marked(_queuedMark))
        {
            // It joined since the last walk, which keeps it near the end.
            entity.Mark(_queuedMark, false);
            int index = _queued.Count - 1;
            while (!ReferenceEquals(_queued[index], entity))
            {
                index--;
            }

            _queued.RemoveAt(index);
        }

        Unlist(entity);
    }

    private void Unlist(Entity entity)
    {
        if (entity.Marked(_listedMark))
        {
            entity.Mark(_listedMark, false);
            _left++;
        }
    }

    // Lists what changed since the last walk, then runs each listed entity's hook in slot order. The
    // scene's list must be settled. No other scene lists an entity while this one walks, and an entity
    // marked listed during the walk is listed here.
    internal void Walk(in StepContext context)
    {
        if (_left > 0)
        {
            Close();
        }

        if (_queued.Count > 0)
        {
            Merge();
        }

        try
        {
            for (_visiting = 0; _visiting < _count; _visiting++)
            {
                Entity entity = _listed[_visiting].Entity;
                if (_nextAhead < _ahead.Count)
                {
                    VisitAhead(entity.SceneSlot, context);
                }

                if (entity.Marked(_listedMark))
                {
                    Run(entity, context);
                }
            }

            VisitAhead(int.MaxValue, context);
        }
        finally
        {
            End();
        }
    }

    internal void Clear()
    {
        // An entity that left for another scene holds its marks there.
        foreach (EntityEntry entry in _listed.AsSpan(0, _count))
        {
            if (ReferenceEquals(entry.Entity.SceneOrNull, scene))
            {
                entry.Entity.Mark(_listedMark, false);
            }
        }

        foreach (Entity entity in CollectionsMarshal.AsSpan(_queued))
        {
            entity.Mark(_queuedMark, false);
        }

        _listed.AsSpan(0, _count).Clear();
        _count = 0;
        _left = 0;
        _queued.Clear();
        End();
    }

    private void Run(Entity entity, in StepContext context)
    {
        if (late)
        {
            entity.RunLateStep(context);
        }
        else
        {
            entity.RunStep(context);
        }
    }

    // The slot of the entity the walk is visiting. One that starts stepping above it is visited in this walk.
    private int Reached() =>
        _visitingAhead >= 0 ? _visitingAhead
        : _visiting < _count ? _listed[_visiting].Entity.SceneSlot
        : int.MaxValue;

    // Visits each entity that started stepping ahead of the walk, below `slot`.
    private void VisitAhead(int slot, in StepContext context)
    {
        while (_nextAhead < _ahead.Count && _ahead[_nextAhead].SceneSlot < slot)
        {
            Entity ahead = _ahead[_nextAhead++];
            ahead.Mark(_aheadMark, false);
            if (!ahead.Marked(_listedMark) && Steps(ahead) && ReferenceEquals(ahead.SceneOrNull, scene))
            {
                _visitingAhead = ahead.SceneSlot;
                try
                {
                    Run(ahead, context);
                }
                finally
                {
                    _visitingAhead = -1;
                }
            }
        }
    }

    private void End()
    {
        for (int index = _nextAhead; index < _ahead.Count; index++)
        {
            _ahead[index].Mark(_aheadMark, false);
        }

        _ahead.Clear();
        _nextAhead = 0;
        _visiting = -1;
    }

    private static int FirstListedAbove(ReadOnlySpan<EntityEntry> listed, int slot)
    {
        int low = 0;
        int high = listed.Length;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (listed[middle].Entity.SceneSlot <= slot)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    // Closes the entries of the entities that left the list, keeping the rest in order. One that left and
    // joined another scene is listed there.
    private void Close()
    {
        int kept = 0;
        for (int index = 0; index < _count; index++)
        {
            if (_listed[index].Entity is var entity && entity.Marked(_listedMark) && ReferenceEquals(entity.SceneOrNull, scene))
            {
                _listed[kept++] = _listed[index];
            }
        }

        _listed.AsSpan(kept, _count - kept).Clear();
        _count = kept;
        _left = 0;
    }

    // Places each queued entity that still steps by its slot. The listed ones keep their order, and each
    // moves at most once, however many land below it.
    private void Merge()
    {
        Span<Entity> queued = CollectionsMarshal.AsSpan(_queued);
        int arrivals = 0;
        foreach (Entity entity in queued)
        {
            entity.Mark(_queuedMark, false);
            if (!entity.Marked(_listedMark) && Steps(entity))
            {
                entity.Mark(_listedMark, true);
                queued[arrivals++] = entity;
            }
        }

        // Entities join in tree order more often than not, and this sort is linear on such a run. A
        // sort given a comparer wraps it in a delegate on every call.
        Span<Entity> arrived = queued[..arrivals];
        for (int index = 1; index < arrived.Length; index++)
        {
            Entity arrival = arrived[index];
            int at = index;
            while (at > 0 && arrived[at - 1].SceneSlot > arrival.SceneSlot)
            {
                arrived[at] = arrived[at - 1];
                at--;
            }

            arrived[at] = arrival;
        }

        if (_listed.Length < _count + arrivals)
        {
            Array.Resize(ref _listed, Math.Max(_count + arrivals, _listed.Length * 2));
        }

        // From the last arrival down. The listed run above an arrival moves up by the arrivals still to
        // place, in one block.
        Span<EntityEntry> listed = _listed.AsSpan(0, _count + arrivals);
        int end = _count;
        for (int arrival = arrivals - 1; arrival >= 0; arrival--)
        {
            int at = FirstListedAbove(listed[..end], arrived[arrival].SceneSlot);
            listed[at..end].CopyTo(listed[(at + arrival + 1)..]);
            listed[at + arrival] = new EntityEntry(arrived[arrival]);
            end = at;
        }

        _count += arrivals;
        _queued.Clear();
    }
}

// The step walks an entity or a component takes.
[Flags]
internal enum StepWalks : byte
{
    None = 0,
    Step = 1,
    Late = 2,
}
