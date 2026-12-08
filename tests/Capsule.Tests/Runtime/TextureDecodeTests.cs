using System.Security.Cryptography;
using Capsule.Assets;
using Capsule.Build.Textures;
using Capsule.Runtime.Assets;
using Capsule.Runtime.Gpu;
using Capsule.Tests.Build;

namespace Capsule.Tests.Runtime;

public sealed class TextureDecodeTests
{
    // The hashes are the premultiplied texels captured from each file. A changed hash is a visible change to every shipped texture.
    [Theory]
    [InlineData("alpha-ramp.png", 256, 6, "61DE40409A9BBE13A6E27012AED7EBF96F7B0F23E6EED86A89D8AD9C3B566207")]
    [InlineData("hd-atlas.png", 2048, 2048, "228A495AD750CE525CB57F728FD453091B3E092240B0A1A8089425FBAE61AA6E")]
    public void Decode_ReproducesTheCapturedTexels(string file, int width, int height, string sha256)
    {
        using Stream stream = File.OpenRead(Fixture(file));

        using DecodedTexture decoded = TextureDecoder.Decode(stream, file);

        Assert.Equal((width, height), (decoded.Width, decoded.Height));
        Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(decoded.Texels)));
    }

    // The build packs atlas pages from its own decode, and a texture that ships unpacked decodes here.
    // Both must hold the same texels: the build's RGBA premultiplied by truncation, or a greyscale
    // file's grey, which the build's RGBA decode repeats in each colour channel.
    // The 13-texel-wide RGB file decodes to rows SDL pads to no multiple of four.
    [Theory]
    [InlineData("alpha-ramp.png", false)]
    [InlineData("hd-atlas.png", false)]
    [InlineData("rgba", false)]
    [InlineData("rgb", false)]
    [InlineData("rgb with a transparent colour", false)]
    [InlineData("grey", false)]
    [InlineData("grey at 4 bits", false)]
    [InlineData("grey with alpha", false)]
    [InlineData("palette at 1 bit", false)]
    [InlineData("palette at 4 bits with alpha", false)]
    [InlineData("palette at 8 bits with alpha", false)]
    [InlineData("grey", true)]
    [InlineData("grey at 4 bits", true)]
    public void Decode_MatchesTheBuildsDecodeOfEveryKindOfPng(string kind, bool singleChannel)
    {
        byte[] png = kind.EndsWith(".png", StringComparison.Ordinal) ? File.ReadAllBytes(Fixture(kind)) : Generated(kind);
        Texels reference = PngReader.Rgba(png);
        byte[] expected = new byte[reference.Width * reference.Height * (singleChannel ? 1 : 4)];
        for (int texel = 0; texel < reference.Width * reference.Height; texel++)
        {
            int index = texel * 4;
            if (singleChannel)
            {
                expected[texel] = reference.Data[index];
                continue;
            }

            float scale = reference.Data[index + 3] / 255f;
            expected[index] = (byte)(reference.Data[index] * scale);
            expected[index + 1] = (byte)(reference.Data[index + 1] * scale);
            expected[index + 2] = (byte)(reference.Data[index + 2] * scale);
            expected[index + 3] = reference.Data[index + 3];
        }

        using DecodedTexture decoded = TextureDecoder.Decode(new MemoryStream(png), kind, singleChannel);

        Assert.Equal((reference.Width, reference.Height, singleChannel ? 1 : 4), (decoded.Width, decoded.Height, decoded.BytesPerTexel));
        Assert.True(expected.AsSpan().SequenceEqual(decoded.Texels), $"'{kind}' decodes to texels the build's decode does not.");
    }

    [Fact]
    public void Decode_RefusesAMalformedFileNamingTheTextureAndTheFix()
    {
        byte[] png = Generated("rgba");

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => TextureDecoder.Decode(new MemoryStream(png[..(png.Length / 2)]), "hero"));

        Assert.StartsWith("Texture 'hero' is not a PNG the decoder reads (", error.Message, StringComparison.Ordinal);
        Assert.EndsWith("Export it again as a PNG.", error.Message, StringComparison.Ordinal);
    }

    // A compressed texture ships as the build's DDS file and reaches the device as its blocks, never
    // decoded. A size short of whole blocks was padded by the build, and the file holds the padded size.
    [Fact]
    public void DecodeBlocks_ReadsTheBuildsDdsFile_AsItsBlocks()
    {
        byte[] texels = [.. Enumerable.Range(0, 6 * 5 * 4).Select(static i => (byte)(i * 7))];
        using MemoryStream file = new();
        DdsWriter.WriteBc7(new Texels(texels, 6, 5, 4), file);
        byte[] dds = file.ToArray();

        using DecodedTexture decoded = TextureDecoder.DecodeBlocks(new MemoryStream(dds), "sky");

        Assert.Equal((8, 8, GpuTextureFormat.Bc7RgbaUnorm), (decoded.Width, decoded.Height, decoded.Format));
        Assert.True(dds.AsSpan(dds.Length - 64).SequenceEqual(decoded.Texels));
    }

    [Fact]
    public void DecodeBlocks_RefusesAFileTheBuildDidNotWrite()
    {
        using MemoryStream file = new();
        DdsWriter.WriteBc7(new Texels(new byte[4 * 4 * 4], 4, 4, 4), file);
        byte[] dds = file.ToArray();

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => TextureDecoder.DecodeBlocks(new MemoryStream(dds[..^1]), "sky"));

        Assert.Equal("Texture 'sky' is not one level of BC7 blocks in a DDS file the build wrote. Rebuild the game.", error.Message);
    }

    // A decode the scene stops wanting while it runs finishes, then destroys its surface.
    [Fact]
    public void ADecodeDroppedInFlight_DestroysItsSurface()
    {
        using ManualResetEventSlim running = new();
        using ManualResetEventSlim release = new();
        DecodedTexture? decoded = null;
        using SceneAssetStore<TextureHandle, SampledTexture> store = new(
            _ =>
            {
                running.Set();
                release.Wait();
                decoded = TextureDecoder.Decode(new MemoryStream(Generated("rgba")), "dropped");
                return new TextureStore.TextureUpload(null!, decoded);
            },
            uploadBudget: 0);

        store.Prefetch([new TextureHandle("dropped", ".png")]);
        Assert.True(running.Wait(TimeSpan.FromSeconds(10)));
        store.Prefetch([]);
        release.Set();

        Assert.True(SpinWait.SpinUntil(() => decoded is { Released: true }, TimeSpan.FromSeconds(10)));
        Assert.Throws<ObjectDisposedException>(() => decoded!.Texels.Length);
    }

    private static string Fixture(string file) => Path.Combine(AppContext.BaseDirectory, "Runtime", "Fixtures", file);

    // Generated files at every colour type and the bit depths the build's authors export.
    private static byte[] Generated(string kind)
    {
        byte[] values = PngReaderTests.Values(8);
        byte[] palette = [.. Enumerable.Range(0, 256 * 3).Select(static i => (byte)((i * 97) + 13))];
        byte[] alphas = [.. Enumerable.Range(0, 200).Select(static i => (byte)(i * 37))];
        byte[] rgb = [.. values.SelectMany(static v => new[] { v, (byte)(255 - v), (byte)(v * 3) })];
        return kind switch
        {
            "rgba" => PngReaderTests.Png([.. values.SelectMany(static v => new[] { v, (byte)(255 - v), (byte)(v * 3), (byte)(v * 5) })], 6, 8, null, channels: 4),
            "rgb" => PngReaderTests.Png(rgb, 2, 8, null, channels: 3),

            // The colour of a value of 0 is transparent.
            "rgb with a transparent colour" => PngReaderTests.Png(rgb, 2, 8, null, channels: 3, transparency: [0, 0, 0, 255, 0, 0]),
            "grey" => PngReaderTests.Png(values, 0, 8, null),
            "grey at 4 bits" => PngReaderTests.Png(PngReaderTests.Values(4), 0, 4, null),
            "grey with alpha" => PngReaderTests.Png([.. values.SelectMany(static v => new[] { v, (byte)(v * 7) })], 4, 8, null, channels: 2),
            "palette at 1 bit" => PngReaderTests.Png(PngReaderTests.Values(1), 3, 1, palette[..6]),
            "palette at 4 bits with alpha" => PngReaderTests.Png(PngReaderTests.Values(4), 3, 4, palette[..48], transparency: alphas[..10]),

            // Indices past the last alpha are opaque.
            "palette at 8 bits with alpha" => PngReaderTests.Png(values, 3, 8, palette, transparency: alphas),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "No such generated PNG."),
        };
    }
}
