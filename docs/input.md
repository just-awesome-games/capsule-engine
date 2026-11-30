# Input

After this page you can declare a game's actions, read them in a step, and play a whole run with
nobody at the keyboard. Each type's XML docs hold its rules.

A game reads actions, never keys or pad buttons. Capsule samples one keyboard, one mouse and one gamepad,
and turns them into action state once per fixed step. What each action means is the game's. The gamepad
is the earliest connected at boot, then the pad last pressed, and a press shorter than a frame still reaches a step.
`InputState.PadLost` is set on the step the pad in play disconnects, where a game holds play as it
does on `WindowFocusLost`. `InputState.HasPad` reads whether a pad is in use again. A pad left
connected, or found in the frame of the loss, takes over only once pressed. One connecting later, as
the lost one plugged back in, takes over by itself. Capsule
ships the community controller database. A `gamecontrollerdb.txt` beside the game adds or replaces
mappings, and the log names each connected joystick that no mapping makes a gamepad, with its GUID.
Each line is in SDL's mapping format, which SDL_GameControllerDB documents and whose community tools
write by pressing the pad's buttons in turn. SDL's `SDL_GAMECONTROLLERCONFIG` environment variable,
which Steam Input sets, applies over both. A game tells its own players where the file goes.

| Need | Piece |
| --- | --- |
| A thing the player can do, apart from the device | `InputAction`, `AxisAction` |
| Which buttons and axes drive an action | `InputConfiguration.Bind`, on `Run.Input` |
| An action's state in a step | `StepContext.Input`, an `InputState` |
| Gamepad rumble | `Run.Rumble` |
| The window's cursor | `Run.Cursor` |
| A run played by code | `InputScript`, or an `IInputDriver` of your own |

## Declare the actions

A game declares its actions once at its assembly root and binds them in one place:

```csharp
public static class GameInput
{
    /// <summary>Horizontal movement, in [-1, 1].</summary>
    public static readonly AxisAction Move = new("move");

    /// <summary>Opens the pause menu.</summary>
    public static readonly InputAction Pause = new("pause");

    /// <summary>Binds every action to the devices the game supports.</summary>
    public static void Configure(InputConfiguration input)
    {
        // Axis contributions accumulate. Each pair adds another way to push the same axis.
        input.Bind(Move, Key.A, Key.D);
        input.Bind(Move, PadButton.DPadLeft, PadButton.DPadRight);
        input.Bind(Move, PadAxis.LeftStickX);

        input.Bind(Pause, Key.Escape, PadButton.Start);
    }
}
```

The game object's `GameInstance.OnStart` hands `Run.Input` to `Configure`. Pad deadzones are tuned in the
same place with `InputConfiguration.GamepadDeadzones`.

## Read them in a step

```csharp
protected override void OnStep(in StepContext context)
{
    Position += new Vector2(context.Input.Axis(GameInput.Move) * Speed * context.DeltaSeconds, 0f);

    if (context.Input.WasPressed(GameInput.Pause) || context.Input.WindowFocusLost || context.Input.PadLost)
    {
        _pauseMenu.Open();
    }
}
```

Pressed state exists only inside a step, on `StepContext.Input`, and `Run.Input` holds the bindings.
`InputState` holds the pointer in canvas pixels, and `Camera.CanvasToWorld` maps it into the world.

## Show a button prompt

A label names a button or an action's button, alone or in a text's placeholder:

```csharp
label.SetText(CapsuleStrings.Hints.Open, PadButton.South); // "Press {button} to open"
label.SetText(CapsuleStrings.Hints.Open, GameInput.Open);
label.SetText(GameInput.Open);
label.SetText(Key.LeftShift);
```

