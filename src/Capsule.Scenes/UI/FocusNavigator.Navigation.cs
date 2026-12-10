using System.Numerics;
using Capsule.Input;
using Capsule.Rendering;

namespace Capsule.UI;

public sealed partial class FocusNavigator
{
    // Returns the first of up, down, left and right the step reports, or null. One walk serves both
    // edges: a press moves the focus and a hold drives the repeat counter.
    private Side? Direction(InputState input, bool pressed)
    {
        for (Side side = Side.Up; side <= Side.Right; side++)
        {
            InputAction action = side switch
            {
                Side.Up => _actions.Up,
                Side.Down => _actions.Down,
                Side.Left => _actions.Left,
                _ => _actions.Right,
            };

            if (pressed ? input.WasPressed(action) : input.IsHeld(action))
            {
                return side;
            }
        }

        return null;
    }

    // Returns the item `side` reaches from `from`: the neighbour it names for that side, falling back
    // to geometry when it names none. Returns null when the side is blocked or the chain ends without
    // a reachable item this navigator holds.
    private Focusable? Reached(Focusable from, Side side)
    {
        if (Named(from, side) is not { } named)
        {
            return Neighbour(from, Toward(side));
        }

        Focusable step = named;

        // The item count bounds the walk, because a longer chain must have revisited an item and a
        // cycle reaches nothing a shorter walk would not.
        for (int i = 0; i < _items.Count; i++)
        {
            if (ReferenceEquals(step, from) || !_items.Contains(step))
            {
                return null;
            }

            if (Reachable(step))
            {
                return step;
            }

            if (Named(step, side) is not { } next)
            {
                return null;
            }

            step = next;
        }

        return null;
    }

    private static Focusable? Named(Focusable item, Side side) =>
        side switch
        {
            Side.Up => item.Up,
            Side.Down => item.Down,
            Side.Left => item.Left,
            _ => item.Right,
        };

    private static Vector2 Toward(Side side) =>
        side switch
        {
            Side.Up => -Vector2.UnitY,
            Side.Down => Vector2.UnitY,
            Side.Left => -Vector2.UnitX,
            _ => Vector2.UnitX,
        };

    // Returns the reachable item `direction` reaches from `from`, or the wrap target when nothing lies that
    // way. An item lying that way and overlapping `from` across it ranks first, by the gap between their
    // edges, then by the nearer centre. Others rank by dot(direction, delta) / |delta|² between centres, which lets a near diagonal
    // beat a far aligned item. Ties go to list order, and the wrap target is the item farthest the other way.
    private Focusable? Neighbour(Focusable from, Vector2 direction)
    {
        Rect origin = from.Bounds;
        Vector2 axis = Vector2.Abs(direction);
        Vector2 across = new(axis.Y, axis.X);

        Focusable? best = null;
        bool bestInLine = false;
        float bestRank = 0f;
        float bestAlong = 0f;
        Focusable? wrap = null;
        float wrapDistance = 0f;

        foreach (Focusable item in Items)
        {
            if (ReferenceEquals(item, from) || !Reachable(item))
            {
                continue;
            }

            Rect bounds = item.Bounds;
            Vector2 delta = bounds.Center - origin.Center;
            float along = Vector2.Dot(direction, delta);

            if (along > 0f)
            {
                Vector2 extents = origin.Size + bounds.Size;
                bool inLine = MathF.Abs(Vector2.Dot(across, delta)) * 2f < Vector2.Dot(across, extents);

                // Higher ranks first. In line, the rank is the negated gap between edges, which overlapping items
                // share at zero and the nearer centre breaks. Out of line, it is the alignment score.
                float gap = along - (Vector2.Dot(axis, extents) * 0.5f);
                float rank = inLine ? -MathF.Max(0f, gap) : along / delta.LengthSquared();
                bool nearer = rank > bestRank || (inLine && rank == bestRank && along < bestAlong);

                if (best is null || (inLine && !bestInLine) || (inLine == bestInLine && nearer))
                {
                    best = item;
                    bestInLine = inLine;
                    bestRank = rank;
                    bestAlong = along;
                }
            }
            else if (along < 0f && (wrap is null || -along > wrapDistance))
            {
                wrap = item;
                wrapDistance = -along;
            }
        }

        return best ?? wrap;
    }

    private static Axis AxisOf(Side side) => side is Side.Left or Side.Right ? Axis.Horizontal : Axis.Vertical;

    private enum Side
    {
        Up,
        Down,
        Left,
        Right,
    }
}
