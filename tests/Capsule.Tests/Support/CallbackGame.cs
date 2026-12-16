using Capsule.Scenes;

namespace Capsule.Tests;

// A game scene that runs what a spec hands it at run start and stop, for a spec whose subject is what the
// game sets up, not the game scene itself.
internal sealed class CallbackGame(Action<Run>? start, Action<Run>? end) : Scene
{
    internal static Func<Run, Scene> Starting(Action<Run> start) => _ => new CallbackGame(start, null);

    internal static Func<Run, Scene> Ending(Action<Run> end) => _ => new CallbackGame(null, end);

    protected override void OnStart() => start?.Invoke(Run);

    protected override void OnStop() => end?.Invoke(Run);
}
