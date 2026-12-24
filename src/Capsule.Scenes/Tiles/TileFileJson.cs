using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Capsule.Assets;

namespace Capsule.Tiles;

// The file shapes the readers and the schemas take, mapped one to one onto the JSON. Every member is nullable where a
// reader must tell an omitted field from a present one.
[Description("A tile set: one sheet of tiles and the data they carry. Each cell of the sheet is a tile named by its number, counted from 0 left to right then top to bottom.")]
internal sealed class TileSetJson
{
    [JsonPropertyName(SchemaKeyConverter.Key)]
    [JsonConverter(typeof(SchemaKeyConverter))]
    public string? Schema { get; set; }

    [Description("The sheet's key and extension, as \"textures/ground.png\". Absent makes a set that draws nothing.")]
    public string? Texture { get; set; }

    [Description("The edge length of one tile, in texels and world units.")]
    [Required]
    [Range(1, int.MaxValue)]
    public int? TileSize { get; set; }

    [Description("How many cells wide the sheet is, which the build checks against the texture. Absent without a texture.")]
    [Range(1, int.MaxValue)]
    public int? Columns { get; set; }

    [Description("The tiles that carry data, each an object of its tile type's [Authorable] members. A number or a list of ranges, as \"0-63, 96-127\", gives those cells the data. Any other key names a tile of its own, which draws its \"cell\", \"frames\" or \"rules\".")]
    public JsonElement? Tiles { get; set; }
}

[Description("A tile map: one layer of tiles from one tile set.")]
internal sealed class TileMapJson
{
    [JsonPropertyName(SchemaKeyConverter.Key)]
    [JsonConverter(typeof(SchemaKeyConverter))]
    public string? Schema { get; set; }

    [Description("The tile set's path under Assets/, as \"tilesets/ground.tileset.json\". Absent on a map with nothing painted.")]
    public string? TileSet { get; set; }

    [Description("The map's width in tiles.")]
    [Required]
    [Range(1, int.MaxValue)]
    public int? Width { get; set; }

    [Description("The map's height in tiles.")]
    [Required]
    [Range(1, int.MaxValue)]
    public int? Height { get; set; }

    [Description("The painted cells in blocks of 16 by 16. Each key is a block's top-left cell as \"x,y\", both multiples of 16, ordered by y then x. Each value is 16 rows of 16 tiles separated by spaces. A tile is \".\" for none, or a tile's number or name, with \":x\" to mirror it left to right, \":y\" top to bottom, \":t\" to swap its axes first, or a combination as \":xy\". A block with nothing painted is absent.")]
    public OrderedDictionary<string, string?[]?>? Blocks { get; set; }
}

// A repeated key is refused, at any depth.
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    AllowDuplicateProperties = false)]
[JsonSerializable(typeof(TileSetJson))]
internal sealed partial class TileSetJsonContext : JsonSerializerContext;

// Apart from the set's, which a game always reads. A map's JSON stays out of a game that reads only shipped files.
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    AllowDuplicateProperties = false)]
[JsonSerializable(typeof(TileMapJson))]
internal sealed partial class TileMapJsonContext : JsonSerializerContext;
