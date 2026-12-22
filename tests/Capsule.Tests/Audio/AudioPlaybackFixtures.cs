using System.Numerics;
using Capsule.Assets;
using Capsule.Audio;
using Capsule.Runtime.Audio;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Audio;

internal static class AudioPlaybackFixtures
{
    // The rate every resident clip the fixture loads is decoded at.
    internal const int ResidentRate = 8000;

    internal static readonly AudioClip Step = new("step", ".wav", 0.5);

    internal static readonly AudioClip Music = new("music", ".ogg", 90.0);

    internal static readonly AudioClip Theme = new("theme", ".wav", 8.0, new AudioLoopRegion(2.0, 8.0));

    internal static Voice Slot(int slot, int generation) => Voice.Of(slot, generation);

    internal static AudioCommand Command(
        AudioCommandKind kind,
        Voice voice,
        AudioClip clip = default,
        float gain = 1f,
        float pitch = 1f,
        float pan = 0f,
        bool loop = false,
        double startSeconds = 0.0,
        int bus = 0) => new(kind, voice, clip, bus, gain, pitch, pan, loop, startSeconds);

    // A mixer and the two rings it talks through, with nothing on the other end. A test posts what the
    // game thread would and reads what the mixer reports.
    internal static (VoiceMixer Mixer, AudioRing<MixCommand> Commands, AudioRing<VoiceEnded> Ended) Mixer()
    {
        AudioRing<MixCommand> commands = new(AudioPlayer.CommandCapacity);
        AudioRing<VoiceEnded> ended = new(AudioPlayer.EndedCapacity);

        return (new VoiceMixer(commands, ended), commands, ended);
    }

    // A mixer with one bus, index 1, under the master.
    internal static (VoiceMixer Mixer, AudioRing<MixCommand> Commands, AudioRing<VoiceEnded> Ended) OnBus(out MixBus bus)
    {
        (VoiceMixer Mixer, AudioRing<MixCommand> Commands, AudioRing<VoiceEnded> Ended) mix = Mixer();
        bus = new MixBus();
        mix.Commands.TryWrite(new MixCommand(Command(AudioCommandKind.RegisterBus, Voice.None, bus: 1)) { Buses = [bus] });

        return mix;
    }

    // A bus's gain or effects as the game thread raises them, to the bus at index bus.
    internal static AudioCommand BusCommand(AudioCommandKind kind, int bus, float gain, EffectLevels effects) =>
        new(kind, Voice.None, default, bus, gain, 0f, 0f, false, 0.0, effects);

    // A resident play of samples on slot 0 at generation 1, looping over the whole clip unless a region
    // is named in frames.
    internal static MixCommand Play(PcmAudio samples, float pitch = 1f, bool loop = false, long loopStart = 0, long loopEnd = -1, long startFrame = 0, int bus = 0, int slot = 0, float gain = 1f, float pan = 0f, int generation = 1)
    {
        double rate = samples.SampleRate;
        AudioLoopRegion region = new(loopStart / rate, (loopEnd < 0 ? samples.Frames : loopEnd) / rate);
        AudioClip clip = new("clip", ".wav", samples.Frames / rate, loop ? region : AudioLoopRegion.None);

        return new MixCommand(Command(AudioCommandKind.Play, Slot(slot, generation), clip, gain, pitch, pan, loop, startFrame / rate, bus)) { Samples = samples };
    }

    // A play of stream, whose worker already has its clip, start and loop.
    internal static MixCommand Play(AudioStream stream, int slot = 0, float gain = 1f, float pitch = 1f, float pan = 0f) =>
        new(Command(AudioCommandKind.Play, Slot(slot, 1), gain: gain, pitch: pitch, pan: pan)) { Stream = stream };

    // A stereo clip at the output's rate holding one value throughout.
    internal static PcmAudio Level(short value)
    {
        short[] level = new short[2 * 4096];
        Array.Fill(level, value);

        return new PcmAudio(level, 2, VoiceMixer.SampleRate);
    }

