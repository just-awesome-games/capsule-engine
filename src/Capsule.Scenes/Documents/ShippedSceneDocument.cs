using System.Buffers.Binary;
using System.IO.Compression;
using Capsule.Tiles;

namespace Capsule.Scenes;

// The form a scene document and each of its tile files ship in beside the executable: gzipped, a document as compact
// JSON and a tile file as its own Ship writes it. The authored form stays plain JSON. The gzip header carries a zero
// timestamp. The same file compresses to the same bytes on every build.
internal static class ShippedSceneDocument
{
    internal const string Extension = ".scene.json" + Compressed;

    // What every shipped file's name ends in, after its authored extension.
    internal const string Compressed = ".gz";

    // The folder of shipped content every file sits under, by its key.
    internal const string Folder = "assets";

    // The level trades build time for size. The reader inflates every level alike.
    internal static void Write(SceneDocument document, string path, CompressionLevel level) => Write(SceneDocumentJson.Write(document), path, level);

    internal static void Write(byte[] content, string path, CompressionLevel level)
    {
        using FileStream file = File.Create(path);
        using GZipStream compressed = new(file, level);
        compressed.Write(content);
    }

    // Reads the document shipped at key, and every tile map and tile set it uses, through open, which opens a file by its
    // path under the running game. Throws SceneDocumentFormatException naming the file that is malformed.
    internal static SceneDocument Read(string key, Func<string, Stream> open)
    {
        SceneDocument document = Read(PathOf(key), open, static json => SceneDocumentJson.Read(json));

        return new SceneDocument(document, TileFiles.Load(document.Entries, file => Read($"{Folder}/{file}{Compressed}", open, static content => content)));
    }

    // Where the document of key ships, below the running game.
    internal static string PathOf(string key) => $"{Folder}/{key}{Extension}";

    // What read makes of the file shipped at path, whose refusal names the file.
    private static T Read<T>(string path, Func<string, Stream> open, Func<byte[], T> read)
    {
        using Stream content = open(path);
        try
        {
            return read(Inflate(content));
        }
        catch (SceneDocumentFormatException exception)
        {
            throw new SceneDocumentFormatException($"{path}: {exception.Message}", exception);
        }
    }

    // Throws SceneDocumentFormatException when the file is not gzip. A document keeps the inflated bytes as the bytes of
    // its members. content is seekable, as shipped content is.
    internal static byte[] Inflate(Stream content)
    {
        byte[] json;
        try
        {
            // Sized from the trailer, which spares an honest document a growing buffer and a copy out of it.
            json = new byte[InflatedLength(content)];
            using GZipStream inflated = new(content, CompressionMode.Decompress);
            inflated.ReadExactly(json);

            // Reading on to the end checks the trailer's length and checksum against what inflated.
            if (inflated.ReadByte() >= 0)
            {
                throw new InvalidDataException("The document inflates past the length its trailer records.");
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException)
        {
            throw new SceneDocumentFormatException(
                "the shipped file is not valid gzip. Rebuild the game to ship it again.",
                exception);
        }

        return json;
    }

    // The inflated length a gzip trailer's last four bytes record, read without moving the stream. One
    // member under 4 GiB records it exactly, as Write's does. Deflate inflates at most 1032 bytes from
    // one, which refuses a length no data could back.
    private static int InflatedLength(Stream content)
    {
        const int HeaderAndTrailer = 18;
        const long MostInflatedPerByte = 1032;

        long start = content.Position;
        long compressed = content.Length - start;
        if (compressed < HeaderAndTrailer)
        {
            throw new InvalidDataException("The document is shorter than a gzip header and trailer.");
        }

        Span<byte> recorded = stackalloc byte[4];
        content.Position = content.Length - recorded.Length;
        content.ReadExactly(recorded);
        content.Position = start;

        uint length = BinaryPrimitives.ReadUInt32LittleEndian(recorded);
        if (length > Math.Min(compressed * MostInflatedPerByte, Array.MaxLength))
        {
            throw new InvalidDataException("The trailer records a length the document cannot inflate to.");
        }

        return (int)length;
    }
}
