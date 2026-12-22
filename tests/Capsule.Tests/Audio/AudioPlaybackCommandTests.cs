using Capsule.Audio;
using Capsule.Runtime.Audio;
using Capsule.Runtime.Scenes;
using Capsule.Scenes;
using Capsule.Tests.DevTools;
using static Capsule.Tests.Audio.AudioPlaybackFixtures;

namespace Capsule.Tests.Audio;

public sealed class AudioPlaybackCommandTests
{
    // Every command reaches the mix thread as the mixer raised it, a play with its clip's samples and a new bus with
    // every bus there is.
    [Fact]
    public void EveryCommand_IsPostedAsItWasRaised_WithWhatTheHostResolvedForIt()
    {
        using Fixture fixture = new();
        Voice voice = Slot(3, 1);
        AudioCommand[] raised =
        [
            new AudioCommand(AudioCommandKind.RegisterBus, Voice.None, Bus: 1),
            Command(AudioCommandKind.Play, voice, Theme, gain: 0.25f, pitch: 1.5f, pan: -1f, loop: true, startSeconds: 0.5, bus: 1),
            Command(AudioCommandKind.SetGain, voice, gain: 0.5f),
            Command(AudioCommandKind.SetPitch, voice, pitch: 2f),
            Command(AudioCommandKind.SetPan, voice, pan: 0.5f),
            Command(AudioCommandKind.Pause, voice),
            Command(AudioCommandKind.Resume, voice),
        ];

        fixture.Apply(raised);

        Assert.Equal(raised, fixture.Posted.Select(static posted => posted.Command));
        Assert.All(fixture.Posted, static posted => Assert.Equal(HostOrder.None, posted.Order));
        Assert.Single(fixture.Posted[0].Buses!);
        Assert.Equal((long)(Theme.DurationSeconds * ResidentRate), fixture.Posted[1].Samples!.Frames);
    }

    // A panel command is part of the tick it forces: the sound it plays or stops is that step's
    // command, handed to the player once with the step's own.
    [Fact]
    public void APanelAudioCommand_ReachesThePlayerWithItsTickExactlyOnce()
    {
        using Fixture fixture = new();
        using OverlayRig rig = new(new SceneHost(
            SceneTransition.ToScene(typeof(StartupScene), null),
            static (in SceneTransition _) => new StartupScene(),
            new Run(stepHertz: 10)));
        SceneHost host = rig.Host;
        rig.Scheduler.StepCompleted = () => fixture.Player.Apply(host.Run.Audio.Commands);
        fixture.Player.Apply(host.Run.Audio.Commands);

        rig.OpenEntityPanel("Speaker");
        rig.SelectRow("Stop");
        Assert.Equal(1, rig.Scheduler.Tick);
        rig.SelectRow("Play");
        Assert.Equal(2, rig.Scheduler.Tick);
        rig.SelectRow("Pause");
        rig.SelectRow("Resume");
        Assert.Equal(4, rig.Scheduler.Tick);

        Assert.Equal(
            [AudioCommandKind.Play, AudioCommandKind.Stop, AudioCommandKind.Play, AudioCommandKind.Pause, AudioCommandKind.Resume],
            fixture.Posted.Select(static posted => posted.Command.Kind));
        Assert.True(fixture.Posted[0].Command.Loop);
    }

    // An expired one-shot raises no Stop at all. The mix thread's report retires it, and returns a
    // stream it was reading to the worker's pool.
    [Fact]
    public void AVoiceTheMixerEnded_IsRetiredWithoutACommandAndItsStreamPooled()
    {
        using Fixture fixture = new();
        fixture.Apply(Command(AudioCommandKind.Play, Slot(0, 1), Music));
        MixCommand play = Assert.Single(fixture.Posted);

        fixture.End(play);

        Assert.True(SpinWait.SpinUntil(() => fixture.Streamer.Pooled == 1, TimeSpan.FromSeconds(10)), "the stream did not return to the pool in time");
    }
}
