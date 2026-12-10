using MinimalGame.Game.Scenes;

namespace MinimalGame.Game.UI;

/// <summary>
/// The options screen's menu: a panel showing three and a half rows of a scrolling column of Jump and Shoot
/// rebinding, the music, effects, screen shake and rumble levels, the display settings, the language and
/// Back, with a <see cref="ScrollBar"/> beside it, over one <see cref="FocusNavigator"/>.
/// </summary>
public sealed class OptionsMenu : BoxContainer
{
    // Canvas pixels between the list and its scroll bar.
    private const float BarGap = 4f;

    // What the Window and Frame cap rows step through. A press moves to the next and wraps. The frame
    // cap also stops at the display's own rate, and wraps to none.
    private const int SmallestWindowScale = 2;
    private const int LargestWindowScale = 6;
    private static readonly int[] FrameCaps = [30, 60, 120, 144, 240];

    private readonly MenuItem _jump = new(CapsuleStrings.Options.Jump, GameInput.Jump);
    private readonly MenuItem _shoot = new(CapsuleStrings.Options.Shoot, GameInput.Shoot);
    private readonly VolumeSlider _music = new(CapsuleStrings.Options.Music);
    private readonly VolumeSlider _effects = new(CapsuleStrings.Options.Effects);
    private readonly VolumeSlider _shake = new(CapsuleStrings.Options.Shake);
    private readonly VolumeSlider _rumble = new(CapsuleStrings.Options.Rumble);

    // Captioned by ShowDisplay from the settings.
    private readonly MenuItem _fullscreen = new();
    private readonly MenuItem _windowSize = new();
    private readonly MenuItem _vsync = new();
    private readonly MenuItem _frameCap = new();
    private readonly MenuItem _lowLatency = new();
    private readonly MenuItem _integerScaling = new();

    private readonly MenuItem _language = new(CapsuleStrings.Options.Language);

    private readonly MenuItem _back = new(CapsuleStrings.Menu.Back);

    private readonly FocusNavigator _navigator;

    // Read once at start and kept: every change mutates this object, writes it and applies its one
    // effect right there.
    private GameSettings _settings = new();

    // The item a capture is listening for, or null while not capturing.
    private MenuItem? _listening;

    // The language the switches' widths are held for.
    private string? _widthsFor;

    public OptionsMenu()
        : base(Axis.Horizontal, Anchor.Center, Vector2.Zero)
    {
        Spacing = BarGap;

        // As wide as the widest row, and tall enough that only half of the fourth row shows, which tells the
        // player there is more below.
        ScrollContainer list = new(Anchor.TopLeft, Vector2.Zero) { Parent = this, MaxSize = new Vector2(float.PositiveInfinity, 3.5f * (MenuItem.BoxHeight + MenuItem.RowSpacing)) };
        BoxContainer column = new(Axis.Vertical, Anchor.TopWide, Vector2.Zero) { Parent = list, Spacing = MenuItem.RowSpacing };

        _jump.Parent = column;
        _shoot.Parent = column;
        _music.Parent = column;
        _effects.Parent = column;
        _shake.Parent = column;
        _rumble.Parent = column;
        _fullscreen.Parent = column;
        _windowSize.Parent = column;
        _vsync.Parent = column;
        _frameCap.Parent = column;
        _lowLatency.Parent = column;
        _integerScaling.Parent = column;
        _language.Parent = column;
        _back.Parent = column;

        _ = new ScrollBar(list) { Parent = this };

        _navigator = Add(new FocusNavigator(GameInput.MenuFocus));

        _language.Pressed += NextLanguage;
        _jump.Pressed += () => Listen(_jump);
        _shoot.Pressed += () => Listen(_shoot);

        // Reset is the menu's only secondary action.
        _jump.SecondaryPressed += _ => Apply(_jump, new InputSettings().Jump);
        _shoot.SecondaryPressed += _ => Apply(_shoot, new InputSettings().Shoot);

        _music.Changed += _ => SetVolume(AudioBuses.Music, _music);
        _effects.Changed += _ => SetVolume(AudioBuses.Sfx, _effects);
        _shake.Changed += _ => SetFeedback();
        _rumble.Changed += _ => SetFeedback();
        _fullscreen.Pressed += () => ChangeDisplay(static settings => settings.Fullscreen = !settings.Fullscreen);
        _windowSize.Pressed += () => ChangeDisplay(static settings => settings.WindowScale = settings.WindowScale >= LargestWindowScale ? SmallestWindowScale : settings.WindowScale + 1);
        _vsync.Pressed += () => ChangeDisplay(static settings => settings.VSync = settings.VSync switch
        {
            VSyncMode.On => VSyncMode.Mailbox,
            VSyncMode.Mailbox => VSyncMode.Off,
            _ => VSyncMode.On,
        });
        _frameCap.Pressed += () => ChangeDisplay(settings => settings.MaxFrameRate = NextFrameCap(settings.MaxFrameRate));
        _lowLatency.Pressed += () => ChangeDisplay(static settings => settings.LowLatency = !settings.LowLatency);
        _integerScaling.Pressed += () => ChangeDisplay(static settings => settings.IntegerScaling = !settings.IntegerScaling);
        _back.Pressed += Leave;
        _navigator.Canceled += Leave;
    }

