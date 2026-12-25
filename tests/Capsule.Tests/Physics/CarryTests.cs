using System.Numerics;
using Capsule.Physics;
using Capsule.Scenes;
using Capsule.Tests.Scenes;

namespace Capsule.Tests.Physics;

// How a floor's long move carries its rider, when the floor ends across the rider's path or a wall cuts the carry short.
public sealed class CarryTests
{
    private const string Platform = "platform";

    // One step takes the platform wholly past where its rider stood, which leaves the platform across the rider's path.
    [Fact]
    public void APlatformRisingPastItsRiderInOneStep_CarriesItWhole()
    {
        Scene scene = new Scene().Started();
        Slab platform = new(new Vector2(0f, 60f), Platform);
        Rider rider = new(new Vector2(12f, 40f), Platform);
        int pushes = 0;
        rider.Mover.Crushed += _ => pushes++;
        rider.Mover.Shoved += _ => pushes++;
        scene.Add(platform);
        scene.Add(rider);
        CollisionFixtures.Land(rider.Mover);

        foreach (float rise in (float[])[9f, 14f, 30f])
        {
            platform.Position += new Vector2(3f, -rise);
            Assert.Equal(platform.Position.Y, rider.Position.Y + Rider.Edge, CollisionFixtures.Tolerance);
        }

        Assert.Equal(21f, rider.Position.X, CollisionFixtures.Tolerance);
        Assert.Equal(0, pushes);
    }

    // The floor's top falls away at 45 degrees and ends with it at y = x + 2. The wall stops the rider halfway across,
    // and what is left of the carry slides it down the wall onto the floor.
    [Fact]
    public void AWallCuttingACarryShort_SlidesTheRiderOntoItsSlopedFloor_NotInto()
    {
        Scene scene = new Scene().Started();
        Block slope = new([new(0f, 0f), new(100f, 100f), new(0f, 100f)], Platform);
        Rider rider = new(new Vector2(24f, 15.9f), Platform);
        scene.Add(slope);
        scene.Add(new Block(new Vector2(36f, -40f), new Vector2(8f, 160f)));
        scene.Add(rider);
        CollisionFixtures.Land(rider.Mover, 0.2f);

        slope.Position += new Vector2(8f, 10f);

        Assert.Equal(28f, rider.Position.X, CollisionFixtures.Tolerance);
        Assert.InRange(rider.Position.Y + Rider.Edge, 29.9f, 30f);
    }
}
