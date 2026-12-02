// The paused room behind the menu, drained of most of its colour and dimmed, and faded in by its tint.
#include "luminance.fxh"

float4 Fragment(SpritePixel pixel)
{
    float4 room = SampleScreen(float2(0.0, 0.0));
    float shade = Luminance(room.rgb);
    return float4(lerp(shade.xxx, room.rgb, 0.25) * 0.45, 1.0) * pixel.Tint;
}
