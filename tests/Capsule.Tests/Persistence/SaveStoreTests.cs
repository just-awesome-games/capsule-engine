using Capsule.Persistence;
using Capsule.Scenes;

namespace Capsule.Tests.Persistence;

public sealed class SaveStoreTests
{
    private static readonly SaveKey<Settings> SettingsKey = new("settings", SaveTestJsonContext.Default.Settings);

    private static readonly SaveKey<Settings> DefaultedSettings =
        new("settings", SaveTestJsonContext.Default.Settings, new Settings { Volume = 7, Name = "fallback" });

    private static readonly SaveKey<int> Slot = new("slot-1", SaveTestJsonContext.Default.Int32);

    private static readonly SaveKey<Settings?> Cleared = new("cleared", SaveTestJsonContext.Default.Settings);

    [Fact]
    public void ADocument_IsWrittenReadListedAndDeleted()
    {
        using SimulationHost host = new(new Scene());
        SaveStore saves = host.Run.Saves;

        saves.Write(Slot, 3);
        saves.Write(SettingsKey, new Settings { Volume = 5, Name = "a" });

        Assert.True(saves.Exists(Slot));
        Assert.Equal(3, saves.Read(Slot));
        Assert.Equal(5, saves.Read(SettingsKey).Volume);
        Assert.Equal(["settings", "slot-1"], saves.Names.ToArray());

        // A stamp is the host's. Nothing under SimulationHost ever persists. Nothing is stamped.
        host.Step();
        Assert.Null(saves.Metadata(Slot));

        Assert.True(saves.Delete(Slot));
        Assert.False(saves.Delete(Slot));
        Assert.False(saves.Exists(Slot));
        Assert.Equal(["settings"], saves.Names.ToArray());
        Assert.False(saves.TryRead(Slot, out _));
    }

    // Only a document the medium restored is checked against its type. One this run wrote reads back as written, null too.
    [Fact]
    public void ANullTheRunWrote_ReadsBackAsNull()
    {
        using SimulationHost host = new(new Scene());

        host.Run.Saves.Write(Cleared, null);

        Assert.True(host.Run.Saves.TryRead(Cleared, out Settings? read));
        Assert.Null(read);
        Assert.True(host.Run.Saves.Exists(Cleared));
    }

    [Fact]
    public void AnAbsentDocument_ReadsAsTheFallbackOrThrowsWithoutOne()
    {
        using SimulationHost host = new(new Scene());

        Assert.Equal("fallback", host.Run.Saves.Read(DefaultedSettings).Name);
        Assert.Throws<KeyNotFoundException>(() => host.Run.Saves.Read(SettingsKey));
    }

    // The store serializes at the write and deserializes at every read. Neither the value the
    // game keeps mutating nor the key's fallback instance is ever the save.
    [Fact]
    public void AValueMutatedAfterTheWrite_ReadsBackAsWritten_AndAFallbackIsNeverSharedOut()
    {
        using SimulationHost host = new(new Scene());
        Settings settings = new() { Volume = 1, Name = "before" };

        host.Run.Saves.Read(DefaultedSettings).Volume = 42;
        Assert.Equal(7, host.Run.Saves.Read(DefaultedSettings).Volume);

        host.Run.Saves.Write(SettingsKey, settings);
        settings.Volume = 99;
        settings.Name = "after";

        Settings read = host.Run.Saves.Read(SettingsKey);
        Assert.Equal(1, read.Volume);
        Assert.Equal("before", read.Name);
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("..")]
    [InlineData("CON")]
    [InlineData("con")]
    [InlineData("x.")]
    [InlineData("")]
    [InlineData("   ")]
    public void AKey_RefusesANameThatIsNoSafeFileName(string name)
    {
        Assert.Throws<ArgumentException>(() => new SaveKey<int>(name, SaveTestJsonContext.Default.Int32));
    }
}
