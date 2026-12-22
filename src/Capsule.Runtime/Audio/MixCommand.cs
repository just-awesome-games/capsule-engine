using Capsule.Audio;

namespace Capsule.Runtime.Audio;

// What the host asks of every voice at once, over whatever the game asks of each.
internal enum HostOrder : byte
{
    None,

    // Hold every voice, over and apart from each voice's own pause.
    Suspend,

    // Lift the suspension. A voice the game paused stays paused.
    Resume,

    // Stop every voice, paused or held.
    StopAll,
}

// One instruction from the game thread to the mix thread: a command the simulation raised, with what the
// host resolved for it, or an order of the host's own. The init members are set only for the kind named.
internal readonly record struct MixCommand(AudioCommand Command)
{
    // The host's own order, in place of Command, or None.
    internal HostOrder Order { get; }

    // Play: a resident clip's samples, or null for a streamed voice.
    internal PcmAudio? Samples { get; init; }

    // Play: a streamed voice's decoded frames, or null for a resident one.
    internal AudioStream? Stream { get; init; }

    // RegisterBus: every bus but the master, by index less one, the new one last.
    internal MixBus[]? Buses { get; init; }

    // SetBusEffects: a new, empty echo line sized to the effects' EchoDelaySeconds, interleaved stereo. Null
    // keeps the line the bus has, or drops it when the delay is 0.
    internal float[]? Line { get; init; }

    internal MixCommand(HostOrder order)
        : this(default(AudioCommand)) => Order = order;
}

// The mix thread's report that voice has ended and holds nothing any longer. Every played voice is
// reported exactly once, whether it ran out, was stopped or was replaced. Its stream, if it had one, is
// then free to go back to the pool.
internal readonly record struct VoiceEnded(Voice Voice, AudioStream? Stream);
