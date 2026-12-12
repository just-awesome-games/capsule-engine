// Maps each texel's brightness onto a ramp from Shadow to Light. The scene sets the ramp, and every
// material drawing this shader in it shares that one palette. The light at the pixel brightens the texel
// before it is mapped, and a lit tile moves up the ramp and keeps to the palette. Its scene is unlit, and the
// light is read here instead of multiplying the ramp's colour.
#include "luminance.fxh"

cbuffer SceneGlobals
{
    float4 Shadow;
    float4 Light;
};

float4 Fragment(SpritePixel pixel)
{
    float4 color = pixel.Texel * pixel.Tint;
    float shade = Luminance(color.rgb * SampleLight().rgb) / max(color.a, 0.0001);
    // A pool of warmth at the centre of the view spans the seams between tiles.
    float2 distanceFromCentre = pixel.ScreenUV - 0.5;
    float warmth = 1.0 - dot(distanceFromCentre, distanceFromCentre);
    return lerp(Shadow, Light, saturate(shade * warmth)) * color.a;
}