    /// <inheritdoc/>
    protected override void OnStart()
    {
        _settings = Run.Saves.Read(GameSaves.Settings);
        _music.Value = _settings.MusicVolume;
        _effects.Value = _settings.EffectsVolume;
        _shake.Value = _settings.ShakeStrength;
        _rumble.Value = _settings.RumbleVolume;
        ShowDisplay();
        HoldSwitchWidths();
        Run.Game.Music.Play(CapsuleAssets.Audio.Music.TitleSound);
    }

    // Back cancels a capture here. The navigator reads nothing while a capture listens or on the step
    // it turns back on, and the same press never also leaves the screen.
    /// <inheritdoc/>
    protected override void OnStep(in StepContext context)
    {
        // A language request applies from the start of a step and is active by the time the menu steps.
        if (!string.Equals(Run.Language, _widthsFor, StringComparison.Ordinal))
        {
            HoldSwitchWidths();
        }

        if (_listening is not { } item)
        {
            return;
        }

        if (context.Input.WasPressed(GameInput.Back))
        {
            EndListening(item);
        }
        else if (context.Input.WasAnyPressed(out InputButton button))
        {
            Apply(item, (item == _jump ? _settings.Input.Jump : _settings.Input.Shoot).With(button));
            EndListening(item);
        }
    }

    // Each switch is as wide as its widest setting. The column holds still as the player flips one, in any language.
    private void HoldSwitchWidths()
    {
        _widthsFor = Run.Language;
        _fullscreen.HoldWidthFor(Run.GetText(CapsuleStrings.Options.Fullscreen), Run.GetText(CapsuleStrings.Options.Windowed));
        _vsync.HoldWidthFor(
            Run.GetText(CapsuleStrings.Options.Vsync, CapsuleStrings.Options.On),
            Run.GetText(CapsuleStrings.Options.Vsync, CapsuleStrings.Options.Mailbox),
            Run.GetText(CapsuleStrings.Options.Vsync, CapsuleStrings.Options.Off));
        _lowLatency.HoldWidthFor(Run.GetText(CapsuleStrings.Options.LowLatency, CapsuleStrings.Options.On), Run.GetText(CapsuleStrings.Options.LowLatency, CapsuleStrings.Options.Off));
        _integerScaling.HoldWidthFor(Run.GetText(CapsuleStrings.Options.IntegerScaling, CapsuleStrings.Options.On), Run.GetText(CapsuleStrings.Options.IntegerScaling, CapsuleStrings.Options.Off));
    }

    private void Listen(MenuItem item)
    {
        _listening = item;
        _navigator.Interactable = false;
        item.SetCaption(item == _jump ? CapsuleStrings.Options.JumpListening : CapsuleStrings.Options.ShootListening);
        item.ShowsPrompt = false;
    }

    private void EndListening(MenuItem item)
    {
        item.SetCaption(item == _jump ? CapsuleStrings.Options.Jump : CapsuleStrings.Options.Shoot);
        item.ShowsPrompt = true;
        _listening = null;
        _navigator.Interactable = true;
    }

