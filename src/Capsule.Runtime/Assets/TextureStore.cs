using System.Numerics;
using Capsule.Assets;
using Capsule.Diagnostics;
using Capsule.Rendering;
using Capsule.Runtime.Gpu;
using Capsule.Runtime.Rendering;

namespace Capsule.Runtime.Assets;

// A resolved handle: the texture to sample and where the handle's texel (0, 0) is on it. Offsets are
// zero for a texture served from its own file, and the page's offset for one the build packed.
internal readonly record struct TextureSlice(SampledTexture Texture, int OffsetX, int OffsetY);

// A texture a material reads, on the texture bound for it: where its (0, 0) sits and how far it spans, both
// as fractions of that texture, and its own size in texels.
internal readonly record struct MaterialTexture(SampledTexture Texture, Vector4 Region, Vector2 Texels)
{
    // A texture bound as itself.
    internal static MaterialTexture Whole(SampledTexture texture) =>
        new(texture, new Vector4(0f, 0f, 1f, 1f), new Vector2(texture.Texture.Width, texture.Texture.Height));
}

// A texture on the device and the sampler its asset config asks for, or null to sample as the draw
// does. Every file the store loads has one. The engine's own textures and render targets have none.
internal sealed class SampledTexture(GpuTexture texture, GpuSampler? sampler = null) : IDisposable
{
    internal GpuTexture Texture { get; } = texture;

    internal GpuSampler? Sampler { get; } = sampler;

    internal bool Disposed { get; private set; }

    public void Dispose()
    {
        Texture.Dispose();
        Disposed = true;
    }
}

// The textures owned by the current scene, preloaded where declared and otherwise loaded on first
// draw. Every upload lands in a frame's copy pass: a texture created outside one keeps its texels until
// the next. Residency is per file. A packed handle's file is its page, which loads once for any member and
// stays while any member of the incoming scene wants it.
internal sealed class TextureStore : IDisposable
{
    // The texel bytes a prefetch uploads a frame, in whole rows of one page. Lower it if upload frames
    // show in intervalMs max, and raise it if prefetched pages are not ready by their boundary.
    private const long UploadBytesPerFrame = 4 * 1024 * 1024;

    private static readonly AssetFiles Files = new("Texture", "handle");

    private readonly SceneAssetStore<TextureHandle, SampledTexture> _textures;
    private readonly TextureMap _map;
    private readonly HostPlatform _platform;
    private readonly GpuDevice _device;

    // The textures created outside a copy pass, uploaded in the next frame's.
    private readonly List<(TextureUpload Upload, SampledTexture Texture)> _deferred = [];

    // The frame's copy pass while a pump runs in it.
    private GpuCopyPass? _copy;

    internal TextureStore(GpuDevice device, TextureSamplers samplers, HostPlatform platform)
    {
        _device = device;
        _platform = platform;
        _map = TextureMap.Load(platform);
        if (_map.Compressed is { } compressed && !device.Samples(GpuTextureFormat.Bc7RgbaUnorm))
        {
            throw new InvalidOperationException(
                $"This GPU cannot sample BC7 textures, and the game ships '{compressed}' as one. Set \"compression\": false in the config of every texture compressed as \"bc7\".");
        }

        _textures = new(Decode, UploadBytesPerFrame);

        // Sprites blend premultiplied, and a straight-alpha texture would fringe dark along
        // every soft edge. A packed page ships straight like any other file. An r8 file's value is
        // coverage, which the sprite shader premultiplies itself.
        TextureUpload Decode(TextureHandle handle)
        {
            TextureFacts facts = _map.Facts(handle);
            using Stream file = Open(platform, handle);
            DecodedTexture texels = facts.Compression == TextureCompression.Bc7
                ? TextureDecoder.DecodeBlocks(file, handle.Name)
                : TextureDecoder.Decode(file, handle.Name, facts.SingleChannel);
            return new TextureUpload(this, texels, samplers.Get(facts.Sampling));
        }
    }

