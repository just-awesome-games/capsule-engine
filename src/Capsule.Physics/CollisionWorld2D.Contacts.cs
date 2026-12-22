using System.Numerics;
using Capsule.Physics.Internal;

namespace Capsule.Physics;

// Contact pairing. Each collider that reports contacts keeps a sorted list of the colliders near it, and a
// settle pairs only those that moved or changed since the last.
public sealed partial class CollisionWorld2D
{
    // How many candidates a collider's list holds once it reports contacts. A larger crowd doubles it.
    private const int StartingCandidates = 8;

    // The longest appended run a merge copies onto the stack, 3 KB of handles. Only a crowd arriving at
    // one collider in one pass runs longer.
    private const int MergeOnStack = 256;

    private static readonly Comparison<ColliderHandle> BySlot = static (left, right) => left.Index.CompareTo(right.Index);

    // The slots whose proxy was inserted or reinserted since contacts last settled, each listed once.
    private readonly List<int> _moved = [];

    // The slots the running FindNewPairs has appended unsorted candidates to, each listed once, and
    // the scratch that merges a run longer than MergeOnStack into its list's sorted head, sized for the
    // longest such run. A world whose runs all fit on the stack never allocates it.
    private readonly List<int> _appended = [];
    private ColliderHandle[] _mergeScratch = [];

    // Candidate lists no reporter holds. A collider takes one as its contact filter turns non-empty and
    // returns it as the filter empties or the collider leaves. _lentLists counts those taken.
    private readonly Stack<ColliderHandle[]> _spareLists = new();
    private int _lentLists;

    // Indexed by layer: every layer that holds a collider whose contact filter names that layer, which
    // the pair query adds to its mask. A bit is set exactly while its count below is above zero.
    private readonly ulong[] _detectorsOf = new ulong[MaxLayers];

    // Indexed by detected layer times MaxLayers plus detector layer: how many colliders on the detector
    // layer have a contact filter naming the detected layer.
    private readonly int[] _detectorCounts = new int[MaxLayers * MaxLayers];

    // How many proxies the pair query has visited since the last ResetDiagnostics, whether or not
    // either side's filter admitted the pair. No query result depends on it.
    internal long PairProxiesVisited { get; private set; }

    // Sets the filter a collider's settled contacts detect, which is empty for one that reports none.
    // Its candidates are gathered afresh at the next settle.
    internal void SetContactFilter(ColliderHandle handle, CollisionFilter filter)
    {
        int index = RequireShapeSlot(handle);
        ref ColliderSlot slot = ref _slots[index];
        CountDetector(slot.ContactFilter, slot.Layer, -1);
        slot.ContactFilter = filter;
        slot.CandidateCount = 0;
        CountDetector(filter, slot.Layer, 1);

        if (filter.IsEmpty && slot.Candidates is { } list)
        {
            _spareLists.Push(list);
            _lentLists--;
            slot.Candidates = null;
        }
        else if (!filter.IsEmpty && slot.Candidates is null)
        {
            slot.Candidates = _spareLists.TryPop(out ColliderHandle[]? spare) ? spare : new ColliderHandle[StartingCandidates];
            _lentLists++;
        }

        NoteMoved(index);
    }

    // What OverlapColliderAll finds under the collider's contact filter, in the same order. The
    // narrowphase runs over the grids and the collider's candidates only. A candidate that is stale,
    // filtered out, or whose fat box has left reach drops out of the list.
    internal int ContactsOf(ColliderHandle handle, Span<Contact2D> contacts)
    {
        if (_moved.Count > 0)
        {
            FindNewPairs();
        }

        int index = RequireShapeSlot(handle);
        ref ColliderSlot slot = ref _slots[index];
        CollisionFilter filter = slot.ContactFilter;
        int written = FindGridContacts(slot.World, filter, CollisionTolerance.ContactSkin, handle, contacts, out int found);
        if (slot.CandidateCount == 0)
        {
            return found;
        }

        Aabb2D reach = _tree.FatBoxOf(slot.ProxyId).Expanded(CollisionTolerance.ContactSkin);
        Aabb2D near = slot.World.Bounds.Expanded(BoundsSlack);
        int kept = 0;
        for (int candidate = 0; candidate < slot.CandidateCount; candidate++)
        {
            ColliderHandle other = slot.Candidates![candidate];
            if (!TryIndexOf(other, out int otherIndex))
            {
                continue;
            }

            ref ColliderSlot target = ref _slots[otherIndex];
            bool close = near.Overlaps(target.World.Bounds);
            if (!filter.Admits(target.Layer) || (!close && !reach.Overlaps(_tree.FatBoxOf(target.ProxyId))))
            {
                continue;
            }

            slot.Candidates[kept++] = other;
            if (!close)
            {
                continue;
            }

            float separation = Narrowphase2D.Separation(slot.World, target.World, out Vector2 normal, out Vector2 point);
            if (separation > CollisionTolerance.ContactSkin)
            {
                continue;
            }

            found++;
            if (written < contacts.Length)
            {
                contacts[written++] = new Contact2D(CollisionTarget.ForCollider(other, target.Layer), point, normal, Narrowphase2D.DepthOf(separation));
            }
        }

        slot.CandidateCount = kept;

        return found;
    }

    private void NoteMoved(int index)
    {
        ref ColliderSlot slot = ref _slots[index];
        if (!slot.Moved)
        {
            slot.Moved = true;
            _moved.Add(index);
        }
    }

