using Capsule.Bench.Logic.Cameras;
using Capsule.Bench.Logic.Entities;

namespace Capsule.Bench.Logic.Scenes;

/// <summary>
/// 2 000 rigs at mixed speeds, each an animator keying three parts on one looping clip: eased and stepped tracks, a tint,
/// a channel, events and a sprite played on its timeline. The animator's step alone.
/// </summary>
[Workload(WorkloadKind.Simulation)]
public sealed class Rigs2k : Scene
{
    public Rigs2k()
    {
        Camera = new ParkedCamera();

        Vector2 extent = World.ViewportSize - new Vector2(24f, 24f);
        for (int index = 0; index < Workloads.Scaled(2_000); index++)
        {
            Add(new Rig(new Vector2(12f + ((index * 7) % extent.X), 24f + ((index * 13) % extent.Y)), index));
        }
    }
}
