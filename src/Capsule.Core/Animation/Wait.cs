using System.ComponentModel;

namespace Capsule.Animation;

/// <summary>
/// What a <see cref="Routine"/> awaits before it goes on.
/// </summary>
/// <remarks>
/// The default value continues at once. A wait an animator gives, such as <c>UntilFinished</c>, also resumes inside
/// that animator's step. The routine goes on in the step the animation meets it.
/// </remarks>
public readonly partial struct Wait
{
    private static readonly Func<object?, object?, bool> Stateless = static (_, condition) => ((Func<bool>)condition!)();

    private readonly object? _state;

    // The condition, or what a source's check reads beside its state.
    private readonly object? _argument;

    // Reads the state and argument. Each kind of wait shares one, and a wait allocates nothing.
    private readonly Func<object?, object?, bool>? _check;

    internal int TickCount { get; }

    internal bool HasCondition => _check is not null;

    internal WaitSource? Source { get; }

    internal bool Suspends { get; }

    private Wait(int ticks) => TickCount = ticks;

    private Wait(object? state, object? argument, Func<object?, object?, bool> check)
    {
        _state = state;
        _argument = argument;
        _check = check;
    }

    // A wait its source checks in its own step, as well as its sequence on each step. One that suspends is not checked
    // at the await. It waits for a change still to come.
    internal Wait(WaitSource source, object state, object? argument, Func<object?, object?, bool> check, bool suspends = false)
        : this(state, argument, check)
    {
        Source = source;
        Suspends = suspends;
    }

    /// <summary>
    /// Resumes on the <paramref name="ticks"/>th <see cref="Sequence.Step"/> after the await. Zero continues at once.
    /// </summary>
    public static Wait Ticks(int ticks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ticks);

        return new Wait(ticks);
    }

    /// <summary>
    /// Resumes once <paramref name="condition"/> reads true, checked at the await and then on each <see cref="Sequence.Step"/>.
    /// </summary>
    /// <remarks>
    /// A condition already true at the await continues at once. A lambda that captures anything allocates each time its
    /// await runs. A routine that runs often passes its state to the other overload instead.
    /// </remarks>
    public static Wait Until(Func<bool> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);

        return new Wait(null, condition, Stateless);
    }

    /// <summary>
    /// Resumes once <paramref name="condition"/> reads true of <paramref name="state"/>, checked at the await and then
    /// on each <see cref="Sequence.Step"/>.
    /// </summary>
    /// <remarks>
    /// A condition already true at the await continues at once. Mark the lambda <see langword="static"/>. It then reads
    /// only the state it is passed, and the wait allocates nothing.
    /// </remarks>
    /// <example>
    /// <code>
    /// await Wait.Until(this, static avatar =&gt; avatar.IsOnFloor);
    /// </code>
    /// </example>
    public static Wait Until<TState>(TState state, Func<TState, bool> condition)
        where TState : class
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(condition);

        return new Wait(state, condition, StateCheck<TState>.Check);
    }

    /// <summary>Lets a <see cref="Routine"/> await this wait. Game code awaits the value instead.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public Awaiter GetAwaiter() => new(this);

    internal bool IsMet() => _check!(_state, _argument);

    private static class StateCheck<TState>
        where TState : class
    {
        internal static readonly Func<object?, object?, bool> Check =
            static (state, condition) => ((Func<TState, bool>)condition!)((TState)state!);
    }
}
