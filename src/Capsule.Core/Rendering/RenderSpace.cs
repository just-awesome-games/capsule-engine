namespace Capsule.Rendering;

// Which of a frame's two ordered intent lists something is drawn on.
internal enum RenderSpace
{
    // World units, placed by the camera and culled against it. The default, and drawn first.
    World,

    // Canvas pixels from the canvas's top-left corner, Y-down, independent of the camera and culled against
    // FrameView.Canvas. Drawn over the world layer, or in its order under a screen root that sorts with the world.
    Screen,
}
