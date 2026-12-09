using Capsule.Scenes;

namespace Capsule.Physics;

/// <summary>Reports each body that starts or stops riding a collider, as a platform learning it is stood on needs.</summary>
/// <remarks>
/// A body rides the floor its last move stopped on, when that floor's <see cref="Collider2D.Layer"/> is in the
/// body's <see cref="KinematicBody2D.MovedBy"/>. The watch compares the collider's riders once a step, in its own
/// step, and what that raises never runs inside a body's move. A body that boards and leaves between two of those
/// steps goes unreported.
/// </remarks>
/// <example>
/// <code>
/// BoxCollider2D deck = new(new Vector2(32f, 6f)) { Layer = "platform" };
/// RiderWatch riders = new(deck);
/// riders.Entered += body =&gt; _boarded = true;
/// Add(deck);
/// Add(riders);
/// </code>
/// </example>
public sealed class RiderWatch : Component
{
    private readonly Collider2D _floor;

    // The riders announced and not yet let go, in the order they boarded, then the ones a step found and has
    // yet to announce.
    private KinematicBody2D?[] _riders = new KinematicBody2D?[4];
    private int _found;

    /// <summary>Raised for each body that began riding the collider since the watch's previous step.</summary>
    public event Action<KinematicBody2D>? Entered;

    /// <summary>
    /// Raised for each body that stopped riding the collider since the watch's previous step, and for every
    /// body it holds as the watch leaves its scene, from the call that removes it.
    /// </summary>
    /// <remarks>
    /// Exits come in boarding order, and a step's exits come before its enters. The body's entity may have left
    /// the scene already.
    /// </remarks>
    public event Action<KinematicBody2D>? Exited;

    /// <summary>
    /// How many bodies the watch has announced entering and not yet exiting. An <see cref="Entered"/> handler
    /// reads its body counted, and an <see cref="Exited"/> handler reads its body gone.
    /// </summary>
    public int Count { get; private set; }

    /// <summary>Creates a watch over the bodies riding <paramref name="floor"/>, which any entity may hold.</summary>
    public RiderWatch(Collider2D floor)
    {
        ArgumentNullException.ThrowIfNull(floor);
        _floor = floor;
    }

    /// <inheritdoc/>
    protected internal override void OnStep(in StepContext context)
    {
        Release(all: false);

        // An exit's handler may have taken the watch out of its scene.
        if (!InScene)
        {
            return;
        }

        // Every new rider is found before the first is announced, because a handler may change who rides.
        _found = Count;
        for (int slot = 0; slot < _floor.RiderSlots; slot++)
        {
            if (_floor.RiderAt(slot) is not { } body || Array.IndexOf(_riders, body, 0, _found) >= 0)
            {
                continue;
            }

            if (_found == _riders.Length)
            {
                Array.Resize(ref _riders, _found * 2);
            }

            _riders[_found++] = body;
        }

        // A handler that takes the watch out of its scene drops the riders not yet announced.
        while (Count < _found)
        {
            KinematicBody2D body = _riders[Count++]!;
            Entered?.Invoke(body);
        }
    }

    /// <inheritdoc/>
    protected internal override void OnRemovedFromScene()
    {
        Array.Clear(_riders, Count, _found - Count);
        _found = Count;
        Release(all: true);
    }

    // Lets go of every announced rider, or of each that no longer rides the collider, in boarding order, and
    // raises its exit.
    private void Release(bool all)
    {
        int index = 0;
        while (index < Count)
        {
            KinematicBody2D body = _riders[index]!;
            if (!all && body.IsRiding(_floor))
            {
                index++;
                continue;
            }

            Count--;
            _found--;
            Array.Copy(_riders, index + 1, _riders, index, _found - index);
            _riders[_found] = null;
            Exited?.Invoke(body);
        }
    }
}
