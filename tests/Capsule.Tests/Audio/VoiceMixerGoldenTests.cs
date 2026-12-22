using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Capsule.Audio;
using Capsule.Runtime.Audio;
using static Capsule.Tests.Audio.AudioPlaybackFixtures;

namespace Capsule.Tests.Audio;

// The mix of one fixed set of voices, sample for sample. Every source format, unit and fractional
// steps, a high pitch that skips frames, loop seams, a mid-clip start, a pause, a stop, a silent
// stretch and streams running out all land in one output, held to the hash of a known-good mix.
public sealed class VoiceMixerGoldenTests
{
    private const int ChunkFrames = 700;
    private const int Chunks = 30;
    private const string Expected = "3CDD0ED23E0A23D3FB65AE81316AFA85B4E80FBC402490E13F061E7BB4AAD583";

    [Fact]
    public void AFixedSetOfVoices_MixesToTheKnownSamples()
    {
        using AudioStreamer streamer = new();
        AudioStream stereo = streamer.Play(_ => new SampleSource(Floats(2 * 16000, seed: 30), 2, 44_100), Music, loop: false);
        AudioStream mono = streamer.Play(_ => new SampleSource(Floats(9000, seed: 31), 1, VoiceMixer.SampleRate), Music, loop: false);
        (VoiceMixer mixer, AudioRing<MixCommand> commands, AudioRing<VoiceEnded> ended) = Mixer();

        PcmAudio loop16 = new(Noise(2 * 6000, seed: 21), 2, 32_000);
        commands.TryWrite(Play(new PcmAudio(Noise(2 * 5000, seed: 20), 2, VoiceMixer.SampleRate), slot: 0));
        commands.TryWrite(Play(new PcmAudio(Noise(3000, seed: 22), 1, VoiceMixer.SampleRate), loop: true, loopStart: 700, loopEnd: 2900, slot: 1, gain: 0.8f));
        commands.TryWrite(Play(new PcmAudio(Floats(2 * 4000, seed: 23), 2, 32_000), pitch: 1.37f, loop: true, loopStart: 1000, slot: 2, pan: 0.4f));
        commands.TryWrite(Play(new PcmAudio(Floats(30000, seed: 24), 1, 44_100), pitch: 0.61f, startFrame: 100, slot: 3, pan: -0.7f));
        commands.TryWrite(Play(loop16, pitch: 1.9f, loop: true, loopStart: loop16.Frames / 4, slot: 4, gain: 0.3f));
        commands.TryWrite(Play(new PcmAudio(Noise(40000, seed: 25), 1, VoiceMixer.SampleRate), pitch: 7.3f, slot: 5));
        commands.TryWrite(Play(new PcmAudio(Floats(2 * 30000, seed: 26), 2, VoiceMixer.SampleRate), slot: 6, gain: 0.5f));
        commands.TryWrite(Play(new PcmAudio(Noise(2 * 30000, seed: 27), 2, VoiceMixer.SampleRate), pitch: 0.9f, slot: 7));
        commands.TryWrite(Play(stereo, slot: 8, gain: 0.7f, pan: 0.2f));
        commands.TryWrite(Play(mono, slot: 9, gain: 0.6f));

        float[] output = new float[Chunks * ChunkFrames * VoiceMixer.Channels];
        for (int chunk = 0; chunk < Chunks; chunk++)
        {
            Assert.True(
                SpinWait.SpinUntil(() => Ready(stereo) && Ready(mono), TimeSpan.FromSeconds(10)),
                "the worker did not decode in time");
            Change(commands, chunk);
            mixer.Mix(output.AsSpan(chunk * ChunkFrames * VoiceMixer.Channels, ChunkFrames * VoiceMixer.Channels));
        }

        List<int> ends = [];
        while (ended.TryRead(out VoiceEnded report))
        {
            ends.Add(report.Voice.Slot);
        }

        Assert.Equal([0, 5, 7, 9, 8], ends);
        Assert.Equal(0, mixer.Starved);
        Assert.Equal(Expected, Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(output.AsSpan()))));
    }

    private static void Change(AudioRing<MixCommand> commands, int chunk)
    {
        switch (chunk)
        {
            case 3:
                commands.TryWrite(new MixCommand(Command(AudioCommandKind.SetPitch, Slot(1, 1), pitch: 1.25f)));
                commands.TryWrite(new MixCommand(Command(AudioCommandKind.Pause, Slot(6, 1))));
                break;
            case 5:
                commands.TryWrite(new MixCommand(Command(AudioCommandKind.SetGain, Slot(2, 1), gain: 0f)));
                commands.TryWrite(new MixCommand(Command(AudioCommandKind.SetPan, Slot(3, 1), pan: 0.9f)));
                break;
            case 8:
                commands.TryWrite(new MixCommand(Command(AudioCommandKind.SetGain, Slot(2, 1), gain: 0.9f)));
                commands.TryWrite(new MixCommand(Command(AudioCommandKind.Resume, Slot(6, 1))));
                commands.TryWrite(new MixCommand(Command(AudioCommandKind.Stop, Slot(7, 1))));
                break;
            case 11:
                commands.TryWrite(new MixCommand(Command(AudioCommandKind.SetPitch, Slot(1, 1), pitch: 1f)));
                break;
        }
    }

    private static bool Ready(AudioStream stream) =>
        stream.Armed && (stream.Ended || stream.WrittenSamples - stream.ReadPosition >= AudioStream.Capacity / 2);

    private static float[] Floats(int samples, int seed) => [.. Noise(samples, seed).Select(static sample => sample * (0.9f / short.MaxValue))];
}
