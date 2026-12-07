using Capsule.Audio;
using static Capsule.Tests.Audio.VorbisFixtures;

namespace Capsule.Tests.Audio;

// How the decoder reads the Ogg container and places samples on its timeline. The hand-built stream's
// blocks are 256 frames, and each audio packet after the first adds 128 frames.
public sealed class VorbisStreamTests
{
    private static readonly byte[] Silent = AudioPacket(mode: 0);

    // A file of two logical streams, one chained after the other or interleaved page by page, is
    // refused, and so is a page that fails its checksum when the build loads the file.
    [Theory]
    [InlineData("chained", "more than one logical stream")]
    [InlineData("interleaved", "more than one logical stream")]
    [InlineData("damaged", "fails the checksum")]
    [InlineData("truncated", "truncated")]
    public void AFileThatIsNotOneWholeStream_IsRefused(string shape, string defect)
    {
        byte[] loop = Read("loop.ogg");
        byte[] other = Read("many-pages.ogg");
        int[] pages = PageOffsets(loop);
        byte[] file = shape switch
        {
            "chained" => [.. loop, .. other],
            "interleaved" => [.. loop[..pages[3]], .. other[..PageOffsets(other)[1]], .. loop[pages[3]..]],
            "damaged" => [.. loop[..(pages[3] + 100)], (byte)(loop[pages[3] + 100] ^ 0xFF), .. loop[(pages[3] + 101)..]],
            _ => loop[..(pages[3] + 100)],
        };

        InvalidDataException refused = Assert.Throws<InvalidDataException>(() => Load(file, verify: true));
        Assert.Contains(defect, refused.Message, StringComparison.Ordinal);
    }

    // The first and last pages' granule positions trim the timeline (Vorbis I appendix A.2). Granule
    // positions run offset from the timeline by however far the first page's falls short of it, which
    // trims that many frames from the start. On a stream of one page the shortfall trims the end. A last
    // page's granule cuts the end whether or not the page carries the end-of-stream flag, which only the
    // build requires.
    [Theory]
    [InlineData(256, 640, 0x04, 0, 640)]
    [InlineData(156, 540, 0x04, 100, 640)]
    [InlineData(256, 600, 0x00, 0, 600)]
    [InlineData(256 + 1000, 640 + 1000, 0x04, 0, 640)]
    [InlineData(-1, 540, 0x04, 0, 540)]
    public void GranulePositions_TrimTheTimeline(long firstGranule, long lastGranule, byte lastFlags, long start, long end)
    {
        byte[] file = firstGranule < 0
            ? ThreeModeStream(lastGranule, Silent, Silent, Silent, Silent, Silent, Silent)
            : Paged(firstGranule, [Silent, Silent, Silent], Page(1, 3, lastFlags, lastGranule, Silent, Silent, Silent));

        VorbisClip clip = Load(file, verify: lastFlags == 0x04);
        using VorbisDecoder decoder = clip.Open();

        Assert.Equal((start, end), (clip.StartFrame, clip.EndFrame));
        Assert.Equal(end - start, ReadToEnd(decoder).Length);
    }

    // A start trim reaches no further than the end of the second packet, where the first samples end.
    [Fact]
    public void AStartTrimPastTheFirstSamples_IsRefused()
    {
        byte[] file = Paged(256 - 129, [Silent, Silent, Silent], Page(1, 3, 0x04, 640 - 129, Silent, Silent, Silent));

        Assert.Throws<InvalidDataException>(() => Load(file));
    }

    // A page between the first and the last whose granule position disagrees with its packets means a
    // page was lost, which the build refuses.
    [Fact]
    public void AMiddlePageWhoseGranuleDisagrees_FailsTheBuildsLoad()
    {
        byte[] file = Paged(256, [Silent, Silent, Silent], Page(1, 3, 0, 500, Silent, Silent), Page(1, 4, 0x04, 768, Silent));

        Assert.NotNull(Load(file));
        Assert.Throws<InvalidDataException>(() => Load(file, verify: true));
    }

    // A last granule position as large as a granule can be trims nothing, however far the first page's
    // offset moves it. It neither overflows nor wraps the clip's length.
    [Fact]
    public void TheLargestLastGranulePosition_TrimsNothingAndNeverOverflows()
    {
        byte[] file = Paged(127, [Silent, Silent], Page(1, 3, 0x04, long.MaxValue, Silent));

        VorbisClip clip = Load(file, verify: true);

        Assert.Equal((1, 256), (clip.StartFrame, clip.EndFrame));
    }

    // A first page holding only the packet that primes the overlap says nothing of a start trim. The
    // next page's granule position, 100 frames short of its packets' end, trims the start.
    [Fact]
    public void APageOfOnlyThePrimingPacket_LeavesTheStartTrimToTheNextPage()
    {
        byte[] file = Paged(0, [Silent], Page(1, 3, 0, 28, Silent), Page(1, 4, 0x04, 284, Silent, Silent));

        VorbisClip clip = Load(file, verify: true);

        Assert.Equal((100, 384), (clip.StartFrame, clip.EndFrame));
    }

