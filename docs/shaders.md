# Shaders

After this page you can write a fragment shader, draw a renderer or a tile map with it, and share a value
across every material of a shader. Each type's XML docs hold its rules.

A shader is a fragment function the build wraps in the engine's sprite shader. The engine keeps the
vertex stage ([`vertex.hlsl`](../src/Capsule.Runtime/Rendering/Shaders/vertex.hlsl)), the pixel stage around
the fragment ([`pixel.hlsl`](../src/Capsule.Runtime/Rendering/Shaders/pixel.hlsl)), the batching, the tint,
the flash and the light. What a pixel becomes is the game's.

| Need | Piece |
| --- | --- |
| A fragment function | An `.fx` file under `Assets/`, named in code as a `CapsuleAssets` member |
| Code several shaders share | An `.fxh` file they `#include` |
| A shader with its parameter values | `Material` |
| One renderer drawn with it, or all of an entity's | `Renderer.Material`, `Entity.Material` |
| A value every material of a shader shares | `Scene.ShaderGlobals` |
| The picture already drawn behind a sprite | `SampleScreen` |
| The light at a pixel, for a shader that lights itself | `SampleLight`, `Entity.Unlit` and `Scene.Unlit` |

## The fragment

A shader declares its parameters and exactly one `float4 Fragment(SpritePixel pixel)`, which returns a
premultiplied colour:

```hlsl
float Amount;

float4 Fragment(SpritePixel pixel)
{
    float4 color = pixel.Texel * pixel.Tint;
    float grey = dot(color.rgb, float3(0.299, 0.587, 0.114));
    color.rgb = lerp(color.rgb, grey.xxx, Amount);
    return color;
}
```

| Name | What it is |
| --- | --- |
| `pixel.Texel` | The sprite's premultiplied texel. An `r8` texture reads `(v, v, v, v)`, a coverage mask the tint colours. |
| `pixel.Tint` | The sprite's premultiplied tint. |
| `pixel.UV` | The texture coordinate, which on an atlas page is the page's. |
| `pixel.TextureSize` | The sprite's texture size in texels, which for a packed sprite is its atlas page's. |
| `pixel.Position` | How far this pixel is from the quad's top-left corner, in the sprite's units. On a polygon, how far it is from the polygon's first point. |
| `pixel.Size` | The quad's size, in the sprite's units. Zero on a polygon. |
| `pixel.ScreenPosition` | Pixel centre on the current render target before presentation scaling, including any bars. The top-left pixel is (0.5, 0.5), with +y down. |
| `pixel.ScreenUV` | The same position divided by the target's width and height. A screen effect lines up across sprites and layers drawn to that target. |
| `pixel.WorldPosition` | The point drawn here in the layer's world units after interpolation and pixel snapping, with +y down. A scrolling layer uses its own camera and a screen layer uses canvas units. |
| `pixel.FromPivot` | How far this pixel is from where the frame's pivot lands, in the sprite's units with +y down. It turns with the sprite and does not mirror with a flip. Frames with whole-texel pivots drawn at one point and scale agree on it however each is trimmed, which lets one effect span every renderer of a figure. A tiled copy measures from its own top-left corner, and a polygon from its first point. |
| `Sample(texture, uv)` | Reads a texture parameter, named as declared, with (0, 0) and (1, 1) its own corners whether or not an atlas packed it. A coordinate past an edge reads the edge. An `r8` texture's value is in `.r`. A texture passed to a function of the shader's own cannot be sampled there. |
| `SampleSprite(uv)` | Reads the sprite's texture at another point. |
| `Texel(texture, xy)` | Reads the one texel at a whole coordinate of a texture parameter, counted from its own top-left corner. No sampling mixes it with a neighbour, and a coordinate past an edge reads the edge. |
| `TextureSize(texture)` | A texture parameter's own size in texels, named as declared. |
| `SampleScreen(offset)` | Reads the picture already drawn at this pixel, moved by `offset` in the sprite's units. |
| `SampleLight()` | Reads the light at this pixel, with alpha 1: the ambient where no light reaches, and white in a frame that lights nothing and on the screen layer. |

