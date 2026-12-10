using System.Numerics;
using Capsule.Input;
using Capsule.Rendering;

namespace Capsule.UI;

public sealed partial class FocusNavigator
{
    // Scans the press actions once in priority order for the first mouse click and the first non-mouse press.
    // Stopping at the first non-mouse press ensures a later click can never outrank it, and a click over empty
    // space falls through to that non-mouse press.
    private void ReadPresses(InputState input, out InputAction? mousePress, out InputAction? keyPress)
    {
        mousePress = null;
        keyPress = null;

        foreach (InputAction action in _presses)
        {
            if (mousePress is null && input.WasPressed(action, mouse: true))
            {
                mousePress = action;
            }

            if (input.WasPressed(action, mouse: false))
            {
                keyPress = action;

                return;
            }
        }
    }

    // Raises one adjust per whole notch the wheel turned over the focused adjusting item. A turn
    // anywhere else clears the notches it had gathered.
    private void Wheel(InputState input)
    {
        Vector2 scroll = input.Scroll;

        if (scroll == Vector2.Zero)
        {
            return;
        }

        // A handler earlier in the step may have stopped this navigator reading, and the turn is dropped with the rest.
        if (!Reading || Focused is not { Adjusts: { } axis } item || !Reachable(item) || !Pointable(item) ||
            !ClipRect.Admits(item.Entity!, input.Pointer) || !item.Bounds.Contains(input.Pointer))
        {
            _notches = 0f;

            return;
        }

        _notches += scroll.Y + (axis == Axis.Horizontal ? scroll.X : 0f);

        int whole = (int)_notches;
        _notches -= whole;

        int step = Math.Sign(whole);

        for (int i = 0; i < Math.Abs(whole) && Reading && ReferenceEquals(Focused, item) && Reachable(item); i++)
        {
            Adjust(item, step);
        }
    }

    // Whether the pointer can reach the item: it is on a screen entity on the screen layer.
    private static bool Pointable(Focusable item) => item.Entity is ScreenEntity { Space: RenderSpace.Screen };

    // Returns the first screen item containing the pointer, or null. World items are skipped, because
    // the pointer is in canvas pixels and their bounds are in world units. A clip above an item cuts
    // it from the pointer where it cuts it from view, and a direction still reaches it.
    private Focusable? Under(Vector2 pointer)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            Focusable item = _items[i];

            if (Reachable(item) && Pointable(item) && ClipRect.Admits(item.Entity!, pointer) && item.Bounds.Contains(pointer))
            {
                return item;
            }
        }

        return null;
    }
}