    // Missing preloads are decoded before the prior scene's textures are released.
    internal void ChangeScene(AssetCollection preloads, Action prepareRemainingAssets) =>
        _textures.ChangeScene(_map.Residency(preloads.Textures), prepareRemainingAssets);

    internal void Prefetch(AssetCollection preloads) => _textures.Prefetch(_map.Residency(preloads.Textures));

    // A texture of decoded's texels, sampled as the draw does, uploaded in the next frame's copy pass.
    // The store disposes decoded once it is uploaded.
    internal SampledTexture Create(DecodedTexture decoded) => new TextureUpload(this, decoded).Finish();

    // Uploads every texture created since the last frame, then spends the frame's upload budget on
    // prefetched pages, in the frame's copy pass.
    internal void Pump(GpuCopyPass copy)
    {
        _copy = copy;
        try
        {
            foreach ((TextureUpload upload, SampledTexture texture) in _deferred)
            {
                upload.Complete(texture.Disposed);
            }

            _deferred.Clear();
            _textures.Pump();
        }
        finally
        {
            _copy = null;
        }
    }

    // Loads on first use when the scene did not preload the handle.
    internal TextureSlice Get(in TextureHandle handle) =>
        _map.TryGet(handle, out AtlasSlot slot)
            ? new TextureSlice(Get(slot.Page, handle), slot.X, slot.Y)
            : new TextureSlice(Get(handle, handle), 0, 0);

    // The handle as a material reads it: its own file whole, or its page and where it sits there. Loads
    // on first use when the scene did not preload the handle.
    internal MaterialTexture GetForMaterial(in TextureHandle handle)
    {
        if (!_map.TryGet(handle, out AtlasSlot slot))
        {
            return MaterialTexture.Whole(Get(handle, handle));
        }

        SampledTexture page = Get(slot.Page, handle);

        return new MaterialTexture(page, slot.RegionOn(page.Texture.Width, page.Texture.Height), new Vector2(slot.Width, slot.Height));
    }

    // The handle's texels inside region as straight RGBA, row by row, decoded from its file or its
    // page. Residency is untouched. A caller outside the frame path can read any handle. Throws
    // when the file is missing, is compressed, or the region falls outside the handle's texels.
    internal byte[] ReadRegion(in TextureHandle handle, TextureRegion region) =>
        ReadRegion(_platform, _map, handle, region);

    internal static byte[] ReadRegion(HostPlatform platform, TextureMap map, in TextureHandle handle, TextureRegion region)
    {
        bool packed = map.TryGet(handle, out AtlasSlot slot);
        TextureHandle file = packed ? slot.Page : handle;
        if (map.Facts(file).Compression != TextureCompression.None)
        {
            throw new InvalidOperationException(
                $"'{handle.Name}' ships compressed, and its texels cannot be read back, as a cursor image's are. Set \"compression\": false in its config.");
        }

        using Stream stream = Open(platform, file);
        using DecodedTexture decoded = TextureDecoder.Decode(stream, handle.Name, map.Facts(file).SingleChannel);
        ReadOnlySpan<byte> source = decoded.Texels;

        // A packed texture's own size bounds the region. Its page holds other textures' texels around it.
        (int width, int height) = packed ? (slot.Width, slot.Height) : (decoded.Width, decoded.Height);
        int left = slot.X + region.X;
        int top = slot.Y + region.Y;
        if (region.X < 0 || region.Y < 0 || region.Width <= 0 || region.Height <= 0
            || region.X + region.Width > width || region.Y + region.Height > height)
        {
            throw new ArgumentOutOfRangeException(
                nameof(region),
                region,
                $"The region falls outside the {width} by {height} texels of '{handle.Name}'. Cut the sprite from inside its texture.");
        }

        byte[] texels = new byte[region.Width * region.Height * 4];
        if (decoded.BytesPerTexel == 1)
        {
            // An r8 texture as a plain draw shows it: white, with the value as its opacity.
            for (int row = 0; row < region.Height; row++)
            {
                for (int column = 0; column < region.Width; column++)
                {
                    int to = ((row * region.Width) + column) * 4;
                    texels[to] = texels[to + 1] = texels[to + 2] = 255;
                    texels[to + 3] = source[((top + row) * decoded.Width) + left + column];
                }
            }

            return texels;
        }

        int rowBytes = region.Width * 4;
        for (int row = 0; row < region.Height; row++)
        {
            int from = (((top + row) * decoded.Width) + left) * 4;
            source.Slice(from, rowBytes).CopyTo(texels.AsSpan(row * rowBytes, rowBytes));
        }

        TextureDecoder.Unpremultiply(texels);

        return texels;
    }

