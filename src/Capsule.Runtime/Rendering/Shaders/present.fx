// Shows a pixel-perfect surface at a fractional scale as if each texel were first blown up to a block of the next
// whole scale and the blocks then filtered down. Pixels blend only within half a block pixel of the seam between two
// texels. One linear read, moved to where the filter gives that blend, does both steps.
float4 Fragment(SpritePixel pixel)
{
    float2 block = ceil(pixel.Size / pixel.TextureSize);
    float2 texel = pixel.UV * pixel.TextureSize;
    float2 seam = round(texel);
    float2 read = seam + clamp((texel - seam) * block, -0.5, 0.5);
    return Sample(SpriteTexture, read / pixel.TextureSize);
}
