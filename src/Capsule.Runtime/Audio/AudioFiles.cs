using Capsule.Audio;
using Capsule.Runtime.Assets;

namespace Capsule.Runtime.Audio;

// Where a clip's shipped file is, how a resident clip's is read and how a streamed clip's is loaded.
// Separate from the store, which keeps resolution and its failure testable without a sound device.
internal static class AudioFiles
{
    private static readonly AssetFiles Files = new("Audio clip", "clip");

    // A resident clip's samples, decoded whole. Throws when the file is missing or malformed.
    internal static PcmAudio ReadResident(HostPlatform platform, in AudioClip clip)
    {
        if (clip.IsVorbis)
        {
            return DecodeVorbis(platform, clip);
        }

        byte[] file = ReadAll(platform, clip);

        return clip.ShippedExtension == AudioClip.Flac ? FlacDecoder.Decode(file, clip.Name) : PcmAudio.FromWav(file, clip.Name);
    }

    // A streamed clip's file, loaded whole and shared by every play of it, with one decoder pooled so
    // its first play allocates nothing. Throws when the file is missing or malformed.
    internal static StreamedClip LoadStreamed(HostPlatform platform, in AudioClip clip)
    {
        VorbisClip vorbis = LoadVorbis(platform, clip);
        vorbis.Open().Dispose();

        return new StreamedClip(_ => vorbis.Open());
    }

    // A short Ogg Vorbis clip held at 16 bits, the width a .wav effect is held at. A decoded peak past
    // full scale saturates.
    private static PcmAudio DecodeVorbis(HostPlatform platform, in AudioClip clip)
    {
        VorbisClip vorbis = LoadVorbis(platform, clip);
        short[] samples = new short[vorbis.Frames * vorbis.Channels];
        Span<float> decoded = stackalloc float[1024];
        using VorbisDecoder decoder = vorbis.Open();
        int at = 0;
        for (int read; (read = decoder.Read(decoded)) > 0;)
        {
            foreach (float sample in decoded[..read])
            {
                samples[at++] = (short)Math.Clamp(MathF.Round(sample * 32768f), short.MinValue, short.MaxValue);
            }
        }

        return new PcmAudio(samples, vorbis.Channels, vorbis.SampleRate);
    }

    private static VorbisClip LoadVorbis(HostPlatform platform, in AudioClip clip)
    {
        byte[] file = ReadAll(platform, clip);
        try
        {
            return VorbisClip.Load(file, file.Length, verify: false);
        }
        catch (InvalidDataException failure)
        {
            throw new InvalidDataException($"Audio clip '{clip.Name}' {failure.Message}", failure);
        }
    }

    private static byte[] ReadAll(HostPlatform platform, in AudioClip clip)
    {
        using Stream stream = Files.Open(platform, clip.Name, clip.ShippedExtension);
        if (stream.CanSeek)
        {
            byte[] file = new byte[stream.Length];
            stream.ReadExactly(file);

            return file;
        }

        using MemoryStream copy = new();
        stream.CopyTo(copy);

        return copy.ToArray();
    }
}