An action shows `InputState.ButtonFor`: its first button on `InputState.ActiveDevice`, the device the
player last used, else its first button on any device. A button shows the character the player's
keyboard layout prints on it, else the game's own name for it, else the engine's English name for the pad
family the player used last, as "Cross" on a PlayStation pad. An action with no button shows a name for
none, and a sentence never has a hole. The label follows the device, the pad, the layout, a rebind and the
language by itself. `Run.GetText` takes the same arguments. A game renames or translates a button in its
string tables ([`localization.md`](localization.md#button-names)).

A game that draws its own button art reads `InputState.ButtonFor` and `InputState.PadFamily` to pick the
art, and gives the label the action where it has none. The pad family is recorded input like window
focus, and a driver sets it with `DeviceSnapshot.WithPadFamily`.

## Fit bindings to the player's pad

`InputState.PadHas` reads whether the player's pad has a button, as the pad's mapping defines it. A
pad with no triggers or no shoulders lacks them, and a button its mapping lacks can never be pressed.
Every button reads present until a pad is found, and the last pad's buttons stay after it is
disconnected. `InputState.PadButtonsChanged` is set on the step the set changes, when a game moves a
default binding off a button the pad lacks. The set is recorded input like the pad family, and a
driver sets it with `DeviceSnapshot.WithPadLacking`.

## Rebind at a settings screen

`Run.Input` is the configuration the shell installed, and it stays live. A settings screen replaces
the one button the player changed, in its place, and the action keeps its other buttons. The next read
sees it:

```csharp
if (context.Input.WasAnyPressed(out InputButton pressed))
{
    Run.Input.Replace(GameInput.Pause, shown, pressed);
}
```

`shown` is the button the row shows, one of those `ButtonsFor` returns. `Rebind(action, buttons)`
replaces every button an action has.

A "press a button" prompt waits on `WasAnyPressed`. Set `FocusNavigator.Interactable` false while it
waits, and the menu behind it holds still.

The game persists a rebinding. It keeps the buttons the player may change in the settings document,
where an `InputButton` field saves as `"Key.Space"`, and re-applies them at run start
([`persistence.md`](persistence.md)).

## Rumble

`Run.Rumble` is the run's gamepad rumble, shaped like `Run.Audio`. A step plays pulses on it, and the
host writes the mixed level to the pad after the step.

```csharp
Run.Rumble.Play(low: 0.5f, high: 0.15f, seconds: 0.12f);
Run.Rumble.Volume = settings.RumbleStrength;
```

## The cursor

`Run.Cursor` is the pointer the window shows. A step sets it and the host applies it after the step.
Hide it, confine it, or draw a sprite in its place with the pivot as the hotspot. The host reads the
sprite's texels back, and its texture is never compressed
([`configuring-assets.md`](configuring-assets.md#compression)).

```csharp
Run.Cursor.Visible = false;
Run.Cursor.Image = new Sprite(CapsuleAssets.Textures.CrosshairTexture, new TextureRegion(0, 0, 9, 9), new Vector2(4f, 4f));
```

Every scene starts with the cursor at the run's default. A scene's change never follows the player
into the next one, however they leave. `MakeDefault()` sets that default from the cursor as it stands,
once in the game object's start and again when an option changes it.

## Play a run with no one at the keyboard

An `InputScript` is a fixed sequence of edits and waits, counted in fixed steps. A driver class wraps
one, and the shell reaches it by its class name:

```csharp
public sealed class MenuTour : IInputDriver
{
    private readonly IInputDriver _script = new InputScript()
        .Down(Key.D).Wait(60).Up(Key.D)
        .Tap(Key.Escape).Wait(30)
        .Build();

    public bool TryNext(Scene scene, long tick, out DeviceSnapshot snapshot) => _script.TryNext(scene, tick, out snapshot);
}
```

A driver that decides what to press from what is on screen implements `IInputDriver` directly and
reads the `Scene` it is handed. The sample's
[`Walkthrough`](../samples/MinimalGame/src/MinimalGame.Game/Drivers/Walkthrough.cs) drives a whole
level. A driver reads the scene and survives tuning changes, while a recording replays one exact run
([`debugging.md`](debugging.md#record-and-replay)).

Put drivers in a [development-only directory](build-and-publish.md#development-only-directories), which no
publish carries.

## The standard command line

`WithCommandLine(args)` gives the shell the engine's standard command line, and a game writes no
parser of its own:

```text
dotnet run --project src/MyGame.Shell -- --scene PlayField --driver MenuTour --headless
```

`--help` prints the flags, and `EngineBuilder.WithCommandLine` names the ones a shipping build keeps. The
shell reports `--help` and a refused flag through `CommandLineException`, as
[`getting-started.md`](getting-started.md#the-shell) shows. The build registers each driver and each
`IScenePayload` class with a public parameterless constructor for `--driver` and `--payload`. A driver
that takes constructor arguments reaches a run through `EngineBuilder.WithInputDriver` or
`EngineBuilder.RunHeadless`.

From a test, the same driver plays under `SimulationHost.Play` or `EngineBuilder.RunHeadless`
([`testing.md`](testing.md)).