    // A save moment: the document is written where the player changed it, and the bind is applied
    // from the same value so the run does not wait for a restart. Each device's button is replaced in
    // its place, and the one the player left alone is replaced with itself, which changes nothing.
    private void Apply(MenuItem item, Binding binding)
    {
        InputAction action = item == _jump ? GameInput.Jump : GameInput.Shoot;
        Binding bound = item == _jump ? _settings.Input.Jump : _settings.Input.Shoot;
        Run.Input.Replace(action, bound.Key, binding.Key).Replace(action, bound.Pad, binding.Pad);

        if (item == _jump)
        {
            _settings.Input.Jump = binding;
        }
        else
        {
            _settings.Input.Shoot = binding;
        }

        Run.Saves.Write(GameSaves.Settings, _settings);
    }

    // A save moment like Apply: every caption shows the next language from the next step.
    private void NextLanguage()
    {
        ReadOnlySpan<string> languages = CapsuleStrings.Languages;
        int shown = Run.Language is { } language ? languages.IndexOf(language) : -1;
        _settings.Language = languages[(shown + 1) % languages.Length];
        Run.Language = _settings.Language;
        Run.Saves.Write(GameSaves.Settings, _settings);
    }

    // A save moment like Apply: the document takes both levels from their sliders, and the moved
    // slider's bus takes its level at once.
    private void SetVolume(AudioBus bus, VolumeSlider slider)
    {
        _settings.MusicVolume = _music.Value;
        _settings.EffectsVolume = _effects.Value;
        Run.Saves.Write(GameSaves.Settings, _settings);
        Run.Audio.SetVolume(bus, slider.Value);
    }

    // A save moment like Apply: the document takes the shake and rumble levels from their sliders, and
    // the run takes both at once.
    private void SetFeedback()
    {
        _settings.ShakeStrength = _shake.Value;
        _settings.RumbleVolume = _rumble.Value;
        Run.Saves.Write(GameSaves.Settings, _settings);
        Run.Display.ShakeStrength = _shake.Value;
        Run.Rumble.Volume = _rumble.Value;
    }

    // A save moment like Apply: the run takes the changed display from the same document it is
    // written from.
    private void ChangeDisplay(Action<GameSettings> change)
    {
        change(_settings);
        _settings.ApplyDisplay(Run.Display);
        Run.Saves.Write(GameSaves.Settings, _settings);
        ShowDisplay();
    }

    // The lowest cap above the current one, the display's own rate among them, or none past the highest.
    private int NextFrameCap(int current)
    {
        int next = (int)Math.Round(Run.Display.RefreshRate);
        foreach (int cap in FrameCaps)
        {
            if (cap > current && (next <= current || cap < next))
            {
                next = cap;
            }
        }

        return next > current ? next : 0;
    }

    private void ShowDisplay()
    {
        _fullscreen.SetCaption(_settings.Fullscreen ? CapsuleStrings.Options.Fullscreen : CapsuleStrings.Options.Windowed);
        _windowSize.SetCaption(CapsuleStrings.Options.WindowScale, _settings.WindowScale);
        _windowSize.Enabled = !_settings.Fullscreen;
        _vsync.SetCaption(CapsuleStrings.Options.Vsync, _settings.VSync switch
        {
            VSyncMode.On => CapsuleStrings.Options.On,
            VSyncMode.Mailbox => CapsuleStrings.Options.Mailbox,
            _ => CapsuleStrings.Options.Off,
        });
        if (_settings.MaxFrameRate == 0)
        {
            _frameCap.SetCaption(CapsuleStrings.Options.FrameCap, CapsuleStrings.Options.Off);
        }
        else
        {
            _frameCap.SetCaption(CapsuleStrings.Options.FrameCap, _settings.MaxFrameRate);
        }

        _lowLatency.SetCaption(CapsuleStrings.Options.LowLatency, _settings.LowLatency ? CapsuleStrings.Options.On : CapsuleStrings.Options.Off);
        _integerScaling.SetCaption(CapsuleStrings.Options.IntegerScaling, _settings.IntegerScaling ? CapsuleStrings.Options.On : CapsuleStrings.Options.Off);
    }

    private void Leave() => Run.RequestScene<MainMenu>();
}
