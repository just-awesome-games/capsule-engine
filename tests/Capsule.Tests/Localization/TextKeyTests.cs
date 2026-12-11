using Capsule.Localization;
using Capsule.Tests.Allocation;

namespace Capsule.Tests.Localization;

public sealed class TextKeyTests
{
    // A key equals another naming the same index of the same table, and only that. The default key equals only itself.
    [Fact]
    public void AKey_EqualsOnlyAKeyNamingTheSameText()
    {
        TextKey title = new(StringTableFixtures.Table, 0);

        Assert.True(title == StringTableFixtures.Title);
        Assert.Equal(title.GetHashCode(), StringTableFixtures.Title.GetHashCode());
        Assert.True(title != new TextKey(StringTableFixtures.Table, 1));
        Assert.True(title != new TextKey(StringTableFixtures.Buttons, 0));
        Assert.True(title != default);
        Assert.True(default(TextKey) == default);
        Assert.False(title.Equals((object)"menu.title"));
    }

    // A record holding a key compares it through the default comparer, which must not box it.
    [Fact]
    public void TheDefaultComparer_ComparesKeysAllocatingNothing()
    {
        EqualityComparer<TextKey> comparer = EqualityComparer<TextKey>.Default;
        TextKey title = StringTableFixtures.Title;
        TextKey hint = StringTableFixtures.Hint;
        _ = comparer.Equals(title, hint);

        long before = StepMeasurement.Start();
        bool same = comparer.Equals(title, title);
        bool different = comparer.Equals(title, hint);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.True(same);
        Assert.False(different);
    }
}
