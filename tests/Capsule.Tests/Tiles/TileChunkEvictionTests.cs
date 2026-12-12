using Capsule.Rendering;
using Capsule.Runtime.Assets;
using Capsule.Runtime.Rendering;

namespace Capsule.Tests.Tiles;

public sealed class TileChunkEvictionTests
{
    [Fact]
    public void AChunkDrawnBetweenEvictions_KeepsItsSlot()
    {
        using TileChunks chunks = new(checks: false);
        TextureSlice page = TileChunkTests.Slice(0, 0);
        TileChunkTests.Shifting source = new();
        TileChunks.Chunk Draw(int x)
        {
            TileRun run = new(source, x, 0, Cells: 1, Frames: 0, 0, 0, 1, 1);
            return chunks.Resolve(in run, ColorRgba.White, default, in page)!;
        }

        TileChunks.Chunk[] slots = new TileChunks.Chunk[64];
        for (int x = 0; x < slots.Length; x++)
        {
            if (x % 8 == 0)
            {
                chunks.BeginFrame();
            }

            slots[x] = Draw(x);
        }

        chunks.BeginFrame();
        Assert.Same(slots[0], Draw(64));
        Assert.Same(slots[1], Draw(1));

        // The last miss runs out of ties from the first frame and takes the next frame's oldest.
        for (int slot = 2; slot <= 8; slot++)
        {
            Assert.Same(slots[slot], Draw(64 + slot - 1));
        }

        Assert.Same(slots[1], Draw(1));
        Assert.Equal(64, chunks.Count);
    }
}
