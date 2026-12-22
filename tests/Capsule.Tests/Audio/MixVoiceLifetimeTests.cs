using Capsule.Audio;
using Capsule.Runtime.Audio;
using static Capsule.Tests.Audio.AudioPlaybackFixtures;

namespace Capsule.Tests.Audio;

// How the host's mix starts, holds, suspends, replaces and ends a voice, driven block by block with no
// device and no thread.
public sealed class MixVoiceLifetimeTests
{
    private const int Fade = VoiceMixer.FadeFrames;
    private const int Block = VoiceMixer.BlockFrames;
    private const short Value = 1000;

    // A voice played onto a paused bus arrives as a play and a pause together. Heard, it would sound a
    // fade's worth of its first frames. Silent, it would pass a whole block and end before it held.
    [Theory]
    [InlineData(1f)]
    [InlineData(0f)]
    public void AVoicePausedAsItStarts_NeitherSoundsNorAdvancesUntilResumed(float gain)
    {
        PcmAudio clip = new(Noise(2 * 300, seed: 5), 2, VoiceMixer.SampleRate);
        (VoiceMixer mixer, AudioRing<MixCommand> commands, AudioRing<VoiceEnded> ended) = Mixer();
        commands.TryWrite(Play(clip, gain: gain));
        commands.TryWrite(new MixCommand(Command(AudioCommandKind.Pause, Slot(0, 1))));

        float[] block = new float[Block * VoiceMixer.Channels];
        for (int i = 0; i < 3; i++)
        {
            mixer.Mix(block);
            Assert.All(block, static sample => Assert.Equal(0f, sample));
        }

        Assert.False(ended.TryRead(out _));

        commands.TryWrite(new MixCommand(Command(AudioCommandKind.SetGain, Slot(0, 1), gain: 1f)));
        commands.TryWrite(new MixCommand(Command(AudioCommandKind.Resume, Slot(0, 1))));
        mixer.Mix(block);

        Assert.Contains(block, static sample => sample != 0f);
        Assert.True(ended.TryRead(out VoiceEnded report));
        Assert.Equal(Slot(0, 1), report.Voice);
    }

    // Held after a block and a pause's fade, the voice is silent for blocks. A resume waits out the frames that
    // fade played, then fades in from the frame it held on, where the game's clock has the voice.
    [Fact]
    public void AHeldVoice_NeitherSoundsNorAdvancesAndResumesFromItsHeldFrame()
    {
        short[] clip = Noise(2 * 4000, seed: 6);
        (VoiceMixer mixer, AudioRing<MixCommand> commands, _) = Mixer();
        commands.TryWrite(Play(new PcmAudio(clip, 2, VoiceMixer.SampleRate)));
        float[] block = new float[Block * VoiceMixer.Channels];
        mixer.Mix(block);

        commands.TryWrite(new MixCommand(Command(AudioCommandKind.Pause, Slot(0, 1))));
        mixer.Mix(block);
        for (int i = 0; i < 3; i++)
        {
            mixer.Mix(block);
            Assert.All(block, static sample => Assert.Equal(0f, sample));
        }

        commands.TryWrite(new MixCommand(Command(AudioCommandKind.Resume, Slot(0, 1))));
        mixer.Mix(block);

        float[] expected = new float[block.Length];
        for (int sample = 0; sample < expected.Length; sample++)
        {
            int frame = sample / 2;
            float envelope = Math.Clamp((float)(frame - Fade) / Fade, 0f, 1f);
            expected[sample] = clip[(2 * Block) + sample] * PcmAudio.Pcm16Scale * envelope;
        }

        Assert.Equal(expected, block);
    }

    // The game's clock holds at one block in, and runs on at the pitch set while it held, before the pause has faded out
    // or after.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AVoicePitchedWhileHeld_IsHeardWhereTheGamesClockHasIt(bool asItFades)
    {
        MixCommand pitched = new(Command(AudioCommandKind.SetPitch, Slot(0, 1), pitch: 2f));
        short[] clip = Noise(2 * 8 * Block, seed: 9);
        (VoiceMixer mixer, AudioRing<MixCommand> commands, _) = OnBus(out _);
        commands.TryWrite(Play(new PcmAudio(clip, 2, VoiceMixer.SampleRate), bus: 1));
        float[] block = new float[Block * VoiceMixer.Channels];
        mixer.Mix(block);
        commands.TryWrite(new MixCommand(Command(AudioCommandKind.Pause, Slot(0, 1))));
        if (asItFades)
        {
            commands.TryWrite(pitched);
        }

        mixer.Mix(block);
        if (!asItFades)
        {
            commands.TryWrite(pitched);
        }

        commands.TryWrite(new MixCommand(Command(AudioCommandKind.Resume, Slot(0, 1))));
        mixer.Mix(block);

        mixer.Mix(block);

        for (int frame = 0; frame < Block; frame++)
        {
            int source = Block + (2 * (Block + frame));
            Assert.Equal(clip[2 * source] * PcmAudio.Pcm16Scale, block[2 * frame], 1e-5f);
        }
    }

