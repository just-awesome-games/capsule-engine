namespace Capsule.Animation;

// Resumes the sequences parked on its waits inside the step of the thing that owns it. It resumes only a sequence that
// stepped or parked on the same tick. One whose owner holds or skips it stays where it is. Both lists are sized as it's
// made. A pooled owner's first waits in play allocate nothing.
internal sealed class WaitSource(object owner, Func<object, long?> tick)
{
    // The routines one owner commonly holds parked at once.
    private const int Capacity = 4;

    private List<Sequence> _parked = new(Capacity);
    private List<Sequence> _waking = new(Capacity);

    // The scene tick stepping, or null outside a step.
    internal long? Tick => tick(owner);

    internal void Park(Sequence sequence)
    {
        if (!_parked.Contains(sequence))
        {
            _parked.Add(sequence);
        }
    }

    internal void Unpark(Sequence sequence) => _parked.Remove(sequence);

    // Every wait is checked before any routine runs. One routine replaying the clip cannot hide a finish from
    // another. A routine resumed here that parks here again waits for the next wake. One that throws leaves the rest
    // parked.
    internal void Wake()
    {
        if (_parked.Count == 0)
        {
            return;
        }

        (_parked, _waking) = (_waking, _parked);
        try
        {
            for (int index = 0; index < _waking.Count; index++)
            {
                _waking[index].CheckWake(this);
            }

            for (int index = 0; index < _waking.Count; index++)
            {
                _waking[index].Resume();
            }
        }
        finally
        {
            for (int index = 0; index < _waking.Count; index++)
            {
                if (_waking[index].IsParkedOn(this))
                {
                    Park(_waking[index]);
                }
            }

            _waking.Clear();
        }
    }
}
