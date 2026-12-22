namespace Capsule.Input;

/// <summary>
/// Everything a game says about input: which buttons and axes stand for its actions, the gamepad
/// deadzones its sampled pad is filtered by, and the host-owned button that opens the debug overlay
/// in a development build.
/// </summary>
/// <remarks>
/// A binding is read from the next step, and a rebind takes effect mid-run. The deadzones apply only
/// to a sampled gamepad. A run played by an input driver treats the driver's snapshots as already
/// filtered.
/// </remarks>
/// <example>
/// <code>
/// public static readonly AxisAction Move = new("move");
/// public static readonly InputAction Confirm = new("confirm");
///
/// public static void Configure(InputConfiguration input, GameSettings settings)
/// {
///     input.GamepadDeadzones(InputConfiguration.DefaultStickDeadzone, InputConfiguration.DefaultTriggerDeadzone);
///     input.Bind(Move, Key.A, Key.D);
///     input.Bind(Move, PadAxis.LeftStickX);
///     input.Bind(Confirm, settings.Input.Confirm.Key, settings.Input.Confirm.Pad);
/// }
/// </code>
/// </example>
public sealed class InputConfiguration
{
    /// <summary>The stick radius a game that never sets one is filtered by.</summary>
    public const float DefaultStickDeadzone = 0.25f;

    /// <summary>The trigger pull a game that never sets one is filtered by.</summary>
    // XInput's trigger threshold, 30 of 255.
    public const float DefaultTriggerDeadzone = 0.12f;

    // Written at configuration time and on a rebind, and read every step. Indexed by the action's own index. A read
    // hashes nothing. A null row is an unbound action, and index 0 is the unnamed action that binding refuses.
    private InputButton[]?[] _buttons = [];
    private AxisSource[]?[] _sources = [];

    /// <summary>Stick radius below which the stick reads as centred, <see cref="DefaultStickDeadzone"/> until <see cref="GamepadDeadzones"/> sets it.</summary>
    public float StickDeadzone { get; private set; } = DefaultStickDeadzone;

    /// <summary>Trigger pull below which the trigger reads as released, <see cref="DefaultTriggerDeadzone"/> until <see cref="GamepadDeadzones"/> sets it.</summary>
    public float TriggerDeadzone { get; private set; } = DefaultTriggerDeadzone;

    /// <summary>
    /// The host-owned button that opens Capsule's debug overlay in a development build,
    /// <see cref="Key.Grave"/> by default. The button does not reach the simulation and wins over a
    /// game binding of the same button.
    /// </summary>
    /// <remarks>
    /// It is inert in a shipping publish, and <see cref="InputButton.None"/> disables the overlay.
    /// </remarks>
    public InputButton DebugOverlayButton { get; private set; } = Key.Grave;

    // Counts every write to an action's buttons, which a label naming an action's button follows.
    internal int BindingVersion { get; private set; }

    // Set when the run's first scene starts. The overlay reads DebugOverlayButton once at construction,
    // and a write after that would silently do nothing.
    internal bool Started { get; set; }

    /// <summary>
    /// Adds <paramref name="buttons"/> to <paramref name="action"/>, and any of them then stands for
    /// it. Keys and pad buttons mix freely, and a second bind unions with the first.
    /// </summary>
    public InputConfiguration Bind(InputAction action, params ReadOnlySpan<InputButton> buttons)
    {
        Require(action, buttons);
        Union(ref Row(ref _buttons, action.Index), buttons);
        BindingVersion++;

        return this;
    }

    /// <summary>
    /// Adds the position of <paramref name="axis"/> to what <paramref name="action"/> reads. A second
    /// bind accumulates with the first, and binding the same source again changes nothing.
    /// </summary>
    public InputConfiguration Bind(AxisAction action, PadAxis axis)
    {
        RequireName(action.Index, nameof(action));

        if (axis == PadAxis.None)
        {
            throw new ArgumentException($"'{action.Name}' cannot be bound to {nameof(PadAxis)}.{nameof(PadAxis.None)}.", nameof(axis));
        }

        return Accumulate(action, new AxisSource(axis, null, InputButton.None, InputButton.None));
    }

    /// <summary>
    /// Adds the notches <paramref name="axis"/> of the mouse wheel turns each step to what
    /// <paramref name="action"/> reads, unclamped. A second bind accumulates with the first.
    /// </summary>
    public InputConfiguration Bind(AxisAction action, MouseAxis axis)
    {
        RequireName(action.Index, nameof(action));

        if (axis is not (MouseAxis.ScrollX or MouseAxis.ScrollY))
        {
            throw new ArgumentOutOfRangeException(nameof(axis), axis, $"{nameof(MouseAxis)} has no such axis.");
        }

        return Accumulate(action, new AxisSource(PadAxis.None, axis, InputButton.None, InputButton.None));
    }

