using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using Capsule.Diagnostics;
using Capsule.Input;
using Capsule.Localization;
using Capsule.Persistence;
using Capsule.Runtime.DevTools.Recordings;
using Capsule.Runtime.Persistence;
using Capsule.Runtime.Scenes;
using Capsule.Scenes;

namespace Capsule.Runtime;

public sealed partial class EngineBuilder
{
    private const string RunAndStopFailed = "Running the game and then stopping its scenes both failed.";

    /// <summary>
    /// Runs <typeparamref name="TScene"/> from <paramref name="driver"/> with no window, graphics
    /// device or textures, until the driver reports it is finished or the game requests exit.
    /// </summary>
    /// <remarks>
    /// Every setting except the window's applies. <paramref name="driver"/> replaces any driver
    /// <see cref="WithInputDriver"/> set, and <c>--scene</c> and <c>--payload</c> are ignored. A
    /// headless run writes no crash log and lets an escaping exception reach the caller. It persists
    /// nothing unless <see cref="WithSaveDirectory"/> or <see cref="WithSaveStorage"/> named a medium.
    /// It steps as fast as the driver allows, or in real-time frames under
    /// <see cref="WithFrameDiagnostics"/>, which run back to back, one step each and two at a scene change, when the command line
    /// gave <c>--uncapped</c>.
    /// </remarks>
    /// <typeparam name="TScene">A scene this builder's registry holds.</typeparam>
    /// <param name="driver">The run's input, one snapshot per fixed step.</param>
    /// <param name="payload">The opening scene's payload, as <see cref="RunScene{TScene}(IScenePayload?)"/> takes it.</param>
    /// <exception cref="InvalidOperationException">The registry holds no such class.</exception>
    /// <exception cref="SceneDocumentFormatException">The scene document file is malformed.</exception>
    /// <exception cref="SpawnException">A placement's type key is claimed by no entity.</exception>
    public HeadlessRunResult RunHeadless<TScene>(IInputDriver driver, IScenePayload? payload = null)
        where TScene : Scene
        => RunHeadless(SceneTransition.ToScene(typeof(TScene), payload), driver, recording: null);

    /// <summary>
    /// Runs the scene the named document backs from <paramref name="driver"/>, as
    /// <see cref="RunHeadless{TScene}(IInputDriver, IScenePayload?)"/> runs a class.
    /// </summary>
    /// <remarks>
    /// It boots <paramref name="scene"/> with <paramref name="payload"/> and ignores <c>--scene</c>
    /// and <c>--payload</c>.
    /// </remarks>
    /// <param name="scene">The document's key, a <c>CapsuleAssets.Scenes</c> member.</param>
    /// <param name="driver">The run's input, one snapshot per fixed step.</param>
    /// <param name="payload">The opening scene's payload, as <see cref="RunScene(SceneKey, IScenePayload?)"/> takes it.</param>
    /// <exception cref="SceneDocumentFormatException">The scene document file is malformed.</exception>
    /// <exception cref="SpawnException">A placement's type key is claimed by no entity.</exception>
    public HeadlessRunResult RunHeadless(SceneKey scene, IInputDriver driver, IScenePayload? payload = null) =>
        RunHeadless(SceneTransition.ToName(scene.Required(nameof(scene)), payload), driver, recording: null);

