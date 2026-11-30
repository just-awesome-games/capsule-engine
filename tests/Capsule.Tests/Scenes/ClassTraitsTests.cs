using Capsule.Rendering;
using Capsule.Scenes;

namespace Capsule.Tests.Scenes;

// The table each assembly's build records, and the fallback for a class none recorded.
public sealed class ClassTraitsTests
{
    [Fact]
    public void TheEngine_RecordsItsOwnClasses()
    {
        Assert.Equal(StepWalks.None, ClassTraits.Walks(typeof(Entity)));
        Assert.Equal(StepWalks.None, ClassTraits.Walks(typeof(SpriteRenderer)));
        Assert.Equal(StepWalks.Late, ClassTraits.Walks(typeof(Capsule.Animation.ValueTween<float>)));
    }

    // A class no build recorded steps in both walks: slower, never wrong.
    [Fact]
    public void AClassNoBuildRecorded_StepsInBothWalks() =>
        Assert.Equal(StepWalks.Step | StepWalks.Late, ClassTraits.Walks(typeof(object)));
}