    /// <summary>
    /// Adds a digital pair to <paramref name="action"/>, reading -1 while <paramref name="negative"/>
    /// is held and +1 while <paramref name="positive"/> is. Holding both contributes 0.
    /// </summary>
    public InputConfiguration Bind(AxisAction action, InputButton negative, InputButton positive)
    {
        RequireName(action.Index, nameof(action));
        RequireButton(negative, action.Name, nameof(negative));
        RequireButton(positive, action.Name, nameof(positive));

        return Accumulate(action, new AxisSource(PadAxis.None, null, negative, positive));
    }

    /// <summary>
    /// Replaces every button bound to <paramref name="action"/> with <paramref name="buttons"/>,
    /// effective from the next read.
    /// </summary>
    public InputConfiguration Rebind(InputAction action, params ReadOnlySpan<InputButton> buttons)
    {
        Require(action, buttons);
        Row(ref _buttons, action.Index) = null;

        return Bind(action, buttons);
    }

    /// <summary>
    /// Replaces <paramref name="from"/> with <paramref name="to"/> in the buttons bound to
    /// <paramref name="action"/>, in its place, and keeps the others and their order.
    /// </summary>
    /// <remarks>
    /// A button already bound to the action moves into the replaced one's place, and the action never
    /// holds a button twice. Replacing a button with itself changes nothing.
    /// </remarks>
    /// <example>
    /// A settings screen replaces only the button of the device the player pressed:
    /// <code>
    /// if (context.Input.WasAnyPressed(out InputButton pressed))
    /// {
    ///     Run.Input.Replace(Confirm, current, pressed);
    /// }
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException">
    /// <paramref name="from"/> is not bound to <paramref name="action"/>. Pass one of the buttons
    /// <see cref="ButtonsFor"/> returns, or add a button with <see cref="Bind(InputAction, ReadOnlySpan{InputButton})"/>.
    /// </exception>
    public InputConfiguration Replace(InputAction action, InputButton from, InputButton to)
    {
        RequireName(action.Index, nameof(action));
        RequireButton(to, action.Name, nameof(to));

        ReadOnlySpan<InputButton> bound = Bound(_buttons, action.Index);
        int slot = bound.IndexOf(from);
        if (slot < 0)
        {
            throw new ArgumentException(
                $"'{action.Name}' has no {from} bound to replace. Pass one of the buttons ButtonsFor returns, or bind {to} with Bind.",
                nameof(from));
        }

        if (from == to)
        {
            return this;
        }

        // A new row rather than an edit, as Union writes. A span ButtonsFor handed out keeps the set it was read from.
        InputButton[] row = new InputButton[bound.Contains(to) ? bound.Length - 1 : bound.Length];
        int written = 0;
        for (int i = 0; i < bound.Length; i++)
        {
            if (i == slot)
            {
                row[written++] = to;
            }
            else if (bound[i] != to)
            {
                row[written++] = bound[i];
            }
        }

        _buttons[action.Index] = row;
        BindingVersion++;

        return this;
    }

    /// <summary>Removes every button bound to <paramref name="action"/>, which then reads as unbound.</summary>
    public InputConfiguration Unbind(InputAction action)
    {
        RequireName(action.Index, nameof(action));
        Row(ref _buttons, action.Index) = null;
        BindingVersion++;

        return this;
    }

    /// <summary>Removes every source bound to <paramref name="action"/>, which then reads as unbound.</summary>
    public InputConfiguration Unbind(AxisAction action)
    {
        RequireName(action.Index, nameof(action));
        Row(ref _sources, action.Index) = null;

        return this;
    }

    /// <summary>Buttons bound to <paramref name="action"/>. Empty when the action is unbound.</summary>
    public ReadOnlySpan<InputButton> ButtonsFor(InputAction action) => Bound(_buttons, action.Index);

    /// <summary>
    /// A stick reading inside <paramref name="stick"/> radially reads centred, and a trigger pull
    /// below <paramref name="trigger"/> reads released. Past either threshold, the remainder is
    /// remapped onto [0, 1].
    /// </summary>
    /// <param name="stick">Stick radius, in [0, 1). Zero applies no stick deadzone.</param>
    /// <param name="trigger">Trigger pull, in [0, 1). Zero applies no trigger deadzone.</param>
    public InputConfiguration GamepadDeadzones(float stick, float trigger)
    {
        RequireDeadzone(stick, nameof(stick));
        RequireDeadzone(trigger, nameof(trigger));
        StickDeadzone = stick;
        TriggerDeadzone = trigger;

        return this;
    }

    /// <summary>
    /// Sets the host-owned button that opens Capsule's debug overlay. It may be a key, pad button,
    /// mouse button or stick direction, and <see cref="InputButton.None"/> leaves the overlay
    /// unreachable.
    /// </summary>
    /// <param name="button">The button that toggles the overlay on its leading edge.</param>
    /// <exception cref="InvalidOperationException">
    /// The run's first scene has started. Call this from the game scene's <c>OnStart</c>.
    /// </exception>
    public InputConfiguration DebugOverlay(InputButton button)
    {
        if (Started)
        {
            throw new InvalidOperationException("The debug-overlay button is read at boot. Set it from the game scene's OnStart.");
        }

        DebugOverlayButton = button;

        return this;
    }

