#pragma once

// How bright a colour looks, weighting green over red over blue as the eye does.
float Luminance(float3 color)
{
    return dot(color, float3(0.299, 0.587, 0.114));
}
