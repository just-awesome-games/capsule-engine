using Capsule.Assets;
using Capsule.Audio;
using Capsule.Diagnostics;
using Capsule.Runtime.Assets;

namespace Capsule.Runtime.Audio;

// The clips owned by the current scene, preloaded where declared. A resident clip is held decoded and
// one the scene did not declare loads on its first play. A streamed clip is held as its loaded file,
// which every play of it decodes from on the streaming worker. One the scene did not declare loads on
// that worker for each play, which keeps reading its file off the game thread.
//
// A voice outlives the scene that started it, because the mixer is the run's and not the scene's. It
// holds its own reference to what it plays. A scene releasing a clip only drops the store's.
internal sealed class SoundStore : IDisposable
{
    private readonly SceneAssetStore<AudioClip, PcmAudio> _resident;
    private readonly SceneAssetStore<AudioClip, StreamedClip> _streamed;
    private readonly Func<AudioClip, IPcmSource> _openUndeclared;

    // The undeclared streamed clips this scene has said so for, which keeps a looping track from
    // saying it on every play.
    private readonly HashSet<AudioClip> _undeclared = [];

    // read decodes a resident clip whole and load loads a streamed one, on the thread pool for a preload.
    // Each throws for a missing or malformed file, which is a build fault and not a device one.
    internal SoundStore(Func<AudioClip, PcmAudio> read, Func<AudioClip, StreamedClip> load)
    {
        _resident = new(clip => new PendingClip<PcmAudio>(read(clip)), long.MaxValue);
        _streamed = new(clip => new PendingClip<StreamedClip>(load(clip)), long.MaxValue);
        _openUndeclared = clip => load(clip).Open(clip);
    }

    // Missing preloads are loaded before the prior scene's sounds are released.
    internal void ChangeScene(AssetCollection preloads)
    {
        _undeclared.Clear();
        _resident.ChangeScene(Of(preloads, streamed: false), () => _streamed.ChangeScene(Of(preloads, streamed: true)));
    }

    // Starts loading the clips the coming ChangeScene waits on.
    internal void Begin(AssetCollection preloads)
    {
        _resident.Begin(Of(preloads, streamed: false));
        _streamed.Begin(Of(preloads, streamed: true));
    }

    internal void Prefetch(AssetCollection preloads)
    {
        _resident.Prefetch(Of(preloads, streamed: false));
        _streamed.Prefetch(Of(preloads, streamed: true));
    }

    internal void Pump()
    {
        _resident.Pump();
        _streamed.Pump();
    }

    // A resident clip's samples, loaded on first use when the scene did not preload the clip.
    internal PcmAudio Get(in AudioClip clip)
    {
        if (_resident.TryGet(clip, out PcmAudio? samples))
        {
            return samples;
        }

        samples = _resident.Load(clip);
        Log.Info($"'{clip.Name}' loaded on first play. Declare it to preload it");

        return samples;
    }

    // What a play of a streamed clip opens its source with, on the streaming worker.
    internal Func<AudioClip, IPcmSource> Opener(in AudioClip clip)
    {
        if (_streamed.TryGet(clip, out StreamedClip? loaded))
        {
            return loaded.Open;
        }

        if (_undeclared.Add(clip))
        {
            Log.Info($"'{clip.Name}' streams without a preload and loads its file on every play. Declare it to load it with the scene");
        }

        return _openUndeclared;
    }

    public void Dispose()
    {
        _resident.Dispose();
        _streamed.Dispose();
    }

    private static List<AudioClip> Of(AssetCollection preloads, bool streamed)
    {
        List<AudioClip> clips = [];
        foreach (AudioClip clip in preloads.Clips)
        {
            if (clip.IsStreamed == streamed)
            {
                clips.Add(clip);
            }
        }

        return clips;
    }

    private sealed class PendingClip<TAsset>(TAsset asset) : IPendingAsset<TAsset>
    {
        public bool Advance(ref long budget) => true;

        public TAsset Finish() => asset;

        public void Discard()
        {
        }
    }
}

// A streamed clip loaded for its scene: what each play of it opens its own source with, on the
// streaming worker. Disposing it frees nothing. A play still decoding the clip holds it, and the
// collector frees it once no play and no scene does.
internal sealed class StreamedClip(Func<AudioClip, IPcmSource> open) : IDisposable
{
    internal Func<AudioClip, IPcmSource> Open { get; } = open;

    public void Dispose()
    {
    }
}
