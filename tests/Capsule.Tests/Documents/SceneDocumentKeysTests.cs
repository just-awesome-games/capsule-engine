using Capsule.Scenes;

namespace Capsule.Tests.Documents;

public sealed class SceneDocumentKeysTests
{
    // The generator refuses an [Authorable] member taking any of a layer's constants, and the reader hands a class every
    // key its layer's Keys lacks. The two lists must agree.
    [Fact]
    public void EachLayersKeys_AreItsConstants()
    {
        Assert.Equal(Constants(typeof(SceneDocumentKeys.Document)), SceneDocumentKeys.Document.Keys.ToHashSet());
        Assert.Equal(Constants(typeof(SceneDocumentKeys.Entry)), SceneDocumentKeys.Entry.Keys.ToHashSet());
    }

    private static HashSet<string> Constants(Type layer) =>
        [.. layer.GetFields().Where(static field => field.IsLiteral).Select(static field => (string)field.GetRawConstantValue()!)];
}