    /// <summary>
    /// Replays <paramref name="recording"/> with no window, as <see cref="RunHeadless{TScene}(IInputDriver, IScenePayload?)"/>
    /// runs a driver, and reports whether the run diverged from it.
    /// </summary>
    /// <remarks>
    /// The recording supplies the opening scene and payload, the seed, the language and the saves restored
    /// at boot, and the shell's other settings apply. Restored saves are kept in memory and persist
    /// nowhere. The whole recording plays whether or not the run diverges, unless the game exits first,
    /// which ends the run there and is itself a divergence.
    /// </remarks>
    /// <example>
    /// <code>
    /// HeadlessRunResult result = builder.RunHeadless(Recording.Load(path));
    /// Assert.Null(result.DivergedAt);
    /// </code>
    /// </example>
    /// <param name="recording">The run to replay.</param>
    /// <param name="watch">Runs after every step with the scene and the tick that step ran at.</param>
    /// <exception cref="InvalidOperationException">
    /// The shell's canvas, render resolution or fixed step differs from the recording's, the recording
    /// opens a scene or payload this game does not register, or <see cref="Development.IsSupported"/> is
    /// false.
    /// </exception>
    public HeadlessRunResult RunHeadless(Recording recording, Action<Scene, long>? watch = null)
    {
        ArgumentNullException.ThrowIfNull(recording);

        if (!Development.IsSupported)
        {
            throw new InvalidOperationException(Recording.ShippingRefusal);
        }

        if (ReplayRefusal(recording, out SceneTransition opening) is { } refusal)
        {
            throw new InvalidOperationException(refusal);
        }

        return RunHeadless(in opening, driver: null, recording, watch);
    }

    /// <summary>
    /// Opens the window and runs <typeparamref name="TScene"/> until game code requests exit,
    /// composing it from the document that backs it when one does. Returns 0 as the process's exit
    /// code, or 1 when a <c>--replay</c> run under <c>--headless</c> diverged.
    /// </summary>
    /// <typeparam name="TScene">A scene this builder's registry holds.</typeparam>
    /// <param name="payload">
    /// The opening scene's <see cref="IScenePayload"/>. It reaches the scene as its <c>EntryPayload</c>,
    /// like a payload given to <see cref="global::Capsule.Run.RequestScene{TScene}(IScenePayload?)"/>.
    /// </param>
    /// <exception cref="InvalidOperationException">The registry holds no such class.</exception>
    /// <exception cref="SceneDocumentFormatException">The scene document file is malformed.</exception>
    /// <exception cref="SpawnException">A placement's type key is claimed by no entity.</exception>
    /// <exception cref="CommandLineException">
    /// <c>--headless</c> was applied and no driver was set, <c>--frames</c>, <c>--trace</c> or
    /// <c>--capture</c> could not write or draw, or one of the last two halted the run at its ceiling.
    /// </exception>
    public int RunScene<TScene>(IScenePayload? payload = null)
        where TScene : Scene
        => RunWindowed(SceneTransition.ToScene(typeof(TScene), payload));

    /// <summary>
    /// Opens the window and runs the scene the named document backs, or a plain <see cref="Scene"/>
    /// composed from it when no class claims it. A restart reuses the parsed document instead of
    /// reading the file again.
    /// </summary>
    /// <param name="scene">The document's key, a <c>CapsuleAssets.Scenes</c> member.</param>
    /// <param name="payload">The opening scene's payload, as <see cref="RunScene{TScene}(IScenePayload?)"/> takes it.</param>
    /// <exception cref="SceneDocumentFormatException">The scene document file is malformed.</exception>
    /// <exception cref="SpawnException">A placement's type key is claimed by no entity.</exception>
    /// <exception cref="CommandLineException">
    /// <c>--headless</c> was applied and no driver was set, <c>--frames</c>, <c>--trace</c> or
    /// <c>--capture</c> could not write or draw, or one of the last two halted the run at its ceiling.
    /// </exception>
    public int RunScene(SceneKey scene, IScenePayload? payload = null) =>
        RunWindowed(SceneTransition.ToName(scene.Required(nameof(scene)), payload));

