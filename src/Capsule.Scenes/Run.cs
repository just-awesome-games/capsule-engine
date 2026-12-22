using System.Globalization;
using System.Numerics;
using Capsule.Audio;
using Capsule.Diagnostics;
using Capsule.Input;
using Capsule.Localization;
using Capsule.Persistence;
using Capsule.Rendering;
using Capsule.Scenes;
using Capsule.UI;

namespace Capsule;

/// <summary>
/// One launch of the game from boot to exit, as the simulation sees it. The engine installs the run on
/// every scene before the scene starts, and every scene the run opens shares it.
/// </summary>
/// <remarks>
/// Bus volumes, the random sequence, the save documents, the clock, a pending frame capture and the game
/// scene survive transitions.
/// <para>
/// At most one transition is pending at a time. Within a step the first transition request wins, and
/// an exit request replaces it. The host takes the pending transition after the step. Every
/// transition request after <see cref="RequestExit"/> throws.
/// </para>
/// </remarks>
public sealed class Run
{
    // The canvas a run uses when none is supplied, 1280 by 720 pixels.
    internal static Vector2 StandardCanvas { get; } = new(1280f, 720f);

    private SceneTransition? _transition;
    private SceneTransition? _prefetch;
    private Scene? _game;
    private FrameView? _gameView;
    private bool _gameViewStale = true;

    // Whether a step has begun, after which a language request waits for the next one.
    private bool _stepped;
    private bool _languagePending;

    // The casing rules of each language applied, kept so that applying one again resolves nothing.
    private Dictionary<string, TextInfo>? _casings;

    // The key and arguments GetText fills, and the buffer it decodes them into, both kept for the next call.
    // A call holds _keyedText out of the field while it fills it.
    private KeyedText? _keyedText;
    private char[] _textBuffer = [];

    // Whether a scene has started under this run, after which its game scene can no longer start.
    internal bool SceneStarted { get; set; }

    // Set while the host stops the scene a transition replaced. What that scene requests is dropped, as a second
    // request in one step is, and never replaces the scene that opened. An exit still counts.
    internal bool StoppingReplaced { get; set; }

    // Whether this run's scenes draw the engine's debug channels. On for the game's run. A host turns
    // it off on the run backing its own overlay, whose entities are not the game's.
    internal bool EmitsDebugDraw { get; init; } = true;

    // The render surface the host draws the world on, or null when it draws straight into the back
    // buffer. The camera resolves its canvas to world conversion through the same geometry.
    internal (int Width, int Height)? RenderResolution { get; init; }

    /// <summary>
    /// The screen layer's extent in canvas pixels, with the origin at the top-left corner and Y running
    /// down, defaulting to 1280 by 720.
    /// </summary>
    /// <remarks>
    /// A windowed run takes the canvas the game declared at boot, then the declared render resolution,
    /// then the window size the run was configured to open at. It does not follow a window the player
    /// resizes. The canvas scales to fit the surface that presents the frame. A
    /// <see cref="ScreenEntity"/> anchors and hit-tests against this extent. A camera fit that reveals
    /// more world than the canvas covers keeps the screen layer at this extent, centred in the surface
    /// the world was drawn on. A larger canvas draws a smaller interface, and screen entities lay out
    /// against a new value from the next step.
    /// </remarks>
    public Vector2 Canvas
    {
        get;

        set
        {
            if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || value.X <= 0f || value.Y <= 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "A canvas component must be finite and greater than zero.");
            }

