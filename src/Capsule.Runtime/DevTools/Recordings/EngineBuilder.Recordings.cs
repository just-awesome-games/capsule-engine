using System.Globalization;
using System.Numerics;
using Capsule.Diagnostics;
using Capsule.Runtime.DevTools.Recordings;
using Capsule.Runtime.Platform;
using Capsule.Scenes;

namespace Capsule.Runtime;

public sealed partial class EngineBuilder
{
    // --replay: the recording's opening in the window, or with none under --headless, whose exit code says
    // whether it diverged.
    private int RunCommandLineReplay(Recording recording)
    {
        if (ReplayRefusal(recording, out SceneTransition opening) is { } refusal)
        {
            throw CommandLine.Refuse(_gameName, refusal);
        }

        if (_commandLine.Headless)
        {
            using RunTrace? trace = OpenTrace();
            using RunCapture? capture = OpenCapture();

            return RunHeadless(in opening, driver: null, recording, watch: null, trace, capture).DivergedAt is null ? 0 : 1;
        }

        RunHost(in opening, recording);

        return 0;
    }

    // The ticks a --trace or --capture names, refused here when they pass the flag's ceiling before the run.
    // A recording knows its last tick, and an open range over a driver halts the run at the ceiling instead.
    private TickSelection Selected(string flag, TickRange[] ranges, int ceiling)
    {
        TickSelection ticks = new(flag, ranges, ceiling, _commandLine.Force);

        return ticks.Refusal(_commandLineReplay?.End.FinalTick) is { } refusal
            ? throw CommandLine.Refuse(_gameName, refusal)
            : ticks;
    }

    // The file --trace names, opened before the run so a path it cannot write is refused at once.
    private RunTrace? OpenTrace()
    {
        if (_commandLine.TracePath is not { } path)
        {
            return null;
        }

        try
        {
            return new RunTrace(path, _traceTicks!, _commandLine.TraceNames!);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            throw CommandLine.Refuse(_gameName, $"--trace could not write '{path}': {failure.Message}");
        }
    }

    // The directory --capture names and the device it draws on, opened before the run so a directory it
    // cannot write or a GPU that will not open is refused at once.
    private RunCapture? OpenCapture()
    {
        if (_commandLine.CapturePath is not { } directory)
        {
            return null;
        }

        try
        {
            return new RunCapture(this, directory, _captureTicks!);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            throw CommandLine.Refuse(_gameName, $"--capture could not write '{directory}': {failure.Message}");
        }
        catch (InvalidOperationException failure)
        {
            throw CommandLine.Refuse(_gameName, $"--capture could not open a GPU to draw on: {failure.Message}");
        }
    }

    // A run that exits ends on the tick before its exiting step. A run a trace or a capture halted is refused
    // once both have finished, keeping what they wrote.
    private HeadlessRunResult Finished(HeadlessRunResult result, RunTrace? trace, RunCapture? capture)
    {
        if (!Development.IsSupported)
        {
            return result;
        }

        long finalTick = result.ExitRequested ? result.Steps - 1 : result.Steps;
        trace?.Finish(finalTick);
        capture?.Finish(finalTick);
        if (trace?.Ticks.HaltedAt is not null)
        {
            throw CommandLine.Refuse(_gameName, trace.Ticks.HaltMessage($"'{_commandLine.TracePath}'"));
        }

        if (capture?.Ticks.HaltedAt is not null)
        {
            throw CommandLine.Refuse(_gameName, capture.Ticks.HaltMessage($"'{_commandLine.CapturePath}'"));
        }

        return result;
    }

