using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Capsule.Scenes;
using static Capsule.Tests.Documents.SceneDocumentFixtures;

namespace Capsule.Tests.Documents;

public sealed class SceneDocumentParseTests
{
    // One document, one defect: whatever the reader or the document model refuses, the message names it and
    // the failure arrives as a malformed document.
    [Theory]
    [InlineData("""{}""", "the scene document has no entities")]
    [InlineData("""{"entities": null}""", "the scene document has no entities")]
    [InlineData("""{"$schema": null, "entities": []}""", "\"$schema\" is null")]
    [InlineData("""{"$schema": 7, "entities": []}""", "\"$schema\" is a number")]
    public void Parse_RefusesAMalformedDocumentWithTheDefectNamed(string json, string defect)
    {
        SceneDocumentFormatException error = Assert.Throws<SceneDocumentFormatException>(
            () => SceneDocument.Parse(json));

        Assert.Contains(defect, error.Message, StringComparison.Ordinal);
    }

    // An untyped entry would reach the entity registry as "", failing at boot naming nothing an author could act on.
    // A scale is two factors, neither zero.
    [Theory]
    [InlineData(", null", "entities[1] is null")]
    [InlineData(""",{"x": 8, "y": 0}""", "entities[1] has no type")]
    [InlineData(""",{"type": "coin", "x": 8, "y": 0, "name": " "}""", "has a blank name. Write a name, or omit it.")]
    [InlineData(""",{"type": "coin", "x": 8, "y": 0, "name": "north (2)"}""", "is named 'north (2)', which ends in a number in parentheses")]
    [InlineData(""",{"type": "coin", "x": 8, "y": 0, "rotation": 1e39}""", "not finite")]
    [InlineData(""",{"type": "coin", "x": 8, "y": 0, "scrollFactor": [0.5, 1, 2]}""", "entities[1] has a scrollFactor of 3 components")]
    [InlineData(""",{"type": "coin", "x": 8, "y": 0, "tint": "#80ffffff0"}""", "entities[1] has a tint of \"#80ffffff0\", which is not a colour. Write it as \"#rrggbb\" or as \"#rrggbbaa\"")]
    [InlineData(""",{"type": "coin", "x": 8, "y": 0, "scale": [2]}""", "scale of 1 components")]
    [InlineData(""",{"type": "coin", "x": 8, "y": 0, "scale": [0, 1]}""", "which is not a scale")]
    public void Parse_RefusesAMalformedEntryWithTheDefectNamed(string entities, string expected)
    {
        SceneDocumentFormatException error = Assert.Throws<SceneDocumentFormatException>(
            () => SceneDocument.Parse(DocumentText(entities)));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    // A member name reads as the name it spells, escaped or not and however long, and an escaped declared field
    // stays that field.
    [Fact]
    public void Parse_ReadsAnEscapedMemberNameAsTheNameItSpells()
    {
        string longName = new('k', 200);
        SceneDocument document = SceneDocument.Parse($$"""{"entities": [{"type": "coin", "\u0078": 8, "sp\u0065ed": 1, "{{longName}}": 2}]}""");

        Assert.Equal(8f, document.Entries[0].Spawn.Position.X);
        Assert.Equal(["speed", longName], document.Entries[0].Members!.Value.EnumerateObject().Select(static member => member.Name));
    }

    // Whichever value won, the other would be lost without a word.
    [Theory]
    [InlineData("""{"size": [1, 1], "size": [2, 2], "entities": []}""", "size")]
    [InlineData("""{"entities": [{"type": "coin"}], "entities": []}""", "entities")]
    [InlineData("""{"entities": [{"type": "coin", "x": 1, "x": 2}]}""", "x")]
    [InlineData("""{"entities": [{"type": "coin", "value": 1, "value": 2}]}""", "value")]
    [InlineData("""{"entities": [{"type": "coin", "gate": {"open": true, "open": false}}]}""", "open")]
    public void Parse_RefusesARepeatedKey_AtAnyDepth(string json, string key)
    {
        SceneDocumentFormatException error = Assert.Throws<SceneDocumentFormatException>(() => SceneDocument.Parse(json));

        Assert.Contains($"'{key}'", error.Message, StringComparison.Ordinal);
    }

    // An editor saved in another encoding writes a byte that begins no UTF-8 character.
    [Fact]
    public void Parse_RefusesAFileThatIsNotUtf8()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes("""{"entities": [{"type": "coin", "sp?ed": 1}]}""");
        utf8[Array.IndexOf(utf8, (byte)'?')] = 0xE9;

        SceneDocumentFormatException error = Assert.Throws<SceneDocumentFormatException>(() => SceneDocumentJson.Read(utf8));

        Assert.Contains("Save the file as UTF-8", error.Message, StringComparison.Ordinal);
    }

