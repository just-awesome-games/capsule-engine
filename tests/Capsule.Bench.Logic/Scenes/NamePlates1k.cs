using Capsule.Bench.Logic.Cameras;
using Capsule.Bench.Logic.Entities;

namespace Capsule.Bench.Logic.Scenes;

/// <summary>
/// 1 000 bobbing sprites in view, each under a name plate laid out in the world: the layout origin every laid-out
/// renderer reads in the frame build.
/// </summary>
/// <remarks>
/// Row <c>NamePlates1kPlain</c> places the same plates by hand on plain children, and the two rows' difference is the
/// layout's cost. Row <c>NamePlates10kFar</c> holds 200 in view and 10 000 still far outside it, which never rest
/// because layout could move them, and Row <c>NamePlates10kFarPlain</c> places those by hand, which rest. That pair's
/// difference is what a laid-out renderer pays out of view.
/// </remarks>
[Workload(WorkloadKind.Simulation)]
[Workload(WorkloadKind.Rendering)]
[Workload(WorkloadKind.Simulation, Row = Plain)]
[Workload(WorkloadKind.Simulation, Row = Far)]
[Workload(WorkloadKind.Simulation, Row = FarPlain)]
public sealed class NamePlates1k : Scene
{
    private const string Plain = "NamePlates1kPlain";
    private const string Far = "NamePlates10kFar";
    private const string FarPlain = "NamePlates10kFarPlain";
    private const int Columns = 40;

    public NamePlates1k()
    {
        Camera = new ParkedCamera();
        bool far = Workloads.Running is Far or FarPlain;
        bool laidOut = Workloads.Running is not (Plain or FarPlain);
        int visible = far ? 200 : 1000;
        Vector2 cell = new(World.ViewportSize.X / Columns, World.ViewportSize.Y / (visible / Columns));
        for (int index = 0; index < visible; index++)
        {
            Vector2 home = new Vector2(index % Columns, (index / Columns) + 1) * cell;
            Add(new Plated(home, index, bobs: true, laidOut));
        }

        if (far)
        {
            for (int index = 0; index < 10_000; index++)
            {
                Vector2 home = new(World.ViewportSize.X * 2f + (index % 100 * 32f), index / 100 * 24f);
                Add(new Plated(home, index, bobs: false, laidOut));
            }
        }
    }
}