    // The handle's own file, relative to the publish root.
    internal static string RelativePathOf(in TextureHandle handle) => Files.RelativePathOf(handle.Name, handle.Extension);

    internal static Stream Open(HostPlatform platform, in TextureHandle handle) => Files.Open(platform, handle.Name, handle.Extension);

    // A deferred upload's texture belongs to its holder, and only its texels go here.
    public void Dispose()
    {
        foreach ((TextureUpload upload, SampledTexture _) in _deferred)
        {
            upload.Complete(discarded: true);
        }

        _deferred.Clear();
        _textures.Dispose();
    }

    private SampledTexture Get(in TextureHandle file, in TextureHandle drawn)
    {
        if (_textures.TryGet(file, out SampledTexture? texture))
        {
            return texture;
        }

        texture = _textures.Load(file);
        Log.Info($"'{drawn.Name}' loaded on first draw. Declare it to preload it");

        return texture;
    }

    // One decoded page on its way to the device, top rows first. It disposes its texels once every row
    // is uploaded, once the texture is discarded, or once creating or uploading it fails.
    internal sealed class TextureUpload(TextureStore store, DecodedTexture decoded, GpuSampler? sampler = null) : IPendingAsset<SampledTexture>
    {
        private GpuTexture? _texture;
        private int _rows;

        // Uploads whole rows of blocks. A compressed texture's block spans four texel rows.
        public bool Advance(ref long budget)
        {
            int rowBytes = decoded.Width * decoded.BytesPerTexel;
            int blockRows = GpuTexture.BlockRows(decoded.Format);
            int rows = (int)Math.Clamp(budget / rowBytes, 0, decoded.Height - _rows) / blockRows * blockRows;
            if (rows == 0)
            {
                return false;
            }

            Upload(rows);
            budget -= (long)rows * rowBytes;

            return _rows == decoded.Height;
        }

        // Inside a pump the remaining rows upload now. Outside one they wait for the next.
        public SampledTexture Finish()
        {
            try
            {
                SampledTexture texture = new(_texture ??= Create(), sampler);
                if (store._copy is null)
                {
                    store._deferred.Add((this, texture));
                }
                else
                {
                    Complete(discarded: false);
                }

                return texture;
            }
            catch
            {
                Discard();
                throw;
            }
        }

        public void Discard()
        {
            _texture?.Dispose();
            _texture = null;
            decoded.Dispose();
        }

        // Uploads the rows not yet on the device, unless the texture went first, and disposes the texels.
        internal void Complete(bool discarded)
        {
            try
            {
                if (!discarded && _rows < decoded.Height)
                {
                    Upload(decoded.Height - _rows);
                }
            }
            finally
            {
                decoded.Dispose();
            }
        }

        private GpuTexture Create() =>
            store._device.CreateTexture(new GpuTextureInfo(decoded.Format, GpuTextureUsage.Sampler, decoded.Width, decoded.Height));

        // Row slices, which cost less than one whole-texture upload of the page.
        private void Upload(int rows)
        {
            _texture ??= Create();
            int rowBytes = decoded.Width * decoded.BytesPerTexel;
            store._copy!.Value.UploadToTexture(_texture, 0, _rows, decoded.Width, rows, decoded.Texels.Slice(_rows * rowBytes, rows * rowBytes));
            _rows += rows;
        }
    }
}
