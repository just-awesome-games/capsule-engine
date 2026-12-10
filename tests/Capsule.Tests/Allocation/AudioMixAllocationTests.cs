using Capsule.Assets;
using Capsule.Audio;
using Capsule.Runtime.Audio;
using static Capsule.Tests.Audio.AudioPlaybackFixtures;

namespace Capsule.Tests.Allocation;

public sealed class AudioMixAllocationTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    // Every voice sounding: resident clips of both widths and layouts at varied pitch, on the master
    // bus and on another, looping regions that wrap many times over the measured blocks, one voice
    // held silent, a stream decoded on its worker, and gain changes landing between blocks. The other
    // bus echoes through both cuts and filters, and its cutoffs, echo and gain fade between blocks. The
    // mix thread's whole job allocates nothing.
    [Fact]
    public void MixingSixtyFourVoicesWithAStreamLoopWrapsAndFadingEffects_AllocatesNothing()
    {
        (VoiceMixer mixer, AudioRing<MixCommand> commands, _) = OnBus(out _);
        EffectLevels effects = new(120f, 6000f, 0.05f, 0.6f, 0.7f, 300f, 8000f);
        commands.TryWrite(new MixCommand(MixCommandKind.SetBusEffects, 0, 0) { Bus = 1, Effects = effects, Line = new float[2400 * VoiceMixer.Channels] });

        PcmAudio[] clips =
        [
            new(Noise(2 * 4000, seed: 1), 2, 32_000),
            new(Noise(3000, seed: 2), 1, 22_050),
            new(new float[2 * 5000], 2, 44_100),
            new(new float[6000], 1, 48_000),
        ];

        for (int slot = 0; slot < AudioMixer.MaxVoices - 1; slot++)
        {
            PcmAudio clip = clips[slot % clips.Length];
            commands.TryWrite(Play(clip, 0.5f + (slot * 0.03f), loop: true, loopStart: 100, loopEnd: clip.Frames - 100, bus: slot % 2, slot: slot, gain: slot == 7 ? 0f : 0.5f));
        }

        using AudioStreamer streamer = new();
        AudioStream stream = streamer.Play(_ => new SampleSource(new float[2 * 20_000], 2, 44_100), new AudioClip("hum", ".ogg", 1.0), loop: true);
        Assert.True(SpinWait.SpinUntil(() => stream.Armed, TimeSpan.FromSeconds(10)), "the worker did not open the stream in time");
        commands.TryWrite(new MixCommand(MixCommandKind.Play, AudioMixer.MaxVoices - 1, 1, 1f, 1.1f) { Stream = stream });

        float[] block = new float[VoiceMixer.BlockFrames * VoiceMixer.Channels];

        Assert.Equal(0, StepMeasurement.Bytes(
            index =>
            {
                commands.TryWrite(new MixCommand(MixCommandKind.SetGain, index % (AudioMixer.MaxVoices - 1), 1, Gain: 0.25f + ((index % 3) * 0.25f)));
                commands.TryWrite(new MixCommand(MixCommandKind.SetBusGain, 0, 0, Gain: 0.5f + ((index % 2) * 0.5f)) { Bus = 1 });
                commands.TryWrite(new MixCommand(MixCommandKind.SetBusEffects, 0, 0)
                {
                    Bus = 1,
                    Effects = effects with { LowPassHertz = 500f + ((index % 7) * 900f), EchoVolume = (index % 5) * 0.2f, EchoHighCutHertz = 2000f + (index % 3 * 3000f) },
                });
                mixer.Mix(block);
            },
            warmup: 20,
            measured: 400));
    }

    // A new mixer starts every voice on its first step. The step's commands fit the room it was built with.
    [Fact]
    public void AFreshMixerStartingEveryVoiceInOneStep_AllocatesNothing()
    {
        AudioPlayback playback = new(Step);

        // The process's first play initializes the loop region's static fields once. No mixer owns that cost, and a
        // throwaway mixer pays it here.
        _ = new AudioMixer().Play(playback);
        AudioMixer mixer = new();

        long bytes = StepMeasurement.Bytes(
            _ =>
            {
                for (int voice = 0; voice < AudioMixer.MaxVoices; voice++)
                {
                    mixer.Play(playback);
                }
            },
            warmup: 0,
            measured: 1);

        Assert.Equal(0, bytes);
        Assert.Equal(AudioMixer.MaxVoices, mixer.Commands.Length);
    }

    // With the voice table, the bus, its echo line and a stream already met, playing, retuning,
    // stopping, levelling the bus and fading its effects from the game thread allocates nothing there.
    // A stream's replay comes from the pool, and the source here is one object a test can arm again,
    // where a run opens a file.
    [Fact]
    public void WarmPlaysStopsGainAndEffectChangesFromTheGameThread_AllocateNothing()
    {
        SampleSource source = new(new float[2 * 20_000], 2, 44_100);
        AudioClip music = new("hum", ".ogg", 4.0);
        const int Sfx = 1;
        AudioRing<MixCommand> commands = new(AudioPlayer.CommandCapacity);
        AudioRing<VoiceEnded> ended = new(AudioPlayer.EndedCapacity);
        using AudioStreamer streamer = new();
        using SoundStore store = new(static clip => new PcmAudio(new short[8000], 1, 8000), _ => new StreamedClip(_ => source));
        AudioPlayer player = new(store, streamer, commands, ended);
        VoiceMixer mixer = new(commands, ended);
        float[] block = new float[VoiceMixer.BlockFrames * VoiceMixer.Channels];
        Func<bool> pooled = () => streamer.Pooled == 1;

        AssetCollection preloads = new();
        preloads.Add(Step);
        preloads.Add(music);
        store.ChangeScene(preloads);

        AudioCommand[] resident =
        [
            Command(AudioCommandKind.Play, Slot(0, 1), Step, bus: Sfx),
            Command(AudioCommandKind.SetGain, Slot(0, 1), gain: 0.5f),
            Command(AudioCommandKind.SetPitch, Slot(0, 1), pitch: 1.5f),
            Command(AudioCommandKind.Stop, Slot(0, 1)),
            Command(AudioCommandKind.SetBusGain, Voice.None, gain: 0.5f, bus: Sfx),
            BusCommand(AudioCommandKind.SetBusEffects, Sfx, 0f, EffectLevels.None with { EchoDelaySeconds = 0.1f, EchoVolume = 0.5f }),
            BusCommand(AudioCommandKind.SetBusEffects, Sfx, 0f, EffectLevels.None with { EchoDelaySeconds = 0.1f, LowPassHertz = 900f }),
        ];
        AudioCommand[] streamed =
        [
            Command(AudioCommandKind.Play, Slot(1, 1), music, loop: true),
            Command(AudioCommandKind.Stop, Slot(1, 1)),
        ];

        // The bus is registered once. The stream's first play builds it, and its retirement through the
        // mixer's report pools it.
        player.Apply([new AudioCommand(AudioCommandKind.RegisterBus, Voice.None, Bus: Sfx)]);
        player.Apply(resident);
        player.Apply(streamed);
        mixer.Mix(block);
        player.Update();
        Assert.True(SpinWait.SpinUntil(pooled, Patience), "the stream did not return to the pool in time");

        long before = StepMeasurement.Start();
        player.Apply(resident);
        player.Apply(streamed);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(0, streamer.Pooled);
    }
}
