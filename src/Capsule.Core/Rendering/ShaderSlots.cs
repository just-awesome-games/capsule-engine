namespace Capsule.Rendering;

// The sprite fragment's slots, which the build compiles every shader to and the runtime binds by. Its uniform
// buffers hold the material's values, the scene globals, the picture's size and the texture regions. Its samplers
// read the sprite's texture, the light, the material's own textures from FirstMaterialTexture, and the picture
// after them.
internal static class ShaderSlots
{
    internal const int MaterialUniforms = 0;
    internal const int GlobalsUniforms = 1;
    internal const int ScreenUniforms = 2;
    internal const int RegionsUniforms = 3;

    internal const int SpriteTexture = 0;
    internal const int LightTexture = 1;
    internal const int FirstMaterialTexture = 2;
}
