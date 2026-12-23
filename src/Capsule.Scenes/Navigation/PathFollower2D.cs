using System.Numerics;
using Capsule.Animation;
using Capsule.Diagnostics;
using Capsule.Scenes;

namespace Capsule.Navigation;

/// <summary>Moves its entity along a <see cref="Path2D"/> at <see cref="Speed"/> by writing the entity's position each fixed step.</summary>
/// <remarks>
/// The path and <see cref="Speed"/> are in the space of the entity's <see cref="Entity.Position"/>, its parent's,
/// and the points are relative to that position as the follower starts. Starting places the entity at
/// <see cref="Offset"/> with no motion drawn between. A follower whose entity leaves its scene goes back to the
/// <see cref="Offset"/> it started at, and starts again from where the entity stands once it returns. Code writing the
/// entity's position elsewhere is overwritten on the follower's next move. A finished follower, or one at zero speed,
/// makes none.
/// <para>
/// <see cref="LoopMode.Repeat"/> on a path that is not <see cref="Path2D.Closed"/> jumps from the last point to
/// the first. The jump is an <see cref="Entity.Teleport"/>, drawn with no motion between.
/// </para>
/// </remarks>
/// <example>
/// A block running out and back along a straight path:
/// <code>
/// Add(new PathFollower2D(new Path2D(Vector2.Zero, new Vector2(48f, 0f))) { Speed = 30f, Loop = LoopMode.PingPong });
/// </code>
/// An eased leg from one point to the next is a <see cref="Tween"/> writing the distance, with no speed:
/// <code>
/// _leg.Step();
/// _follower.Offset = DeterministicMath.Lerp(_follower.Path.Distances[_from], _follower.Path.Distances[_from + 1], _leg.Value);
/// </code>
/// </example>
public sealed class PathFollower2D : Component
{
    private float _offset;

    // The offset the follower started at, which it goes back to as its entity leaves.
    private float _startOffset;

    // Whether a PingPong is on its way back toward the first point.
    private bool _returning;

    // The entity's position the path is relative to, taken as the follower starts.
    private Vector2? _origin;

    /// <summary>The path the entity follows.</summary>
    public Path2D Path { get; }

    /// <summary>
    /// Distance travelled along the path a second, in the path's <see cref="Path2D.Distances"/>, on the fixed step.
    /// Zero by default, which leaves the entity where <see cref="Offset"/> places it, and a negative speed travels
    /// toward the first point.
    /// </summary>
    public float Speed
    {
        get;
        set
        {
            field = Guard.Finite(value, nameof(value));
            FollowSteps();
        }
    }

    /// <summary>What the follower does at the end of the path it travels toward. <see cref="LoopMode.Once"/> by default.</summary>
    public LoopMode Loop
    {
        get;
        set
        {
            field = Guard.RequireLoop(value, nameof(value));
            FollowSteps();
        }
    }

    /// <summary>Creates a follower of <paramref name="path"/>, standing at its first point.</summary>
    public PathFollower2D(Path2D path)
    {
        ArgumentNullException.ThrowIfNull(path);

        Path = path;
    }

    /// <summary>
    /// The distance along the path the entity stands at, in the path's <see cref="Path2D.Distances"/>, from 0 to its
    /// <see cref="Path2D.Length"/>.
    /// </summary>
    /// <remarks>Writing it moves the entity there at once, and a distance outside that range is clamped into it.</remarks>
    public float Offset
    {
        get => _offset;
        set
        {
            _offset = Math.Clamp(Guard.Finite(value, nameof(value)), 0f, Path.Length);
            FollowSteps();
            Place(teleport: false);
        }
    }

    /// <summary>Whether a <see cref="LoopMode.Once"/> follower stands at the end its <see cref="Speed"/> travels toward.</summary>
    /// <remarks>A looping follower, or one whose speed is zero, never finishes.</remarks>
    public bool IsFinished =>
        Loop == LoopMode.Once && ((Speed > 0f && _offset == Path.Length) || (Speed < 0f && _offset == 0f));

    /// <summary>
    /// Takes the entity's position, where its own scene hooks left it, as the origin and places the entity at
    /// <see cref="Offset"/>. It runs again each time the entity returns to a scene.
    /// </summary>
    /// <inheritdoc/>
    protected internal override void OnStart()
    {
        _origin = Entity!.Position;
        _startOffset = _offset;
        Place(teleport: true);
    }

    /// <summary>Goes back to the <see cref="Offset"/> it started at. A reused entity follows the path from where it is placed next.</summary>
    /// <inheritdoc/>
    protected internal override void OnRemovedFromScene()
    {
        // One that never started keeps the offset it was given.
        if (_origin is null)
        {
            return;
        }

        _origin = null;
        _offset = _startOffset;
        _returning = false;
        StartAgain();
        FollowSteps();
    }

    /// <inheritdoc/>
    protected internal override void OnStep(in StepContext context)
    {
        // A finished follower stands still, as one at zero speed does, whatever else steps its entity.
        if (Speed == 0f || IsFinished)
        {
            return;
        }

        float length = Path.Length;
        float travel = Speed * context.DeltaSeconds;
        bool jumped = false;
        switch (Loop)
        {
            case LoopMode.Once:
                _offset = Math.Clamp(_offset + travel, 0f, length);
                break;
            case LoopMode.Repeat:
                float reached = _offset + travel;
                jumped = !Path.Closed && (reached >= length || reached < 0f);
                _offset = Wrap(reached, length);
                break;
            case LoopMode.PingPong:
                // Out and back is one run of twice the length, unfolded at the last point.
                float period = length + length;
                float unfolded = Wrap((_returning ? period - _offset : _offset) + travel, period);
                _returning = unfolded > length;
                _offset = _returning ? period - unfolded : unfolded;
                break;
        }

        if (IsFinished)
        {
            FollowSteps();
        }

        Place(jumped);
    }

    // A follower steps only while it travels. One finished or standing still leaves its entity where it stands.
    internal override bool Steps => Speed != 0f && !IsFinished;

    /// <inheritdoc/>
    protected internal override void OnDebugPanel(DebugPanel panel)
    {
        panel.Field("Offset", _offset);
        panel.Field("Length", Path.Length);
        panel.Field("Speed", Speed);
        panel.Field("Loop", Loop.ToString());
    }

    // The remainder of value within 0 to period, for a value on either side of that range.
    private static float Wrap(float value, float period)
    {
        float wrapped = value % period;

        return wrapped < 0f ? wrapped + period : wrapped;
    }

    private void Place(bool teleport)
    {
        // Before the start, or once detached, the offset waits for the next placement.
        if (_origin is not { } origin || Entity is not { } entity)
        {
            return;
        }

        Vector2 position = origin + Path.PointAt(_offset);
        if (teleport)
        {
            entity.Teleport(position);
        }
        else
        {
            entity.Position = position;
        }
    }
}