            field = value;
        }
    } = StandardCanvas;

    /// <summary>
    /// The language keyed text shows, as a BCP 47 tag such as <c>pt-BR</c>, or null, the default, for each
    /// string table's fallback language.
    /// </summary>
    /// <remarks>
    /// The getter returns the latest request at once, for a game to save. A request made before the run's
    /// first step applies at once, and one made after it applies from the start of the next step. A tag no table ships
    /// shows the closest shipped language, else the fallback, and never throws. A windowed run no driver
    /// plays starts in the shipped language closest to the player's preference. A headless or driven run
    /// starts in the fallback language. <c>qps-ploc</c> shows the fallback accented and lengthened in a
    /// development build, and as it is in a shipping one.
    /// </remarks>
    public string? Language
    {
        get;

        set
        {
            if (value is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(value);
            }

            if (string.Equals(value, field, StringComparison.Ordinal))
            {
                return;
            }

            field = value;
            if (_stepped)
            {
                _languagePending = true;
            }
            else
            {
                ApplyLanguage();
            }
        }
    }

    // The language keyed text resolves against, the last request applied.
    internal string? ActiveLanguage { get; private set; }

    // The casing rules of the active language, which a cased label applies.
    internal TextInfo Casing { get; private set; } = TextCasing.RulesFor(null);

    // Counts every applied language request. A keyed label re-resolves when it changes.
    internal int LanguageVersion { get; private set; }

    // Counts changes to anything keyed text resolves against: the language, and the input a button's name
    // reads. A container's cached solve compares it, since a label's text can change with no write. It starts
    // above zero, the version a solve outside any run reads.
    internal int TextVersion
    {
        get
        {
            InputState input = InputState;
            (int, InputDevice, PadFamily, int, int) sources = (LanguageVersion, input.ActiveDevice, input.PadFamily, Input.BindingVersion, input.KeyLayoutVersion);
            if (sources != _textSources)
            {
                _textSources = sources;
                field++;
            }

            return field;
        }
    } = 1;

    private (int Language, InputDevice Device, PadFamily Family, int Bindings, int Layout) _textSources;

    // The input state every step of the run advances, which a label naming a button reads between steps too.
    // Built on first use over the run's bindings. The host advances this instance.
    internal InputState InputState => field ??= new InputState(Input);

    // The table the shell was configured with, whose buttons group renames buttons. Null in a run built by
    // hand, where a button in a text takes the names of that text's own table.
    internal StringTable? Strings { get; init; }

    /// <summary>Whether every frame of the run is drawn pixel-perfect, as <see cref="FrameView.PixelPerfect"/> describes. False by default.</summary>
    public bool PixelPerfect { get; init; }

    /// <summary>
    /// The run's deterministic random source, the instance the run was built with.
    /// </summary>
    /// <remarks>
    /// A scene transition neither reseeds nor rewinds it. In a shell-built run it is stream 0 of the seed
    /// <c>EngineBuilder.WithRandomSeed</c> describes. A domain whose draws must not disturb another takes its own stream, as
    /// <c>new RandomSource(Random.Seed, MyStreams.Map)</c>.
    /// </remarks>
    public RandomSource Random { get; }

    /// <summary>
    /// The run's audio mixer, owned by the engine and the same instance for the whole run.
    /// </summary>
    /// <remarks>
    /// A voice an outgoing scene starts keeps playing across a transition until its starter stops it.
    /// Bus volumes and bus pause state set once hold for every later scene. Use an
    /// <see cref="Capsule.Audio.AudioSource"/> for per-entity sound and this mixer for sound no entity
    /// owns.
    /// </remarks>
    public AudioMixer Audio { get; }

    /// <summary>
    /// The run's gamepad rumble, owned by the engine and the same instance for the whole run.
    /// </summary>
    /// <remarks>
    /// A pulse an outgoing scene starts keeps playing across a transition until it ends or its starter
    /// stops it. The host rests the motors on focus loss, disconnect, exit and crash,
    /// while the keyboard or mouse is the active device, and while the debug overlay holds the run.
    /// A headless run reaches the same level with no pad.
    /// </remarks>
    public Rumble Rumble { get; }

    /// <summary>The run's mouse cursor, owned by the engine and the same instance for the whole run.</summary>
    public Cursor Cursor { get; }

    /// <summary>
    /// The run's window and frame pacing, the one the shell configured through its builder. A settings
    /// screen changes it, and the host applies each change after the frame's steps.
    /// </summary>
    public Display Display { get; init; } = new();

    /// <summary>
    /// The run's save documents, one store shared by every scene it opens. The host restores it before
    /// the first scene composes, and settings are readable from the game scene's constructor.
    /// </summary>
    public SaveStore Saves { get; }

    /// <summary>Whether game code has asked this run to end. Once true, it stays true.</summary>
    public bool ExitRequested { get; private set; }

    /// <summary>
    /// The path of the frame capture waiting for the next drawn frame, or null when none is pending. The
    /// host clears it when it takes the request.
    /// </summary>
    public string? FrameCaptureRequested { get; private set; }

    /// <summary>
    /// The run's input configuration, which the game scene binds in its <c>OnStart</c>.
    /// It stays live: a rebind applies from the next read and a deadzone change from the next sampled frame.
    /// </summary>
    public InputConfiguration Input { get; init; } = new();

    /// <summary>
    /// How many simulation seconds one wall second is worth, defaulting to 1.
    /// </summary>
    /// <remarks>
    /// A different pace makes the run step more or less often per wall second. The fixed step, each
    /// step's tick and each step's time stay identical at any pace.
    /// <para>
    /// It is the whole game's speed, such as an assist option that plays everything slower, menus and
    /// interface included. A game may set it from a step and reads it only from host-facing code, or a
    /// replay diverges. A pause is <c>Scene.Paused</c>, a hit-stop is <c>Scene.Freeze</c>, and slow motion
    /// inside the game is its entities' own stepping, never a pace. A headless run counts steps and
    /// ignores it. The per-frame step bound does not change. A pace that needs more steps than one frame
    /// allows runs that frame at its bound and drops the backlog.
    /// </para>
    /// </remarks>
    public double TimeScale
    {
        get;

        set
        {
            if (!double.IsFinite(value) || value <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The time scale must be finite and greater than zero. To hold the game, set Scene.Paused. To hold a few steps, call Scene.Freeze.");
            }

            field = value;
        }
    } = 1;

    /// <summary>
    /// The index of the step running, and between steps the number of steps the run has run. Inside a
    /// step it equals <see cref="StepContext.Tick"/>.
    /// </summary>
    /// <remarks>
    /// It reads 0 in the game scene's <c>OnStart</c> and the run's whole length in steps in its
    /// <c>OnStop</c>. A scene transition does not reset it.
    /// </remarks>
    public long Tick { get; private set; }

    /// <summary>
    /// Simulated seconds at <see cref="Tick"/>, not wall clock. Inside a step it equals
    /// <see cref="StepContext.TotalSeconds"/>.
    /// </summary>
    /// <remarks>
    /// It reads 0 in the game scene's <c>OnStart</c> and the run's whole simulated length in its
    /// <c>OnStop</c>.
    /// </remarks>
    public double TotalSeconds => Tick * StepSeconds;

    /// <summary>Simulated seconds per step, the reciprocal of the step rate the run was built with, 60 by default.</summary>
    public double StepSeconds { get; }

    /// <summary>Starts a run.</summary>
    /// <param name="random">The source kept as <see cref="Random"/>. Omit it for a new one on the default seed.</param>
    /// <param name="stepHertz">Simulation steps per second of simulated time. Positive, 60 by default.</param>
    public Run(RandomSource? random = null, int stepHertz = StepContext.DefaultStepHertz)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stepHertz);

        StepSeconds = 1.0 / stepHertz;
        Random = random ?? new RandomSource();
        Audio = new AudioMixer(StepSeconds);
        Rumble = new Rumble(StepSeconds);
        Cursor = new Cursor();
        Saves = new SaveStore();
    }

    /// <summary>
    /// Builds the run's game scene through <paramref name="create"/> and starts it, as the engine's host does
    /// for <c>EngineBuilder.WithGame</c>. The game scene lasts the whole run, beside every scene the run opens.
    /// </summary>
    /// <remarks>
    /// A test that builds its run by hand calls it before the run's first scene. Every step then runs the game
    /// scene's step before the current scene's and its late step after, and <see cref="SimulationHost.End"/>
    /// stops it after the last scene. <see cref="GameScene{TGame}"/> reads it.
    /// </remarks>
    /// <example>
    /// <code>
    /// Run run = new();
    /// MyGameScene game = run.StartGame(static _ => new MyGameScene());
    /// using SimulationHost host = new(new Title(), run: run);
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">
    /// The run already holds a game scene, or its first scene has started.
    /// </exception>
    public TGame StartGame<TGame>(Func<Run, TGame> create)
        where TGame : Scene
    {
        ArgumentNullException.ThrowIfNull(create);

        if (_game is not null)
        {
            throw new InvalidOperationException("A run holds one game scene. Start it once, and hold every run-wide object as a member of it.");
        }

        if (SceneStarted)
        {
            throw new InvalidOperationException("This run's first scene has started. Start the game scene before building the run's first scene.");
        }

        TGame game = create(this);
        ArgumentNullException.ThrowIfNull(game, nameof(create));

        // Refused before any write, as a scene a simulation starts is.
        game.RequireUnstarted();
        _gameView = new FrameView();
        game.IsGame = true;
        game.Run = this;
        _game = game;
        try
        {
            game.Start(null);
        }
        catch (Exception startFailure)
        {
            Failure.CleanUp(startFailure, game.Stop, $"Starting and then cleaning up {game.GetType().Name} both failed.");
            throw;
        }

        return game;
    }

    /// <summary>The run's game scene, as <typeparamref name="TGame"/>.</summary>
    /// <exception cref="InvalidOperationException">
    /// The run has no game scene, or its game scene is not a <typeparamref name="TGame"/>.
    /// </exception>
    public TGame GameScene<TGame>()
        where TGame : Scene
    {
        if (_game is null)
        {
            throw new InvalidOperationException("This run has no game scene. Pass the game scene's factory to EngineBuilder.WithGame, or to Run.StartGame in a test.");
        }

        if (_game is not TGame game)
        {
            throw new InvalidOperationException($"The run's game scene is a {_game.GetType()}, not a {typeof(TGame)}.");
        }

        return game;
    }

    /// <summary>
    /// Asks the host to replace the current scene with <typeparamref name="TScene"/> after the
    /// current step.
    /// </summary>
    /// <remarks>
    /// The first request in a step wins. A scene that is stopping because another replaced it can request nothing, and
    /// what its hooks ask for is dropped.
    /// </remarks>
    /// <param name="payload">State offered to the scene that opens.</param>
    public void RequestScene<TScene>(IScenePayload? payload = null)
        where TScene : Scene =>
        TryRequest(SceneTransition.ToScene(typeof(TScene), payload));

    /// <summary>
    /// Asks the host to replace the current scene after the current step with the scene the named
    /// document backs, or with a plain <see cref="Scene"/> composed from it when no class claims it.
    /// </summary>
    /// <param name="scene">The document's key, a <c>CapsuleAssets.Scenes</c> member.</param>
    /// <param name="payload">State offered to the scene that opens.</param>
    public void RequestScene(SceneKey scene, IScenePayload? payload = null) =>
        TryRequest(SceneTransition.ToName(scene.Required(nameof(scene)), payload));

    /// <summary>
    /// Starts loading the scene document and the media <typeparamref name="TScene"/> preloads when it opens
    /// with <paramref name="payload"/>, after the current step.
    /// </summary>
    /// <remarks>
    /// A step that opens a scene drops a prefetch asked for before the scene opened. One that scene's start asks for
    /// starts after the next step. The prefetch constructs the scene and runs its <c>CollectAssets</c> at the end of
    /// the step it starts after. When the scene's
    /// document is first read on a worker thread, it does so at the end of the step 0.1 seconds of simulated time
    /// later, or on the step that requests the scene if that comes first. Whichever step needs the document waits
    /// for the read, and how long it takes changes no step. The browser and WASI have no worker thread to wait
    /// on and read the document on the game thread at that step. At most one scene is prefetched. A request
    /// for the same scene with an equal payload starts that instance and runs its <c>OnStart</c>, whether each
    /// names the scene by its class or by its document's key. Any other request, a restart, an exit or a
    /// prefetch of another scene or payload releases it unstarted. A request opening the scene with another
    /// payload constructs it again, preloads what that payload declares and releases the prefetched media it
    /// does not declare.
    /// </remarks>
    /// <param name="payload">The payload the scene's <c>CollectAssets</c> reads as its <c>EntryPayload</c>.</param>
    public void PrefetchScene<TScene>(IScenePayload? payload = null)
        where TScene : Scene =>
        Prefetch(SceneTransition.ToScene(typeof(TScene), payload));

    /// <summary>Prefetches the named document's scene, as <see cref="PrefetchScene{TScene}"/> does for a class.</summary>
    /// <param name="scene">The document's key, a <c>CapsuleAssets.Scenes</c> member.</param>
    /// <param name="payload">The payload the scene's <c>CollectAssets</c> reads as its <c>EntryPayload</c>.</param>
    public void PrefetchScene(SceneKey scene, IScenePayload? payload = null) =>
        Prefetch(SceneTransition.ToName(scene.Required(nameof(scene)), payload));

    /// <summary>Asks the host to reconstruct the current scene after the current step.</summary>
    public void RequestRestart() => TryRequest(SceneTransition.Restart(null, false));

    /// <summary>
    /// Asks the host to reconstruct the current scene with <paramref name="payload"/> after the
    /// current step.
    /// </summary>
    /// <param name="payload">State supplied to the reconstructed scene. Passing null supplies null.</param>
    public void RequestRestart(IScenePayload? payload) => TryRequest(SceneTransition.Restart(payload, true));

    /// <summary>
    /// Asks the host to shut down after the current step. The exit replaces any pending transition
    /// and drops any pending frame capture and prefetch.
    /// </summary>
    /// <remarks>A second call does nothing, and nothing cancels it.</remarks>
    public void RequestExit()
    {
        if (ExitRequested)
        {
            return;
        }

        ExitRequested = true;
        _transition = SceneTransition.Exit();
        FrameCaptureRequested = null;
        _prefetch = null;
    }

    /// <summary>
    /// Asks the host to save the next frame it draws as a PNG at <paramref name="path"/>,
    /// overwriting whatever is there and creating the directory the path names.
    /// </summary>
    /// <param name="path">
    /// Where to write the PNG. A relative path resolves against the process working directory.
    /// </param>
    /// <remarks>
    /// The image is the surface the world was drawn on: the declared render resolution, or the window's
    /// frame at its extent in pixels when the run declares none. It never shows the debug overlay. A
    /// capture is not tied to the step that requested it. The host
    /// may run more steps before it next draws, and the frame shows the last of them interpolated from
    /// the one before. Requesting again before the host takes the request replaces the path, and the
    /// request survives a scene transition.
    /// A frame with no surface to draw on, such as a minimised window, leaves the request pending. A run
    /// with no window (<c>RunHeadless</c>, or <c>--headless</c>, under <c>--capture</c> too) clears the
    /// request and writes nothing. A failed save writes no file, reports through <see cref="Capsule.Diagnostics.Log"/> at
    /// <see cref="Capsule.Diagnostics.LogLevel.Warning"/>, and drops the request without throwing.
    /// </remarks>
    public void CaptureFrame(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ThrowIfExitRequested();

        FrameCaptureRequested = path;
    }

    /// <summary>Returns <paramref name="text"/> in the run's active language, the one its labels show.</summary>
    /// <remarks>
    /// The string keeps this language after a later <see cref="Language"/> request. Text on screen belongs in
    /// a <see cref="Label"/>, which follows the request and allocates nothing. Once warm, a call allocates
    /// only the string it returns.
    /// </remarks>
    /// <example>
    /// <code>
    /// Log.Info(Run.GetText(CapsuleStrings.Menu.Begin));
    /// </code>
    /// </example>
    /// <param name="text">A <c>CapsuleStrings</c> member taking no arguments.</param>
    public string GetText(TextKey text)
    {
        KeyedText keyed = TakeKeyedText();
        keyed.Set(text);

        return KeepAndDecode(keyed);
    }

    /// <summary>Returns <paramref name="text"/> in the run's active language with its one placeholder filled.</summary>
    /// <remarks>
    /// The argument fills as <see cref="Label.SetText{T0}(TextKey, T0)"/> fills it, and the string keeps
    /// this language as <see cref="GetText(TextKey)"/> states.
    /// </remarks>
    /// <example>
    /// <code>
    /// string speed = Run.GetText(CapsuleStrings.Options.Speed, CapsuleStrings.Options.Fast);
    /// </code>
    /// </example>
    /// <param name="text">A <c>CapsuleStrings</c> member taking one argument.</param>
    /// <param name="arg0">The value of the text's first placeholder.</param>
    public string GetText<T0>(TextKey text, T0 arg0)
    {
        KeyedText keyed = TakeKeyedText();
        keyed.Set(text, arg0);

        return KeepAndDecode(keyed);
    }

    /// <summary>Returns <paramref name="text"/> in the run's active language with its two placeholders filled.</summary>
    /// <remarks>Each argument fills as <see cref="GetText{T0}(TextKey, T0)"/> fills one.</remarks>
    /// <param name="text">A <c>CapsuleStrings</c> member taking two arguments.</param>
    /// <param name="arg0">The value of the text's first placeholder.</param>
    /// <param name="arg1">The value of the text's second placeholder.</param>
    public string GetText<T0, T1>(TextKey text, T0 arg0, T1 arg1)
    {
        KeyedText keyed = TakeKeyedText();
        keyed.Set(text, arg0, arg1);

        return KeepAndDecode(keyed);
    }

    /// <summary>Returns <paramref name="text"/> in the run's active language with its three placeholders filled.</summary>
    /// <remarks>Each argument fills as <see cref="GetText{T0}(TextKey, T0)"/> fills one.</remarks>
    /// <param name="text">A <c>CapsuleStrings</c> member taking three arguments.</param>
    /// <param name="arg0">The value of the text's first placeholder.</param>
    /// <param name="arg1">The value of the text's second placeholder.</param>
    /// <param name="arg2">The value of the text's third placeholder.</param>
    public string GetText<T0, T1, T2>(TextKey text, T0 arg0, T1 arg1, T2 arg2)
    {
        KeyedText keyed = TakeKeyedText();
        keyed.Set(text, arg0, arg1, arg2);

        return KeepAndDecode(keyed);
    }

    /// <summary>Returns the name of <paramref name="button"/> as a label given it shows it now.</summary>
    /// <remarks>The string keeps this name after the device, pad, layout or language changes.</remarks>
    /// <param name="button">The button to name, or one of the enums that converts to one.</param>
    public string GetText(InputButton button)
    {
        KeyedText keyed = TakeKeyedText();
        keyed.SetBare(button);

        return KeepAndDecode(keyed);
    }

    /// <summary>Returns the name of the button <paramref name="action"/> shows now, as a label given it shows it.</summary>
    /// <remarks>The string keeps this name after the device, pad, layout, bindings or language change.</remarks>
    /// <param name="action">The action whose button is named.</param>
    public string GetText(InputAction action)
    {
        KeyedText keyed = TakeKeyedText();
        keyed.SetBare(action);

        return KeepAndDecode(keyed);
    }

    // Opens a step: the clock reads the step's tick, and a language request made since the last one
    // applies from here.
    internal void BeginStep(in StepContext context)
    {
        if (Development.IsSupported && context.StepSeconds != StepSeconds)
        {
            throw new InvalidOperationException(
                $"A run built at {1.0 / StepSeconds:0.###} steps per second was stepped by {context.StepSeconds} seconds. Step it by Run.StepSeconds.");
        }

        Tick = context.Tick;
        _stepped = true;
        if (_languagePending)
        {
            _languagePending = false;
            ApplyLanguage();
        }
    }

    // Closes a step that completed: between steps the clock reads the count of steps run.
    internal void EndStep() => Tick++;

    // The game scene, or null for a run without one.
    internal Scene? GameSceneOrNull => _game;

    // Runs the game scene's step and its entities' steps, once the step has opened and before the current
    // scene's. The current scene reads what they set this step.
    internal void BeginGameStep(in StepContext context)
    {
        if (_game is not { } game || game.IsStopped)
        {
            return;
        }

        game.BeginStep();
        game.RunStep(in context);
        game.StepEntities(in context);
    }

    // Runs the game scene's late steps once the current scene's step has ended. They read what that scene
    // settled this step. The game scene holds no collider and has no contacts to settle.
    internal void EndGameStep(in StepContext context)
    {
        if (_game is not { } game || game.IsStopped)
        {
            return;
        }

        game.LateStepEntities(in context);
        game.RunLateStep(in context);
        game.EndStep();
        _gameViewStale = true;
    }

    // Refuses to open a scene of the game scene's type, which lasts the whole run beside every scene.
    internal void RefuseGameSceneType(Scene scene)
    {
        if (_game is { } game && game.GetType() == scene.GetType())
        {
            throw new InvalidOperationException(
                $"{scene.GetType().Name} is this run's game scene, which lasts the whole run. Open another scene, and reach the game scene through Run.GameScene.");
        }
    }

    // Stops the game scene once, after the run's last scene has stopped, whether the run ended or crashed.
    internal void EndGame() => _game?.Stop();

    // What the game scene draws over the current scene's screen layer, built on the first read after each
    // step, or null for a run without one.
    internal FrameView? GameView
    {
        get
        {
            if (_game is not { } game || _gameView is null)
            {
                return null;
            }

            if (_gameViewStale && !game.IsStopped)
            {
                game.Drawing.DrawFrame(_gameView);
                _gameViewStale = false;
                if (!_gameView.Sprites.IsEmpty || !_gameView.Polygons.IsEmpty || !_gameView.Lines.IsEmpty
                    || !_gameView.Lights.IsEmpty || !_gameView.LightPolygons.IsEmpty)
                {
                    throw new InvalidOperationException(
                        $"The game scene {game.GetType().Name} drew in the world, which belongs to the current scene. Draw from a ScreenEntity tree that does not sort with the world, or add the entity to the scene it belongs to.");
                }
            }

            return _gameView;
        }
    }

    internal bool TryTakeTransition(out SceneTransition transition)
    {
        bool pending = _transition.HasValue;
        transition = _transition.GetValueOrDefault();
        _transition = null;
        return pending;
    }

    internal bool TryTakePrefetch(out SceneTransition target)
    {
        bool pending = _prefetch.HasValue;
        target = _prefetch.GetValueOrDefault();
        _prefetch = null;
        return pending;
    }

    internal bool TryTakeFrameCapture(out string path)
    {
        path = FrameCaptureRequested ?? "";
        FrameCaptureRequested = null;
        return path.Length > 0;
    }

    // The non-generic entry point the public request methods share. The host's debug overlay uses
    // it to request a registered scene in whichever form the registry composes it from.
    internal bool TryRequest(in SceneTransition transition)
    {
        if (StoppingReplaced)
        {
            return false;
        }

        ThrowIfExitRequested();
        if (_transition is not null)
        {
            return false;
        }

        _transition = transition;
        return true;
    }

    // A later prefetch in the same step replaces an earlier one, as the host would.
    private void Prefetch(in SceneTransition target)
    {
        if (!StoppingReplaced)
        {
            ThrowIfExitRequested();
            _prefetch = target;
        }
    }

    // Takes the kept KeyedText out of the run for one call. A GetText that an argument's formatting makes
    // during the call finds none and builds its own, which leaves the outer call's key and arguments intact.
    private KeyedText TakeKeyedText()
    {
        KeyedText keyed = _keyedText ?? new KeyedText();
        _keyedText = null;

        return keyed;
    }

    // Keeps keyed for the next call, decodes it in the active language into the kept buffer, and copies it
    // out as the one allocation. Decoding formats no argument, and no other call reaches the buffer before the copy.
    private string KeepAndDecode(KeyedText keyed)
    {
        _keyedText = keyed;
        int length = keyed.Decode(ActiveLanguage, InputState, Strings, font: null, ref _textBuffer);

        return new string(_textBuffer, 0, length);
    }

    private void ApplyLanguage()
    {
        ActiveLanguage = Language;
        Casing = CasingOf(Language);
        LanguageVersion++;
    }

    private TextInfo CasingOf(string? language)
    {
        if (language is null)
        {
            return TextCasing.RulesFor(null);
        }

        _casings ??= new(StringComparer.Ordinal);
        if (!_casings.TryGetValue(language, out TextInfo? rules))
        {
            rules = TextCasing.RulesFor(language);
            _casings.Add(language, rules);
        }

        return rules;
    }

    private void ThrowIfExitRequested()
    {
        if (ExitRequested)
        {
            throw new InvalidOperationException("This run has already requested exit. Make no further requests on it.");
        }
    }
}