    // The game's clock runs for three of these blocks, and the fourth heard is the clip's fourth however often
    // the voice was held, on a bus that is muted as it holds or not.
    [Theory]
    [InlineData(1f)]
    [InlineData(0f)]
    public void AVoicePausedAgainAndAgain_IsHeardWhereTheGamesClockHasIt(float busGain)
    {
        short[] clip = Noise(2 * 4 * Block, seed: 8);
        (VoiceMixer mixer, AudioRing<MixCommand> commands, _) = OnBus(out MixBus bus);
        commands.TryWrite(Play(new PcmAudio(clip, 2, VoiceMixer.SampleRate), bus: 1));
        float[] block = new float[Block * VoiceMixer.Channels];
        bus.SetGain(busGain);
        mixer.Mix(block);

        for (int pause = 0; pause < 2; pause++)
        {
            commands.TryWrite(new MixCommand(Command(AudioCommandKind.Pause, Slot(0, 1))));
            mixer.Mix(block);
            commands.TryWrite(new MixCommand(Command(AudioCommandKind.Resume, Slot(0, 1))));
            bus.SetGain(pause == 0 ? busGain : 1f);
            mixer.Mix(block);
        }

        mixer.Mix(block);

        Assert.Equal(clip[(2 * 3 * Block)..].Select(static sample => sample * PcmAudio.Pcm16Scale), block);
    }

    // The steal's stop fades the old voice out beside the new one in the same block, and each is
    // reported ended once.
    [Fact]
    public void AStealWhileAudible_FadesTheOldVoiceBesideTheNewAndReportsEachOnce()
    {
        (VoiceMixer mixer, AudioRing<MixCommand> commands, AudioRing<VoiceEnded> ended) = Mixer();
        commands.TryWrite(Play(Level(16384), loop: true));
        float[] block = new float[Block * VoiceMixer.Channels];
        mixer.Mix(block);

        commands.TryWrite(new MixCommand(Command(AudioCommandKind.Stop, Slot(0, 1))));
        commands.TryWrite(Play(Level(8192), loop: true, generation: 2));
        mixer.Mix(block);

        float[] expected = new float[block.Length];
        for (int frame = 0; frame < Block; frame++)
        {
            float old = frame < Fade ? 0.5f * ((float)(Fade - 1 - frame) / Fade) : 0f;
            expected[2 * frame] = expected[(2 * frame) + 1] = 0.25f + old;
        }

        Assert.Equal(expected, block);
        Assert.True(ended.TryRead(out VoiceEnded first));
        Assert.Equal(Slot(0, 1), first.Voice);

        commands.TryWrite(new MixCommand(Command(AudioCommandKind.Stop, Slot(0, 2))));
        mixer.Mix(block);
        mixer.Mix(block);

        Assert.True(ended.TryRead(out VoiceEnded second));
        Assert.Equal(Slot(0, 2), second.Voice);
        Assert.False(ended.TryRead(out _));
    }

    // The game expires a one-shot on a step the mix has not reached the end of. A play to its slot with
    // no stop lets its last samples play out untouched beside the new voice.
    [Fact]
    public void AnExpiredOneShotsSlotReplayed_PlaysItsLastSamplesUnchanged()
    {
        const int Frames = 700;
        short[] clip = Noise(2 * Frames, seed: 7);
        (VoiceMixer mixer, AudioRing<MixCommand> commands, AudioRing<VoiceEnded> ended) = Mixer();
        commands.TryWrite(Play(new PcmAudio(clip, 2, VoiceMixer.SampleRate)));
        float[] block = new float[Block * VoiceMixer.Channels];
        mixer.Mix(block);

        commands.TryWrite(Play(Level(0), loop: true, generation: 2));
        mixer.Mix(block);

        float[] expected = new float[block.Length];
        for (int sample = 0; sample < 2 * (Frames - Block); sample++)
        {
            expected[sample] = clip[(2 * Block) + sample] * PcmAudio.Pcm16Scale;
        }

        Assert.Equal(expected, block);
        Assert.True(ended.TryRead(out VoiceEnded report));
        Assert.Equal(Slot(0, 1), report.Voice);
    }

