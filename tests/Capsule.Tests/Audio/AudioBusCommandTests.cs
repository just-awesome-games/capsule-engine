using Capsule.Audio;
using Capsule.Runtime.Audio;
using Capsule.Tests.Scenes;
using static Capsule.Tests.Audio.AudioPlaybackFixtures;

namespace Capsule.Tests.Audio;

// The game thread's translation of a bus's gain and effects into the mix thread's commands.
public sealed class AudioBusCommandTests
{
    private static readonly AudioBus Fx = new("fx");

    // A bus first met through its gain or its effects is registered before the command reaches it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABusCommandForABusNeverPlayedOn_RegistersTheBusFirst(bool effects)
    {
        using Fixture fixture = new();
        AudioMixer mixer = new();
        if (effects)
        {
            mixer.SetEffects(Fx, new AudioEffects { LowPassHertz = 900f });
        }
        else
        {
            mixer.SetVolume(Fx, 0.5f);
        }

        fixture.Player.Apply(mixer.Commands);

        Assert.Equal(MixCommandKind.Buses, fixture.Posted[0].Kind);
        Assert.Single(fixture.Posted[0].Buses!);
        Assert.Equal(1, fixture.Posted[1].Bus);
    }

    // A step the host never took, as when a scene start throws, still hands its registrations over first.
    [Fact]
    public void ARegistrationClearedUntaken_LeadsTheNextTake()
    {
        using Fixture fixture = new();
        AudioMixer mixer = new();
        mixer.SetVolume(Fx, 0.5f);
        mixer.BeginStep(SceneFixtures.Step(1));
        mixer.SetEffects(Fx, new AudioEffects { Echo = new AudioEcho(0.01f) });

        fixture.Player.Apply(mixer.TakeCommands());

        Assert.Equal(MixCommandKind.Buses, fixture.Posted[0].Kind);
        Assert.Single(fixture.Posted[0].Buses!);
        Assert.Equal((MixCommandKind.SetBusEffects, 1), (fixture.Posted[1].Kind, fixture.Posted[1].Bus));
    }

    // The line is the echo's delay at the output's rate, and is handed over whenever the delay changes,
    // even by less than a frame: a fade or an equal set keeps the line the bus has, and a delay of 0
    // drops it.
    [Fact]
    public void AnEchoLine_IsAllocatedOnlyWhenTheDelayChanges()
    {
        using Fixture fixture = new();
        EffectLevels echo = EffectLevels.None with { EchoDelaySeconds = 0.01f, EchoFeedback = 0.5f, EchoVolume = 0.5f };

        fixture.Apply(
            BusCommand(AudioCommandKind.SetBusEffects, 0, 0f, echo),
            BusCommand(AudioCommandKind.SetBusEffects, 0, 0f, echo with { EchoFeedback = 0.25f }),
            BusCommand(AudioCommandKind.SetBusEffects, 0, 0f, echo with { EchoDelaySeconds = 0.010001f }),
            BusCommand(AudioCommandKind.SetBusEffects, 0, 0f, echo with { EchoDelaySeconds = 0.02f }),
            BusCommand(AudioCommandKind.SetBusEffects, 0, 0f, EffectLevels.None));

        Assert.Equal(
            [480 * 2, 0, 480 * 2, 960 * 2, 0],
            fixture.Posted.Select(static command => command.Line?.Length ?? 0));
        Assert.All(fixture.Posted, static command => Assert.Equal((MixCommandKind.SetBusEffects, 0), (command.Kind, command.Bus)));
    }

    // A bus's gain and effects are state, not a hold: they reach the mix while the host is suspended,
    // as at the end of a replay's fast-forward.
    [Fact]
    public void BusCommandsWhileSuspended_ReachTheMix()
    {
        using Fixture fixture = new();
        fixture.Player.Suspend();
        fixture.Posted.Clear();
        fixture.Apply(
            BusCommand(AudioCommandKind.SetBusGain, 0, 0.25f, default),
            BusCommand(AudioCommandKind.SetBusEffects, 0, 0f, EffectLevels.None with { LowPassHertz = 900f }));

        Assert.Equal(
            [(MixCommandKind.SetBusGain, 0.25f, 20_000f), (MixCommandKind.SetBusEffects, 0f, 900f)],
            fixture.Posted.Select(static command => (command.Kind, command.Gain, command.Kind == MixCommandKind.SetBusEffects ? command.Effects.LowPassHertz : 20_000f)));
    }
}
