namespace Capsule.Rendering;

/// <summary>The edge of a frame a partial draw grows from.</summary>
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
}