    // Opens the window, or plays the driver with no window under --headless, and runs until the game
    // requests exit. Under --replay the recording supplies the opening, and a headless replay's exit code
    // says whether it diverged.
    private int RunWindowed(in SceneTransition target)
    {
        // The switch's check lets a trimmed publish drop the replay and its decoder.
        if (Development.IsSupported && _commandLineReplay is { } recording)
        {
            return RunCommandLineReplay(recording);
        }

        SceneTransition opening = Opening(in target);
        if (_commandLine.Headless)
        {
            // Checked here, not by WithCommandLine. A WithInputDriver call after it supplies the driver.
            if (Driver is not { } driver)
            {
                throw CommandLine.Refuse(_gameName, "--headless has nobody to play the game. Name an input driver with --driver or WithInputDriver.");
            }

            // The switch's check lets a trimmed publish drop the trace and the capture.
            using RunTrace? trace = Development.IsSupported ? OpenTrace() : null;
            using RunCapture? capture = Development.IsSupported ? OpenCapture() : null;
            RunHeadless(in opening, driver, recording: null, watch: null, trace, capture);

            return 0;
        }

        RunHost(in opening, replayed: null);

        return 0;
    }

    // Builds the scenes a windowed run hosts, from replayed's boot state when given, and hands them to run
    // with the run's end. Everything from here on reaches the crash log and the run's recording, the first
    // scene's composition included. The exception is rethrown to preserve the exit code and the debugger break.
    internal void RunRecorded(in SceneTransition opening, Recording? replayed, Action<SceneHost, Recorder?, Replay?, Action> run)
    {
        Recorder? recorder = null;
        SceneHost? scenes = null;
        Replay? replay = null;
        string openingKey = Scenes.KeyOf(in opening);
        try
        {
            // Installed before composing, because a scene's OnStart logs while the host is built.
            InstallLogging();

            // Read only when no replay supplies the boot state.
            bool played = Driver is null;
            ulong seed = replayed?.Header.Seed ?? RunSeed(played);
            Log.Info($"random seed {seed.ToString(CultureInfo.InvariantCulture)}");

            string[]? languages = replayed is null ? PreferredLanguages(played) : replayed.Header.PreferredLanguages;
            string? language = replayed is null ? _commandLineLanguage : replayed.Header.LanguageOverride;
            ISaveStorage storage = !Development.IsSupported || replayed is null
                ? NamedSaveStorage() ?? Platform.OpenSaveStorage(_localFolderName)
                : new RecordedSaveStorage(replayed.Header.Saves);

            // Before the host is built, which runs the game's startup. A crash inside it still saves the
            // boot state, and the shell settings are read before the game scene's start can change them.
            recorder = replayed is not null || RecordsPayload(in opening) ? NewRecorder(in opening, seed, languages, language) : null;
            using SceneHost host = CreateHost(in opening, storage, seed, languages, language, recorder);
            scenes = host;
            try
            {
                replay = Development.IsSupported && replayed is not null ? new Replay(replayed, host, Scenes, recorder, holdsAtEnd: true) : null;
                run(host, recorder, replay, End);
                End();
            }
            catch (Exception failure)
            {
                // Disposed here, where a stop that throws too joins the failure that ended the run and never replaces it.
                Failure.CleanUp(failure, host.Dispose, RunAndStopFailed);
                throw;
            }

            // The window host runs this before its window closes, after which the operating system may end the
            // process, and it runs again here, where it does nothing more. The recording is saved first: its final
            // checksum covers the run as its last step left it, which the scene's stop and the game scene's stop
            // would change. An end that throws then reaches the crash log and saves no second recording.
            void End()
            {
                SaveRecent(recorder, replay, host.SceneKey, crashed: false);
                recorder = null;
                host.EndAndPersist();
            }
        }
        catch (Exception exception) when (_writesCrashLog || recorder is not null)
        {
            SaveRecent(recorder, replay, scenes?.SceneKey ?? openingKey, crashed: true);
            if (_writesCrashLog)
            {
                Platform.ReportCrash(_gameName, _localFolderName, exception);
            }

            throw;
        }
    }

    // The scene the run opens: what --scene named, else the call's own, with the payload --payload
    // named, else the call's own.
    private SceneTransition Opening(in SceneTransition target)
    {
        IScenePayload? payload = _commandLinePayload ?? target.Payload;

        return _commandLineDocument is { } document ? SceneTransition.ToName(document, payload)
            : _commandLineScene is { } scene ? SceneTransition.ToScene(scene, payload)
            : target.WithPayload(payload);
    }

