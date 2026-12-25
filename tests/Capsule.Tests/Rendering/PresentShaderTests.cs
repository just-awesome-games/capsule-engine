using System.Numerics;
using Capsule.Rendering;
using Capsule.Runtime.Assets;
using Capsule.Runtime.Gpu;
using Capsule.Runtime.Rendering;
using Capsule.Tests.Runtime;

namespace Capsule.Tests.Rendering;

/// <summary>The shader a pixel-perfect surface reaches a fractional scale through, as a GPU draws it.</summary>
[Collection(SdlEventsCollection.Name)]
public sealed class PresentShaderTests(LightingFrameTests.Gpu gpu) : IClassFixture<LightingFrameTests.Gpu>
{
    private const int Width = 32;
    private const int Height = 28;

    // The shader shows what two passes would: the surface blown up to the next whole scale with the nearest texel,
    // and that filtered down to the window. A surface is opaque, and noise in its colours leaves no seam where an error could hide.
    [Theory]
    [InlineData(29)]
    [InlineData(90)]
    [InlineData(135)]
    [InlineData(180)]
    [InlineData(270)]
    public void AFractionalScale_ShowsTheSurfaceBlownUpAndFilteredDown(int windowHeight)
    {
        GpuDevice device = gpu.OrSkip();
        float scale = windowHeight / (float)Height;
        int whole = (int)MathF.Ceiling(scale);
        (int Width, int Height) window = ((int)MathF.Ceiling(Width * scale) + 4, windowHeight);
        Vector2 origin = new(2f, 0f);

        TextureSamplers samplers = new(device);
        using ShaderStore shaders = new(device, new ContentPlatform(AppContext.BaseDirectory), device.SwapchainFormat);
        shaders.LoadPresent();
        byte[] noise = new byte[Width * Height * 4];
        new Random(1).NextBytes(noise);
        for (int alpha = 3; alpha < noise.Length; alpha += 4)
        {
            noise[alpha] = 255;
        }

        using SampledTexture surface = new(device.CreateTexture(new GpuTextureInfo(GpuTextureFormat.R8G8B8A8Unorm, GpuTextureUsage.Sampler, Width, Height)));
        using SampledTexture blown = Target(device, Width * whole, Height * whole);
        using SampledTexture expected = Target(device, window.Width, window.Height);
        using SampledTexture shown = Target(device, window.Width, window.Height);
        using SpriteDrawList draws = new(device, shaders, samplers, surface);

        draws.Reset(reuse: false);
        draws.BeginPass(blown.Texture, null);
        draws.AddWhole(surface, Vector2.Zero, Vector2.Zero, new Vector2(whole), rotation: 0f, ColorRgba.White);
        draws.BeginPass(expected.Texture, ColorRgba.Black);
        draws.SetSampling(TextureSampling.Linear);
        draws.AddWhole(blown, origin, Vector2.Zero, new Vector2(scale / whole), rotation: 0f, ColorRgba.White);
        draws.BeginPass(shown.Texture, ColorRgba.Black);
        draws.SetSampling(TextureSampling.Linear);
        draws.SetMaterial(ShaderStore.Present);
        draws.AddWhole(surface, origin, Vector2.Zero, new Vector2(scale), rotation: 0f, ColorRgba.White);
        draws.Finish();

        using GpuReadback expectedTexels = device.CreateReadback(expected.Texture);
        using GpuReadback shownTexels = device.CreateReadback(shown.Texture);
        GpuCommandBuffer commands = device.AcquireCommandBuffer();
        GpuCopyPass upload = commands.BeginCopyPass();
        upload.UploadToTexture(surface.Texture, 0, 0, Width, Height, noise);
        draws.Upload(upload);
        upload.End();
        draws.Execute(commands);
        GpuCopyPass download = commands.BeginCopyPass();
        download.DownloadFromTexture(expected.Texture, expectedTexels);
        download.DownloadFromTexture(shown.Texture, shownTexels);
        download.End();
        commands.SubmitWatched();
        device.WaitForFrame();

        // Within the weights a GPU's filter rounds to, which each pass takes at its own coordinate.
        byte[] reference = Texels(expectedTexels);
        byte[] actual = Texels(shownTexels);
        Assert.Contains(reference, static channel => channel is not 0 and not 255);
        Assert.All(reference.Zip(actual), static pair => Assert.InRange(pair.Second, pair.First - 2, pair.First + 2));
    }

    // The engine embeds its stages only in its own formats. A platform with another loads each from the shipped
    // files, which here hold the device's own code under the platform's name for it.
    [Fact]
    public void APlatformsOwnFormat_LoadsTheEnginesStagesFromItsContent()
    {
        string embedded = gpu.OrSkip().ShaderFormat;
        using TempWorkspace workspace = new("capsule-format-");
        ContentPlatform platform = new(workspace.Root, "console");
        using GpuDevice device = new(driver: null, platform.ShaderFormat);

        FileNotFoundException missing = Assert.Throws<FileNotFoundException>(() => new ShaderStore(device, platform, device.SwapchainFormat));
        Assert.Equal("assets/capsule/vertex.console.shader", missing.FileName);

        foreach (string stage in (string[])["vertex", "sprite", "present"])
        {
            using Stream code = typeof(ShaderStore).Assembly.GetManifestResourceStream($"Capsule.Runtime.Rendering.Shaders.{stage}.{embedded}.shader")!;
            using FileStream shipped = File.Create(workspace.PathTo($"assets/capsule/{stage}.console.shader"));
            code.CopyTo(shipped);
        }

        using ShaderStore shaders = new(device, platform, device.SwapchainFormat);
        shaders.LoadPresent();
        Assert.NotNull(shaders.Pipeline(ShaderStore.Present, device.SwapchainFormat, lit: false));
    }

    private static SampledTexture Target(GpuDevice device, int width, int height) =>
        new(device.CreateTexture(new GpuTextureInfo(device.SwapchainFormat, GpuTextureUsage.Sampler | GpuTextureUsage.ColorTarget, width, height)));

    private static byte[] Texels(GpuReadback readback)
    {
        using MemoryStream png = new(readback.EncodePng());
        using DecodedTexture decoded = TextureDecoder.Decode(png, "frame");

        return decoded.Texels.ToArray();
    }
}