    // Why the recording cannot replay under this shell, or null with the opening it replays. The shell's
    // settings the simulation reads must match, and the opening must be registered here.
    private string? ReplayRefusal(Recording recording, out SceneTransition opening)
    {
        opening = default;
        RecordingHeader header = recording.Header;
        if (Mismatch("fixed step", Hertz(header.StepSeconds), Hertz(1.0 / StepHertz)) is { } step)
        {
            return step;
        }

        if (Mismatch("canvas", Size(header.Canvas), Size(Canvas)) is { } canvas)
        {
            return canvas;
        }

        if (Mismatch("render resolution", Declared(header.RenderResolution), Declared(RenderResolution)) is { } resolution)
        {
            return resolution;
        }

        if (!Scenes.TryResolveName(header.Scene, out Type? sceneType, out string? document)
            || (header.OpensDocument ? document is null : sceneType is null))
        {
            return $"the recording opens scene '{header.Scene}', which this game does not register. Replay it with the build that recorded it.";
        }

        IScenePayload? payload = null;
        if (header.Payload is { } named && !_payloads.TryCreate(named, out payload))
        {
            return $"the recording opens {header.Scene} with a {named} payload, which is not a registered payload class. "
                + $"Give {named} a public parameterless constructor, which registers it as --payload needs, then record the run again.";
        }

        opening = header.OpensDocument ? SceneTransition.ToName(document!, payload) : SceneTransition.ToScene(sceneType!, payload);

        return null;

        static string Hertz(double seconds) => (1 / seconds).ToString("0.###", CultureInfo.InvariantCulture) + " Hz";

        static string Size(Vector2 size) => string.Create(CultureInfo.InvariantCulture, $"{size.X}x{size.Y}");

        static string Declared((int Width, int Height)? size) =>
            size is { } declared ? string.Create(CultureInfo.InvariantCulture, $"{declared.Width}x{declared.Height}") : "none";

        static string? Mismatch(string setting, string recorded, string configured) =>
            recorded == configured ? null
                : $"the recording was made with a {setting} of {recorded} and this shell configures {configured}. "
                    + $"Configure the shell's {setting} as the recording's was, or record the run again.";
    }

    // Saves the run into Recent and logs where, named for sceneKey: its scene's, or its opening's when it crashed
    // before its host was built. A replay never handed over to live input is the recording it replayed,
    // which is saved already. A failed write masks neither the run's end nor its crash.
    private void SaveRecent(Recorder? recorder, Replay? replay, string sceneKey, bool crashed)
    {
        if (!Development.IsSupported || recorder is null || replay is { HandedOver: false })
        {
            return;
        }

        if (RecordingFiles.SaveRecent(recorder, RecordingsDirectory(), sceneKey, crashed) is { } path)
        {
            string ticks = recorder.Ticks.ToString(CultureInfo.InvariantCulture);
            if (crashed)
            {
                Log.Error($"the crashed run's recording of {ticks} ticks is at {path}");
            }
            else
            {
                Log.Info($"Saved {ticks} ticks to {path}");
            }
        }
    }

    // Where the overlay saves recordings, and whose Recent holds the automatic ones.
    internal string RecordingsDirectory() =>
        _commandLine.RecordingsPath ?? Path.Combine(LocalFolder.Resolve(_localFolderName), RecordingFiles.DirectoryName);

    // Whether a recording of a run opening on opening can reproduce its payload. It holds the payload's class name
    // alone, and a replay builds a new one. One whose values differ would replay another run, and is not recorded.
    private bool RecordsPayload(in SceneTransition opening)
    {
        if (!Development.IsSupported || !_records || opening.Payload is not { } payload || ReferenceEquals(payload, _commandLinePayload))
        {
            return true;
        }

        string name = payload.GetType().Name;
        string differs = $"does not equal a new {name}";
        try
        {
            if (_payloads.TryCreate(name, out IScenePayload? replayed) && payload.Equals(replayed))
            {
                return true;
            }
        }
        catch (Exception failure)
        {
            // The game's own constructor or equality. The run needs neither, and goes on without a recording.
            differs = $"could not be compared with a new {name} ({failure.Message})";
        }

        Log.Warning(
            $"this run is not recorded: it opens {Scenes.KeyOf(in opening)} with a {name} payload that {differs}, and a recording holds no payload's values. "
            + $"To record it, open the scene with a default {name}, declared as a record with a public parameterless constructor, or name it with --payload.");

        return false;
    }

    // The recorder of a windowed run, with its boot state and the shell's settings as they stand before
    // the game's startup runs, or null when the shell turned recording off.
    internal Recorder? NewRecorder(in SceneTransition opening, ulong seed, string[]? languages, string? language)
    {
        if (!Development.IsSupported || !_records)
        {
            return null;
        }

        RecordingHeader boot = new()
        {
            GameVersion = BuildIdentity.Version(System.Reflection.Assembly.GetEntryAssembly()),
            CapsuleVersion = BuildIdentity.Version(typeof(EngineBuilder).Assembly),
            Seed = seed,
            StepSeconds = 1.0 / StepHertz,
            Canvas = Canvas,
            RenderResolution = RenderResolution,
            OpensDocument = opening.Kind == SceneTransitionKind.Named,
            Scene = opening.Kind == SceneTransitionKind.Named ? opening.DocumentName! : opening.SceneType!.Name,
            Payload = opening.Payload?.GetType().Name,
            PreferredLanguages = languages,
            LanguageOverride = language,
        };

        return new Recorder(boot);
    }
}
