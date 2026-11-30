namespace Capsule.Assets;

// How straight RGBA texels become the premultiplied ones the engine draws. The runtime applies it to a
// PNG as it loads, and the build to a texture it compresses. Both then hold the same texels.
internal static class PremultipliedAlpha
{
    // Truncates each colour channel times a float alpha scale, in place.
    internal static void Apply(Span<byte> texels)
    {
        for (int index = 0; index < texels.Length; index += 4)
        {
            byte alpha = texels[index + 3];
            float scale = alpha / 255f;
            texels[index] = (byte)(texels[index] * scale);
            texels[index + 1] = (byte)(texels[index + 1] * scale);
            texels[index + 2] = (byte)(texels[index + 2] * scale);
        }
    }
}
