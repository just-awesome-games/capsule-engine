using System.Numerics;
using Capsule.Diagnostics;
using Capsule.Scenes;
using Capsule.Tests.Allocation;

namespace Capsule.Tests.Scenes;

[Collection(LogSinkCollection.Name)]
public sealed class EntityChildCapacityTests : IDisposable
{
    private const int Peak = 6;

    public void Dispose() => Log.UseSink(null);

    [Fact]
    public void EnsureChildCapacity_GrowsToTheRoomAsked_AndNeverShrinks()
    {
        Entity parent = new EntityHierarchyFixtures.Node(Vector2.Zero);

        Assert.Equal(8, parent.EnsureChildCapacity(8));
        Assert.Equal(8, parent.EnsureChildCapacity(2));
        Assert.Throws<ArgumentOutOfRangeException>(() => parent.EnsureChildCapacity(-1));
    }

    // Roots already in play are parented. A first pass under another parent warms the scene's own lists, and the measured
    // writes then take only the reserved parent's room.
    [Fact]
    public void AReservedParent_TakesItsPeakInPlay_WithoutAllocatingOrLogging()
    {
        CollectingLogSink sink = new();
        Log.UseSink(sink);
        Reserved parent = new();
        Reserved warm = new();
        (SimulationHost host, Entity[] followers) = InPlay(parent, warm);
        using (host)
        {
            foreach (Entity follower in followers)
            {
                follower.Parent = warm;
                follower.Parent = null;
            }

            long before = StepMeasurement.Start();
            foreach (Entity follower in followers)
            {
                follower.Parent = parent;
            }

            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.DoesNotContain(sink.Entries, static entry => entry.Message.Contains(nameof(Reserved), StringComparison.Ordinal));
    }

    // Children a parent is built with outgrow its room before play, and say nothing.
    [Fact]
    public void ChildrenOutgrowingTheirRoomInPlay_LogTheClassOnce()
    {
        Assert.SkipUnless(Development.IsSupported, "Shipping builds omit development diagnostics.");
        CollectingLogSink sink = new();
        Log.UseSink(sink);
        Unreserved built = new();
        for (int child = 0; child < Peak; child++)
        {
            _ = new Entity(built, Vector2.Zero);
        }

        Assert.DoesNotContain(sink.Entries, static entry => entry.Message.Contains(nameof(Unreserved), StringComparison.Ordinal));

        for (int run = 0; run < 2; run++)
        {
            Unreserved parent = new();
            (SimulationHost host, Entity[] followers) = InPlay(parent);
            using (host)
            {
                foreach (Entity follower in followers)
                {
                    follower.Parent = parent;
                }
            }
        }

        LogEntry line = Assert.Single(sink.Entries, static entry => entry.Message.Contains(nameof(Unreserved), StringComparison.Ordinal));
        Assert.Equal(LogLevel.Debug, line.Level);
        Assert.Contains(nameof(Entity.EnsureChildCapacity), line.Message, StringComparison.Ordinal);
    }

    // The parents and the followers-to-be, all roots of a scene that has stepped once.
    private static (SimulationHost Host, Entity[] Followers) InPlay(params ReadOnlySpan<Entity> parents)
    {
        Entity[] followers = new Entity[Peak];
        SceneFixtures.HookScene scene = new(start: SceneFixtures.Opens(Vector2.Zero, new Vector2(1000f, 1000f)));
        foreach (Entity parent in parents)
        {
            scene.Add(parent);
        }

        for (int index = 0; index < followers.Length; index++)
        {
            followers[index] = scene.Add(new EntityHierarchyFixtures.Node(Vector2.Zero));
        }

        SimulationHost host = new(scene);
        host.Step();
        return (host, followers);
    }

    private sealed class Reserved : Entity
    {
        public Reserved()
            : base(Vector2.Zero) =>
            EnsureChildCapacity(Peak);
    }

    private sealed class Unreserved() : Entity(Vector2.Zero);
}