    // Pairs each moved proxy with every collider near it, making each side a candidate of the other
    // where the other's contact filter admits it. Tight bounds stay inside fat ones, and two shapes
    // within the skin have fat boxes within the skin too. The query reaches twice that and finds a
    // pair ContactsOf keeps whichever side moved, rounding included. It visits only the layers the
    // moved collider detects, and the layers of colliders that detect its layer now. A crowd on one
    // layer passes over itself unless that layer detects itself. The walk is the same from either side.
    // Where both moved, the later of the two finds the pair.
    private void FindNewPairs()
    {
        foreach (int index in _moved)
        {
            ref ColliderSlot slot = ref _slots[index];
            slot.Moved = false;

            // A removed collider stays listed, and a grid added since may have taken its slot.
            if (!slot.InUse || slot.Grid is not null)
            {
                continue;
            }

            ulong mask = slot.ContactFilter.Bits | _detectorsOf[slot.Layer.Index];
            PairVisitor visitor = new(this, index);
            _tree.Query(_tree.FatBoxOf(slot.ProxyId).Expanded(2f * CollisionTolerance.ContactSkin), mask, ref visitor);
        }

        _moved.Clear();

        foreach (int index in _appended)
        {
            MergeAppended(ref _slots[index]);
        }

        _appended.Clear();
    }

    // Adds delta colliders on layer to the detectors of every layer filter admits. Every write of a
    // shape slot's ContactFilter or Layer passes through here, removal included. Each count then
    // matches the live slots, and a freed slot leaves nothing counted.
    private void CountDetector(CollisionFilter filter, CollisionLayer layer, int delta) =>
        CountLayers(_detectorCounts, _detectorsOf, filter.Bits, layer.Index, delta);

    // Adds delta to the count of `layer` under each layer in bits, and keeps `layer`'s bit in that layer's
    // mask exactly while the count is above zero. counts is indexed by the layer in bits times MaxLayers
    // plus `layer`.
    internal static void CountLayers(int[] counts, ulong[] masks, ulong bits, int layer, int delta)
    {
        ulong bit = 1UL << layer;
        for (; bits != 0; bits &= bits - 1)
        {
            int index = BitOperations.TrailingZeroCount(bits);
            int count = counts[(index * MaxLayers) + layer] += delta;
            masks[index] = count > 0 ? masks[index] | bit : masks[index] & ~bit;
        }
    }

    private void Pair(int first, int second)
    {
        if (_slots[first].ContactFilter.Admits(_slots[second].Layer))
        {
            AddCandidate(first, HandleAt(second));
        }

        if (_slots[second].ContactFilter.Admits(_slots[first].Layer))
        {
            AddCandidate(second, HandleAt(first));
        }
    }

    // A handle to a slot the sorted list holds replaces that entry, which may be a reused slot's stale
    // handle. Any other is appended after the sorted entries, and MergeAppended sorts it in once the
    // pass ends. A crowd arriving in one step then costs one sort, not an insertion each.
    private void AddCandidate(int index, ColliderHandle handle)
    {
        ref ColliderSlot slot = ref _slots[index];

        // A collider whose filter admits a candidate reports contacts, and holds a list.
        ColliderHandle[] candidates = slot.Candidates!;
        int count = slot.CandidateCount;

        // The first sorted entry past the handle's slot.
        int position = 0;
        int end = count;
        while (position < end)
        {
            int middle = (position + end) >>> 1;
            if (candidates[middle].Index > handle.Index)
            {
                end = middle;
            }
            else
            {
                position = middle + 1;
            }
        }

        if (position > 0 && candidates[position - 1].Index == handle.Index)
        {
            candidates[position - 1] = handle;
            return;
        }

        int appended = count + slot.AppendedCount;
        if (appended == candidates.Length)
        {
            Array.Resize(ref candidates, appended * 2);
            slot.Candidates = candidates;
        }

        if (slot.AppendedCount == 0)
        {
            _appended.Add(index);
        }

        candidates[appended] = handle;
        slot.AppendedCount++;
    }

    // Sorts the appended run and merges it into the sorted entries, in slot order. The run names no slot
    // twice, and none the sorted entries hold.
    private void MergeAppended(ref ColliderSlot slot)
    {
        ColliderHandle[] list = slot.Candidates!;
        int sorted = slot.CandidateCount;
        Span<ColliderHandle> run = list.AsSpan(sorted, slot.AppendedCount);
        slot.AppendedCount = 0;

        run.Sort(BySlot);
        slot.CandidateCount = sorted + run.Length;
        if (sorted == 0 || list[sorted - 1].Index < run[0].Index)
        {
            return;
        }

        // Merge from the back, where the run's copy frees the room the sorted entries move into. A run
        // up to MergeOnStack long is copied to the stack, and only a longer one needs the world's scratch.
        Span<ColliderHandle> scratch = run.Length <= MergeOnStack ? stackalloc ColliderHandle[run.Length] : LongRunScratch(run.Length);
        run.CopyTo(scratch);
        int left = sorted - 1;
        int right = run.Length - 1;
        for (int write = slot.CandidateCount - 1; right >= 0; write--)
        {
            list[write] = left >= 0 && list[left].Index > scratch[right].Index ? list[left--] : scratch[right--];
        }
    }

    private Span<ColliderHandle> LongRunScratch(int length)
    {
        if (_mergeScratch.Length < length)
        {
            _mergeScratch = new ColliderHandle[BitOperations.RoundUpToPowerOf2((uint)length)];
        }

        return _mergeScratch;
    }

    private readonly struct PairVisitor(CollisionWorld2D world, int index) : ITreeVisitor2D
    {
        public bool Visit(int proxyId)
        {
            int other = world._tree.UserDataOf(proxyId);
            if (other == index)
            {
                return true;
            }

            world.PairProxiesVisited++;
            if (!world._slots[other].Moved)
            {
                world.Pair(index, other);
            }

            return true;
        }
    }
}
