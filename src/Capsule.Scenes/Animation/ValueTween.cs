using System.Globalization;
using Capsule.Diagnostics;
using Capsule.Scenes;

namespace Capsule.Animation;

/// <summary>
/// Eases a value from where it stands to a target over a number of steps, handing each value to the setter
/// given at construction.
/// </summary>
/// <remarks>
/// The tween moves in its late step. A <see cref="To"/> called during a step, such as from a press,
/// shows its first tick on that step. Called after the tween's late step or outside a step, it shows it
/// on the next. The setter runs whenever the value changes, and code setting the same property elsewhere
/// is overwritten while a run moves it. A collider moved here meets contacts only on the next step: ease its
/// position with a <see cref="Tween"/> its entity steps in <see cref="Entity.OnStep"/>.
/// <para>
/// A run holds while its entity does not step. Removal from the scene stops it where it stands.
/// </para>
/// </remarks>
/// <example>
/// A panel fading in, which takes presses once it has arrived:
/// <code>
/// ValueTween&lt;float&gt; fade = Add(new ValueTween&lt;float&gt;(alpha => panel.Tint = ColorRgba.White with { A = (byte)(alpha * 255f) }));
/// fade.Finished += () => menu.Interactable = true;
/// fade.Set(0f);
/// fade.To(1f, 12, Ease.OutCubic);
/// </code>
/// </example>
/// <typeparam name="T">The type of value it eases: <see cref="float"/>, <see cref="System.Numerics.Vector2"/>, <see cref="System.Numerics.Vector4"/> or <see cref="Rendering.ColorRgba"/>.</typeparam>
public sealed class ValueTween<T> : Component
{
    private readonly Action<T> _setter;

    private Tween _run;
    private T _from = default!;
    private T _to = default!;

    /// <summary>Raised on the step a run reaches its target, after the setter has heard it.</summary>
    /// <remarks>A handler may start the next run, which shows its first tick on the next step. A run set, stopped or replaced by another raises nothing.</remarks>
    public event Action? Finished;

    /// <summary>The value last handed to the setter, or set. Reads the type's default until the first <see cref="Set"/> or run.</summary>
    public T Value { get; private set; } = default!;

    /// <summary>Whether a run has ticks still to spend.</summary>
    public bool IsRunning => _run.IsRunning;

    /// <summary>Creates a tween handing each value it eases to <paramref name="setter"/>.</summary>
    /// <param name="setter">Receives the value whenever it changes. A lambda capturing its target allocates once, here, and never per step.</param>
    /// <exception cref="NotSupportedException"><typeparamref name="T"/> is a type the tween cannot blend.</exception>
    public ValueTween(Action<T> setter)
    {
        ArgumentNullException.ThrowIfNull(setter);

        if (LinearBlend<T>.Blend is null)
        {
            throw new NotSupportedException(
                $"ValueTween cannot blend {typeof(T).Name}. Ease a float, Vector2, Vector4 or ColorRgba, or step a Tween and blend the value yourself.");
        }

        _setter = setter;
    }

    /// <summary>
    /// Eases from <see cref="Value"/> to <paramref name="target"/> over <paramref name="ticks"/> steps on
    /// <paramref name="ease"/>, replacing any run in progress from where it stands.
    /// </summary>
    public void To(T target, int ticks, Ease ease = Ease.Linear)
    {
        LinearBlend<T>.RequireFinite!(target, nameof(target));
        _run.Start(ticks, ease);
        _from = Value;
        _to = target;
        FollowSteps();
    }

    /// <summary>Stops any run and hands <paramref name="value"/> to the setter at once.</summary>
    public void Set(T value)
    {
        LinearBlend<T>.RequireFinite!(value, nameof(value));
        _run = default;
        FollowSteps();
        Value = value;
        _setter(value);
    }

    /// <summary>Stops any run where it stands, raising nothing.</summary>
    public void Stop()
    {
        _run = default;
        FollowSteps();
    }

    /// <summary>Stops a run where it stands, as <see cref="Stop"/> does.</summary>
    /// <inheritdoc/>
    protected internal override void OnRemovedFromScene() => Stop();

    /// <inheritdoc/>
    protected internal override void OnLateStep(in StepContext context)
    {
        if (!_run.IsRunning)
        {
            return;
        }

        _run.Step();

        // Read before the setter, which may start the next run. The last tick lands on the target exactly, whatever the
        // blend does at one.
        bool finished = _run.IsFinished;
        if (finished)
        {
            FollowSteps();
        }

        T value = finished ? _to : LinearBlend<T>.Blend!(_from, _to, _run.Value);
        if (!LinearBlend<T>.Same!(value, Value))
        {
            Value = value;
            _setter(value);
        }

        if (finished)
        {
            Finished?.Invoke();
        }
    }

    // A tween steps only while a run has ticks to spend.
    internal override bool Steps => _run.IsRunning;

    /// <inheritdoc/>
    protected internal override void OnDebugPanel(DebugPanel panel)
    {
        panel.Field("Value", Format(Value));
        panel.Field("IsRunning", IsRunning);
        if (IsRunning)
        {
            panel.Field("To", Format(_to));
            panel.Field("Tick", string.Create(CultureInfo.InvariantCulture, $"{_run.TicksElapsed} of {_run.Duration}"));
        }
    }

    private static string? Format(T value) => value is IFormattable formattable ? formattable.ToString(null, CultureInfo.InvariantCulture) : value?.ToString();
}