    // A stream starting 1000 frames into its timeline primes on a page of its own. Its one page of
    // samples, 48 frames short of where its packet ends from there, trims the end.
    [Fact]
    public void APrimingPageOfAStreamStartingPastZero_PlacesTheEndTrimOfItsOnePageOfSamples()
    {
        byte[] file = Paged(1000, [Silent], Page(1, 3, 0x04, 1080, Silent));

        VorbisClip clip = Load(file, verify: true);

        Assert.Equal((0, 80), (clip.StartFrame, clip.EndFrame));
    }

    // -1 is the one negative granule position Ogg allows, and it means none. Any other is refused, and so
    // is one below an earlier page's, the build's load or not.
    [Fact]
    public void ANegativeOrDecreasingGranulePosition_IsRefused()
    {
        InvalidDataException negative = Assert.Throws<InvalidDataException>(() => Load(ThreeModeStream(-2, Silent, Silent)));
        InvalidDataException decreasing = Assert.Throws<InvalidDataException>(() => Load(Paged(1000, [Silent], Page(1, 3, 0x04, 900, Silent))));

        Assert.Contains("granule position of -2", negative.Message, StringComparison.Ordinal);
        Assert.Contains("granule position of 900 after one of 1000", decreasing.Message, StringComparison.Ordinal);
    }

    // The build requires what an encoder always writes: a granule position on every page that finishes a
    // packet, and the end-of-stream flag on the last page only.
    [Theory]
    [InlineData(-1, 0x04, "without a granule position")]
    [InlineData(384, 0x00, "ends without the Ogg page that ends its stream")]
    public void APageBoundaryTheEncoderWouldNotWrite_FailsTheBuildsLoad(long middleGranule, byte lastFlags, string defect)
    {
        byte[] file = Paged(256, [Silent, Silent, Silent], Page(1, 3, 0, middleGranule, Silent), Page(1, 4, lastFlags, 512, Silent));

        Assert.NotNull(Load(file));
        InvalidDataException refused = Assert.Throws<InvalidDataException>(() => Load(file, verify: true));
        Assert.Contains(defect, refused.Message, StringComparison.Ordinal);
    }

    // With 33 modes the mode takes six bits, and a one-byte packet ends inside a long block's two window
    // flags. Such a packet is cut short in its header and adds no samples.
    [Fact]
    public void APacketEndingInsideItsWindowFlags_AddsNoSamples()
    {
        byte[] whole = [0, 0];

        VorbisClip clip = Load(ModeStream(33, longModes: true, 10_000, whole, whole, [0], whole));

        Assert.Equal(3, clip.PacketCount);
    }

    // A packet that is not audio, or names a mode the setup lacks, or is empty, adds no samples.
    [Theory]
    [InlineData(new byte[] { 0x01 })]
    [InlineData(new byte[] { 0b0110 })]
    [InlineData(new byte[0])]
    public void APacketWithNoAudio_AddsNoSamples(byte[] skipped)
    {
        VorbisClip clip = Load(ThreeModeStream(10_000, Silent, Silent, skipped, Silent, Silent));

        Assert.Equal(4, clip.PacketCount);
        Assert.Equal(3 * 128, clip.Frames);
    }

    // Damage under a valid checksum, as a faulty encoder writes, never escapes as anything but the
    // decoder's refusal. A packet it spoils decodes as the format's end of packet says, and the decode
    // runs to the end. Each trial rewrites bytes of one page and seals it again.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void DamageInsideASealedPage_DecodesOrIsRefused(int seed)
    {
        byte[] original = Read("many-pages.ogg");
        int[] pages = [.. PageOffsets(original), original.Length];
        Random random = new(seed);

        for (int trial = 0; trial < 40; trial++)
        {
            byte[] file = [.. original];
            int page = trial % 3 == 0 ? 1 : random.Next(2, pages.Length - 1);
            int bodyStart = pages[page] + 27 + file[pages[page] + 26];
            for (int i = 0; i < 1 + random.Next(8); i++)
            {
                file[random.Next(bodyStart, pages[page + 1])] = (byte)random.Next(256);
            }

            Seal(file.AsSpan(pages[page], pages[page + 1] - pages[page]));

            VorbisClip clip;
            try
            {
                clip = Load(file, verify: true);
            }
            catch (InvalidDataException)
            {
                continue;
            }

            using VorbisDecoder decoder = clip.Open();
            Assert.Equal(clip.Frames * clip.Channels, ReadToEnd(decoder).Length);
        }
    }

    // The three-mode stream with the one-byte packets given on its first audio page, at granule position
    // first, then the later pages given. The first audio page's end-of-stream flag is cleared.
    private static byte[] Paged(long first, byte[][] firstPage, params byte[][] later)
    {
        byte[] file = [.. ThreeModeStream(first, firstPage), .. later.SelectMany(static page => page)];
        Span<byte> page = file.AsSpan(PageOffsets(file)[2], 27 + (2 * firstPage.Length));
        page[5] = 0;
        Seal(page);

        return file;
    }
}