A parameter is a `float`, `float2`, `float3`, `float4` or `Texture2D` declared at file scope. Names
starting with `Capsule` are the engine's. A fragment reads a texture only through `Sample`, `Texel` and
`TextureSize`, and the build refuses `Load`, `GetDimensions` and indexing, which would read an atlas
page in place of a texture packed onto it.

## Sharing code

Code several shaders share goes in an `.fxh` file, which each includes by a path relative to itself:

```hlsl
// Shaders/luminance.fxh
#pragma once

float Luminance(float3 color)
{
    return dot(color, float3(0.299, 0.587, 0.114));
}
```

```hlsl
// Shaders/grey.fx
#include "luminance.fxh"

float4 Fragment(SpritePixel pixel)
{
    float4 color = pixel.Texel * pixel.Tint;
    return float4(Luminance(color.rgb).xxx, color.a);
}
```

- An `.fxh` never compiles on its own and has no `CapsuleAssets` member. A path may climb with `..` but stays under
  `Assets/`, and spells the file's name as the disk does.
- Includes are read as a C preprocessor reads them. An `.fxh` that one shader can reach twice starts with
  `#pragma once`.
- A parameter an `.fxh` declares is a parameter of each shader including it, set on each one's materials. A shader
  declares one `SceneGlobals` block across all its files. One that includes a block declares no other.
- A function in an `.fxh` reads a texture by the parameter it declares, never one handed to it.
- An error reports the file and line it is in, and changing an `.fxh` rebuilds every shader including it.

## Drawing with it

A material an entity assigns after it has started preloads the shader and textures its class names from
`CapsuleAssets`. The entity declares from `CollectAssets` only what its code cannot show, such as a
material or a texture chosen by data ([`assets.md`](assets.md#loading-and-residency)). The generated `CapsuleBoot` hands the
host every shader the game ships, and the host compiles them before its first frame. A shader it was not handed compiles
as the first scene that holds it loads. A material never changes draw order. Lines, lights
and the debug overlay draw with the engine's own shader.

The stage multiplies a lit world sprite's fragment by the light at its pixel ([`rendering.md`](rendering.md#lighting)). A
shader that uses the light some other way, such as moving a texel along a palette, is drawn by an `Entity.Unlit` entity, or in a
`Scene.Unlit` scene, and calls `SampleLight` itself. The build compiles every shader with the multiply and without it, and a draw the
light does not multiply takes the form without. A shader that reads the picture compiles once.

## Reading the picture

A fragment that calls `SampleScreen` sees everything drawn before it, and its `ZIndex` decides what that is. A rect
below the actors shifts the background and leaves them whole. A rect over the world, on the screen layer, is an effect
on the whole frame:

```hlsl
float Rise;

float4 Fragment(SpritePixel pixel)
{
    float wave = sin((pixel.Position.y + Rise) * 0.4);
    return SampleScreen(float2(wave * 2.0, 0.0));
}
```

```csharp
Material ripple = new(CapsuleAssets.Shaders.RippleShader);
Add(new ColorRect(new Vector2(256f, 32f)) { Material = ripple });
```

- The engine copies the pixels a run of sprites can reach just before it draws. A frame that draws no such sprite, one
  off screen included, copies nothing.
- Sprites next to each other with one material share a copy and do not see each other. Anything drawn between them
  starts a new copy.
- A read more than 64 units past its sprite repeats the edge of the copy.
- The picture a world material reads is already lit, and the stage does not multiply its fragment by the light again.
- A canvas declared apart from the render resolution draws the screen layer on the window, where a read shows nothing.

## Scene globals

A shader declares a value every material shares in a `cbuffer SceneGlobals` block, and the scene sets
it:

```hlsl
cbuffer SceneGlobals
{
    float3 WorldAdd;
};
```

```csharp
Scene.ShaderGlobals.Set("WorldAdd", new Vector3(0.4f, 0.4f, 0.4f));
```

Each scene owns its globals.