    // Interleaved 16-bit samples no two neighbours of which repeat, from seed.
    internal static short[] Noise(int samples, int seed)
    {
        Random random = new(seed);
        short[] noise = new short[samples];
        for (int i = 0; i < noise.Length; i++)
        {
            noise[i] = (short)random.Next(short.MinValue, short.MaxValue);
        }

        return noise;
    }

    // A run of one entity at position carrying source, under a camera, the listener, on the origin.
    internal static SimulationHost Hosting(AudioSource source, Vector2 position = default, Run? run = null)
    {
        SceneFixtures.HookScene scene = new(SceneFixtures.Opens(Vector2.Zero));
        scene.Add(new SceneFixtures.Holder(position, source));

        return new SimulationHost(scene, run);
    }

    internal sealed class StartupScene : Scene
    {
        protected override void OnStart()
        {
            Speaker speaker = new();
            speaker.Add(new AudioSource(Step) { AutoPlay = true, Loop = true });
            Add(speaker);
        }
    }

    internal sealed class Speaker() : Entity(Vector2.Zero);

    // The game thread's side with no mixer behind it. What the player posts is read off its ring, and
    // a test reports a voice ended as the mix thread would.
    internal sealed class Fixture : IDisposable
    {
        private readonly List<MixCommand> _posted = [];

        // The resident clips decoded and the streamed clips opened, in order.
        internal List<AudioClip> Loaded { get; } = [];

        internal List<AudioClip> Opened { get; } = [];

        internal AudioStreamer Streamer { get; } = new();

        internal AudioRing<MixCommand> Commands { get; } = new(AudioPlayer.CommandCapacity);

        internal AudioRing<VoiceEnded> Ended { get; } = new(AudioPlayer.EndedCapacity);

        internal SoundStore Store { get; }

        internal AudioPlayer Player { get; }

        internal Fixture()
        {
            Store = new SoundStore(Read, clip => new StreamedClip(Open));
            Player = new AudioPlayer(Store, Streamer, Commands, Ended);
        }

        // Every command the player has posted so far, in order.
        internal List<MixCommand> Posted
        {
            get
            {
                while (Commands.TryRead(out MixCommand command))
                {
                    _posted.Add(command);
                }

                return _posted;
            }
        }

        internal void Preload(params AudioClip[] clips)
        {
            AssetCollection preloads = new();
            foreach (AudioClip clip in clips)
            {
                preloads.Add(clip);
            }

            Store.ChangeScene(preloads);
        }

        internal void Apply(params AudioCommand[] commands) => Player.Apply(commands);

        // Reports the voice ended as the mix thread does, and lets the player retire it.
        internal void End(in MixCommand play)
        {
            Assert.True(Ended.TryWrite(new VoiceEnded(play.Command.Voice, play.Stream)));
            Player.Update();
        }

        public void Dispose()
        {
            Store.Dispose();
            Streamer.Dispose();
        }

        // A second of silence at ResidentRate, mono. Called on the thread pool for a preload.
        private PcmAudio Read(AudioClip clip)
        {
            lock (Loaded)
            {
                Loaded.Add(clip);
            }

            return new PcmAudio(new short[(int)(clip.DurationSeconds * ResidentRate)], 1, ResidentRate);
        }

        // Called on the streaming worker.
        private SampleSource Open(AudioClip clip)
        {
            lock (Opened)
            {
                Opened.Add(clip);
            }

            return new SampleSource(new float[ResidentRate], 1, ResidentRate);
        }
    }

    // A decoder over samples already in memory, interleaved at channels, for the streamed path with no
    // file. It can be read again after a seek, which lets one source serve every replay.
    internal sealed class SampleSource(float[] samples, int channels, int sampleRate) : IPcmSource
    {
        private int _offset;

        public int Channels => channels;

        public int SampleRate => sampleRate;

        public void SeekTo(long frame) => _offset = (int)Math.Clamp(frame * channels, 0, samples.Length);

        public int Read(Span<float> target)
        {
            int read = Math.Min(target.Length, samples.Length - _offset);
            samples.AsSpan(_offset, read).CopyTo(target);
            _offset += read;

            return read;
        }

        public void Dispose() => _offset = 0;
    }
}