    // The schema states the form as a pattern, and the document reads it by hand. An id is never a bare number.
    [Theory]
    [InlineData("lamp", true)]
    [InlineData("rt-55j", true)]
    [InlineData("shaft-2-left", true)]
    [InlineData("", false)]
    [InlineData("41", false)]
    [InlineData("Lamp", false)]
    [InlineData("lamp_2", false)]
    [InlineData("-lamp", false)]
    [InlineData("lamp-", false)]
    [InlineData("north--lamp", false)]
    [InlineData("lämp", false)]
    public void Parse_TakesAnIdOfTheFormTheSchemaStates(string id, bool taken)
    {
        string document = DocumentText($$""",{"id": "{{id}}", "type": "coin"}""");

        Assert.Equal(taken, Regex.IsMatch(id, SceneDocumentEntry.IdPattern));
        if (taken)
        {
            Assert.Equal(id, SceneDocument.Parse(document).Entries[1].Id);
        }
        else
        {
            SceneDocumentFormatException error = Assert.Throws<SceneDocumentFormatException>(() => SceneDocument.Parse(document));
            Assert.EndsWith($"has id \"{id}\", which is not an id. Write lower-case words joined by hyphens, as \"north-door\", or omit it.", error.Message, StringComparison.Ordinal);
        }
    }

    // The document model's refusal reaches an author as the defect and its fix, with no argument name appended.
    [Fact]
    public void Parse_RefusesADuplicateIdWithTheDefectAlone()
    {
        SceneDocumentFormatException error = Assert.Throws<SceneDocumentFormatException>(
            () => SceneDocument.Parse(DocumentText(""",{"id": "first", "type": "coin", "x": 8, "y": 0}""")));

        Assert.Equal("entities[1] ('coin' at (8, 0)) has id \"first\", which an earlier entry has. Give every entry a unique id.", error.Message);
    }

    // Each finite value is accepted, however large their sum.
    [Fact]
    public void Constructor_AcceptsLargeFinitePlacements()
    {
        SceneDocument document = new([new SceneDocumentEntry("coin", new EntitySpawn(new Vector2(2e38f, 2e38f)) { ScrollFactor = new Vector2(3e38f, 3e38f) })]);

        Assert.Equal(new Vector2(2e38f, 2e38f), document.Entries[0].Spawn.Position);
    }

    [Theory]
    [InlineData(float.NaN, 0f)]
    [InlineData(0f, float.PositiveInfinity)]
    public void Constructor_RejectsANonFiniteEntityPosition(float x, float y)
    {
        ArgumentException error = Assert.Throws<ArgumentException>(
            () => new SceneDocument([new SceneDocumentEntry("coin", new EntitySpawn(new Vector2(x, y)))]));

        Assert.Contains("not finite", error.Message, StringComparison.Ordinal);
    }

    // An importer's member named for a reserved key would be written twice.
    [Fact]
    public void Constructor_RejectsAMemberNamedForAReservedKey()
    {
        JsonElement members = JsonDocument.Parse("""{ "x": 4 }""").RootElement;

        ArgumentException error = Assert.Throws<ArgumentException>("members", () => new SceneDocumentEntry("coin", members));

        Assert.Contains("'x', which the format reserves for the entry", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[1]")]
    [InlineData("null")]
    [InlineData("""{"gate": {"open": true, "open": false}}""")]
    public void MembersTheReaderRefuses_AreRefusedAsTheyAreHandedIn(string json)
    {
        JsonElement members = JsonDocument.Parse(json).RootElement;

        Assert.Throws<ArgumentException>("members", () => new SceneDocumentEntry("coin", members));
        Assert.Throws<ArgumentException>("members", () => new SceneDocument([], members));
    }
}
