namespace Capsule.Rendering;

/// <summary>Where in a frame a partial draw grows from: one edge, or the middle of one axis.</summary>
public enum FillOrigin : byte
{
    /// <summary>The fill grows rightwards from the left edge.</summary>
    Left,

    /// <summary>The fill grows leftwards from the right edge.</summary>
    Right,

    /// <summary>The fill grows downwards from the top edge.</summary>
    Top,

    /// <summary>The fill grows upwards from the bottom edge.</summary>
    Bottom,

    /// <summary>The fill grows leftwards and rightwards from the middle of the frame's width, the same texels each way.</summary>
    CenterHorizontal,

    /// <summary>The fill grows upwards and downwards from the middle of the frame's height, the same texels each way.</summary>
    CenterVertical,
}