    // Runs opening, or replays replayed from it, in a window until the scenes request exit or the window closes.
    private void RunHost(in SceneTransition opening, Recording? replayed)
    {
        InstallLogging();

        // Opened outside the recorded run, which would report a path --frames cannot write as a crash. Declared
        // first so the host is disposed before it, with its last frame already written.
        using FrameDiagnostics? diagnostics = OpenFrameDiagnostics();
        RunRecorded(in opening, replayed, (scenes, recorder, replay, end) =>
        {
            WindowHost window = new(this, scenes, diagnostics, end, recorder, replay);
            using TickStamp stamp = StampTicks(() => window.SimulationTick);

            window.Run();
        });
    }

    // Builds the headless host and plays driver, or replays recording over its boot state, until the input
    // runs out or the game requests exit. A driven run has no medium unless one was named, which keeps a
    // developer's local folder out of it. A replay's saves are kept in memory and persist nowhere.
    private HeadlessRunResult RunHeadless(
        in SceneTransition opening,
        IInputDriver? driver,
        Recording? recording,
        Action<Scene, long>? watch = null,
        RunTrace? trace = null,
        RunCapture? capture = null)
    {
        if (recording is null)
        {
            ArgumentNullException.ThrowIfNull(driver);
        }

        InstallLogging();

        // Declared first so the host is disposed before it, with its last frame already written.
        using FrameDiagnostics? diagnostics = OpenFrameDiagnostics();

        // The switch's check lets a trimmed publish drop the replay.
        RecordingHeader? header = Development.IsSupported ? recording?.Header : null;
        using SceneHost scenes = !Development.IsSupported || header is null
            ? CreateHost(opening, NamedSaveStorage(), RunSeed(played: false), preferredLanguages: null, _commandLineLanguage)
            : CreateHost(opening, new RecordedSaveStorage(header.Saves), header.Seed, header.PreferredLanguages, header.LanguageOverride);
        try
        {
            diagnostics?.Mark(FrameDiagnostics.Stage.HostConstructed);
            Replay? replay = header is null ? null : new Replay(recording!, scenes, Scenes, recorder: null, holdsAtEnd: false);
            if (replay is not null && trace is not null)
            {
                replay.Acted = (tick, subject, act) => trace.Act(tick + 1, subject, act);
            }

            HeadlessHost host = new(this, scenes, driver, replay, diagnostics, watch, trace, capture);
            using TickStamp stamp = StampTicks(() => host.SimulationTick);

            HeadlessRunResult result = host.Run();
            scenes.End();

            return Finished(result, trace, capture);
        }
        catch (Exception failure)
        {
            // Disposed here as RunRecorded disposes its host.
            Failure.CleanUp(failure, scenes.Dispose, RunAndStopFailed);
            throw;
        }
    }

    // The configured seed, else a fresh one for a run a person plays. A headless or driven run is a
    // test or a replay and starts from the default.
    internal ulong RunSeed(bool played)
    {
        if (_randomSeed is { } configured)
        {
            return configured;
        }

        if (!played)
        {
            return RandomSource.DefaultSeed;
        }

        Span<byte> entropy = stackalloc byte[sizeof(ulong)];
        RandomNumberGenerator.Fill(entropy);

        return BinaryPrimitives.ReadUInt64LittleEndian(entropy);
    }

    // preferredLanguages is what the platform reported, null for a run that asked for none, and language
    // is the --language override. recorder records the host from its first step and copies every document
    // the storage restores.
    internal SceneHost CreateHost(
        in SceneTransition opening,
        ISaveStorage? storage,
        ulong seed,
        string[]? preferredLanguages,
        string? language,
        Recorder? recorder = null)
    {
        SceneComposer composer = new(Scenes, Platform);
        SceneHost host = new(
            opening,
            composer.Resolve,
            new Run(new RandomSource(seed), StepHertz) { Canvas = Canvas, PixelPerfect = PixelPerfect, Input = Input, Display = Display, RenderResolution = RenderResolution, Strings = _strings },
            !Development.IsSupported || storage is null || recorder is null ? storage : new TeeSaveStorage(storage, recorder.Restored),
            RunStart(preferredLanguages, language),
            Scenes,
            composer);
        recorder?.Attach(host);

        return host;
    }