    // Whether any button bound to action is held in snapshot, or any of only its mouse buttons or only the rest.
    internal bool IsAnyDown(InputAction action, in DeviceSnapshot snapshot, bool? mouse = null)
    {
        ReadOnlySpan<InputButton> buttons = Bound(_buttons, action.Index);

        for (int i = 0; i < buttons.Length; i++)
        {
            if ((mouse is not { } only || buttons[i].IsMouseButton == only) && buttons[i].IsDown(snapshot))
            {
                return true;
            }
        }

        return false;
    }

    // What action reads in snapshot. Buttons and pad axes are summed and clamped to [-1, 1]. Wheel
    // notches are a count and add on after the clamp. An unbound action reads 0.
    internal float AxisValue(AxisAction action, in DeviceSnapshot snapshot)
    {
        ReadOnlySpan<AxisSource> sources = Bound(_sources, action.Index);

        float bounded = 0f;
        float notches = 0f;
        for (int i = 0; i < sources.Length; i++)
        {
            if (sources[i].Wheel is null)
            {
                bounded += sources[i].Read(snapshot);
            }
            else
            {
                notches += sources[i].Read(snapshot);
            }
        }

        return Math.Clamp(bounded, -1f, 1f) + notches;
    }

    private static void RequireDeadzone(float value, string parameterName)
    {
        Guard.Finite(value, parameterName);
        ArgumentOutOfRangeException.ThrowIfNegative(value, parameterName);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value, 1f, parameterName);
    }

    private static ReadOnlySpan<T> Bound<T>(T[]?[] rows, int index) =>
        (uint)index < (uint)rows.Length && rows[index] is { } bound ? bound : [];

    // The row for an action, growing the table to reach it. Actions are interned in declaration order.
    // A game's table is as long as the actions it declares.
    private static ref T[]? Row<T>(ref T[]?[] rows, int index)
    {
        if (index >= rows.Length)
        {
            Array.Resize(ref rows, index + 1);
        }

        return ref rows[index];
    }

    // The checks Bind and Rebind share: a named action and at least one representable button.
    private static void Require(InputAction action, ReadOnlySpan<InputButton> buttons)
    {
        RequireName(action.Index, nameof(action));

        if (buttons.IsEmpty)
        {
            throw new ArgumentException("An action must be bound to at least one button.", nameof(buttons));
        }

        for (int i = 0; i < buttons.Length; i++)
        {
            RequireButton(buttons[i], action.Name, nameof(buttons));
        }
    }

    private static void RequireName(int index, string parameterName)
    {
        if (index == 0)
        {
            throw new ArgumentException("An action must be named.", parameterName);
        }
    }

    private static void RequireButton(InputButton button, string actionName, string parameterName)
    {
        if (button.IsNone)
        {
            throw new ArgumentException(
                $"'{actionName}' cannot be bound to {nameof(InputButton)}.{nameof(InputButton.None)}.",
                parameterName);
        }

        // Checked once here so reading a snapshot never has to. A snapshot cannot hold a key or button
        // outside its device's capacity. Binding one would silently never fire.
        if (!button.IsRepresentable)
        {
            throw new ArgumentException(
                $"'{actionName}' cannot be bound to {button}, which is outside its device's capacity.",
                parameterName);
        }
    }

    private static void Union<T>(ref T[]? row, ReadOnlySpan<T> items)
    {
        List<T> merged = row is { } existing ? [.. existing] : [];
        foreach (T item in items)
        {
            if (!merged.Contains(item))
            {
                merged.Add(item);
            }
        }

        row = [.. merged];
    }

    private InputConfiguration Accumulate(AxisAction action, AxisSource source)
    {
        Union(ref Row(ref _sources, action.Index), [source]);

        return this;
    }

    // One contribution to an axis action: a pad axis, a wheel axis, or a digital pair. A wheel source
    // reads a count of notches, not a bounded position. AxisValue keeps it out of the clamp.
    private readonly record struct AxisSource(PadAxis Analog, MouseAxis? Wheel, InputButton Negative, InputButton Positive)
    {
        internal float Read(in DeviceSnapshot snapshot) => Wheel switch
        {
            MouseAxis.ScrollX => snapshot.Scroll.X,
            MouseAxis.ScrollY => snapshot.Scroll.Y,
            _ => Analog != PadAxis.None
                ? snapshot.Axis(Analog)
                : (Positive.IsDown(snapshot) ? 1f : 0f) - (Negative.IsDown(snapshot) ? 1f : 0f),
        };
    }
}