    // The host's suspension is a layer over each voice's own pause. A hold pauses what plays and a release
    // resumes it. A voice the game paused stays paused throughout, and one played during the hold starts held
    // and sounds only on release.
    [Fact]
    public void TheSuspension_HoldsEveryVoice_AndItsReleaseResumesOnlyWhatTheGameHasPlaying()
    {
        (VoiceMixer mixer, AudioRing<MixCommand> commands, _) = Mixer();
        commands.TryWrite(Voice(slot: 0, gain: 1f));
        commands.TryWrite(Voice(slot: 1, gain: 2f));
        commands.TryWrite(new MixCommand(Command(AudioCommandKind.Pause, Slot(1, 1))));
        Assert.Equal(1f, Sounding(mixer));

        commands.TryWrite(new MixCommand(HostOrder.Suspend));
        commands.TryWrite(Voice(slot: 2, gain: 4f));
        Assert.Equal(0f, Sounding(mixer));

        commands.TryWrite(new MixCommand(HostOrder.Resume));
        Assert.Equal(5f, Sounding(mixer));
    }

    // What the game asks during a hold is remembered, not heard: a resume lands on release, and a
    // pause outlives it.
    [Fact]
    public void AGamePauseOrResumeDuringTheSuspension_TakesEffectOnRelease()
    {
        (VoiceMixer mixer, AudioRing<MixCommand> commands, _) = Mixer();
        commands.TryWrite(Voice(slot: 0, gain: 1f));
        commands.TryWrite(new MixCommand(Command(AudioCommandKind.Pause, Slot(0, 1))));
        commands.TryWrite(Voice(slot: 1, gain: 2f));
        commands.TryWrite(new MixCommand(HostOrder.Suspend));
        Assert.Equal(0f, Sounding(mixer));

        commands.TryWrite(new MixCommand(Command(AudioCommandKind.Resume, Slot(0, 1))));
        commands.TryWrite(new MixCommand(Command(AudioCommandKind.Pause, Slot(1, 1))));
        Assert.Equal(0f, Sounding(mixer));

        commands.TryWrite(new MixCommand(HostOrder.Resume));
        Assert.Equal(1f, Sounding(mixer));
    }

    // A fast-forward's end stops every voice, paused or held, and a later release resumes none.
    [Fact]
    public void StopAll_EndsEveryVoicePausedOrHeld_AndLeavesNothingToResume()
    {
        (VoiceMixer mixer, AudioRing<MixCommand> commands, AudioRing<VoiceEnded> ended) = Mixer();
        commands.TryWrite(Voice(slot: 0, gain: 1f));
        commands.TryWrite(Voice(slot: 1, gain: 2f));
        commands.TryWrite(new MixCommand(Command(AudioCommandKind.Pause, Slot(1, 1))));
        commands.TryWrite(new MixCommand(HostOrder.Suspend));
        commands.TryWrite(Voice(slot: 2, gain: 4f));
        Sounding(mixer);

        commands.TryWrite(new MixCommand(HostOrder.StopAll));
        commands.TryWrite(new MixCommand(HostOrder.Resume));
        Assert.Equal(0f, Sounding(mixer));

        List<int> slots = [];
        while (ended.TryRead(out VoiceEnded report))
        {
            slots.Add(report.Voice.Slot);
        }

        Assert.Equal([0, 1, 2], slots.Order());
    }

    // A generation the slot no longer holds names a voice that was stolen, expired or stopped, and
    // reaches nothing.
    [Fact]
    public void ACommandForAGenerationTheSlotNoLongerHolds_ReachesNothing()
    {
        (VoiceMixer mixer, AudioRing<MixCommand> commands, _) = Mixer();
        commands.TryWrite(Voice(slot: 0, gain: 1f));
        commands.TryWrite(Voice(slot: 0, gain: 2f, generation: 2));
        Sounding(mixer);

        commands.TryWrite(new MixCommand(Command(AudioCommandKind.SetGain, Slot(0, 1), gain: 0f)));
        commands.TryWrite(new MixCommand(Command(AudioCommandKind.Stop, Slot(0, 1))));
        Assert.Equal(2f, Sounding(mixer));
    }

    // A voice holding one level at a gain of its own power of two. A block's last frame sums the gains sounding.
    private static MixCommand Voice(int slot, float gain, int generation = 1) =>
        Play(Level(Value), loop: true, slot: slot, gain: gain, generation: generation);

    // The summed gain of the voices sounding at the end of the next block.
    private static float Sounding(VoiceMixer mixer)
    {
        float[] block = new float[Block * VoiceMixer.Channels];
        mixer.Mix(block);

        return MathF.Round(block[^1] / (Value * PcmAudio.Pcm16Scale));
    }
}