    // A played run is windowed with no driver, and the only kind that asks the platform for its languages,
    // in a game with string tables.
    private string[]? PreferredLanguages(bool played) =>
        played && _strings is not null ? [.. Platform.PreferredLanguages()] : null;

    // The starting language around the game scene's start. The player's is set before it, and a saved
    // choice it applies wins over it. --language is set after it and wins over both.
    private Action<Run>? RunStart(string[]? preferredLanguages, string? language)
    {
        Action<Run>? startGame = _createGame is { } create ? run => run.StartGame(create) : null;
        if (_strings is not { } strings)
        {
            return startGame;
        }

        return run =>
        {
            if (preferredLanguages is not null)
            {
                int matched = LanguageMatcher.Match(strings.Languages, preferredLanguages);
                run.Language = strings.Languages[matched < 0 ? strings.Fallback : matched];
            }

            startGame?.Invoke(run);

            if (language is not null)
            {
                run.Language = language;
            }

            if (preferredLanguages is not null)
            {
                string preferred = preferredLanguages.Length == 0 ? "none" : string.Join(", ", preferredLanguages);
                string shown = PseudoLanguage.Shows(run.Language) ? PseudoLanguage.Tag : strings.Languages[strings.Resolve(run.Language)];
                Log.Info($"language {shown} from preferred {preferred}");
            }
        };
    }

    // The medium the shell named, which wins over the platform's own.
    private ISaveStorage? NamedSaveStorage() =>
        _saveStorage ?? (_saveDirectory is { } directory ? new DirectorySaveStorage(directory) : null);

    // The switch's check lets a trimmed publish drop the capture and the process clock it reads. The
    // warning names the exit too, since an unattended run counting on it would never end.
    private FrameDiagnostics? OpenFrameDiagnostics()
    {
        if (_frameDiagnosticsPath is null)
        {
            return null;
        }

        if (!Development.IsSupported)
        {
            Log.Warning(
                _frameDiagnosticsExitAfterSeconds is { } seconds
                    ? FormattableString.Invariant($"frame diagnostics are off in a shipping build: nothing is written to {_frameDiagnosticsPath}, and the run does not exit after {seconds} s")
                    : $"frame diagnostics are off in a shipping build: nothing is written to {_frameDiagnosticsPath}");

            return null;
        }

        try
        {
            return new FrameDiagnostics(_frameDiagnosticsPath, _builderEntered, _frameDiagnosticsExitAfterSeconds, Timestamp);
        }
        catch (Exception failure) when (_frameDiagnosticsPath == _commandLine.FramesPath && failure is IOException or UnauthorizedAccessException)
        {
            throw CommandLine.Refuse(_gameName, $"--frames could not write '{_frameDiagnosticsPath}': {failure.Message}");
        }
    }

    // Prefixes console lines with tick until the stamp is disposed. The host owns the clock only while
    // it runs. A line written after the run, or by the next run's scene construction, has no clock.
    private TickStamp StampTicks(Func<long> tick)
    {
        _consoleSink?.Tick = tick;

        return new TickStamp(_consoleSink);
    }

    private void InstallLogging()
    {
        if (_loggingSilenced)
        {
            Log.UseSink(null);
            return;
        }

        Log.UseSink(_logSink ?? (_consoleSink ??= new ConsoleLogSink()));
    }

    private readonly struct TickStamp(ConsoleLogSink? sink) : IDisposable
    {
        public void Dispose() => sink?.Tick = null;
    }
}
