# UI

After this page you can lay out panels and text on the screen layer and build a menu that the keys, a
pad and the pointer all drive. Each type's XML docs hold its rules.

The screen layer is in canvas pixels and draws over the world, or among it from a root that sets
`ScreenEntity.SortsWithWorld` ([`rendering.md`](rendering.md#two-layers-and-draw-order)). The same rects
stand in the world under a plain entity. Capsule
places rects, lines them up, clips and scrolls them, and moves a focus between items. What an item
looks like when focused, and what pressing it does, are the game's. Capsule ships no stock widgets. A
meter, a slider or a scroll bar is a few sprites the game sizes from a value, and the sample's
[`UI/`](../samples/MinimalGame/src/MinimalGame.Game/UI/) folder builds all three.

| Need | Piece |
| --- | --- |
| A rect placed on the canvas or in a parent | `ScreenEntity`, with `Anchor`, `Size` and `Padding` as `Insets` |
| A rect standing at a point in the world, such as a name plate or a speech bubble | `ScreenEntity` under a plain entity |
| Children in a row, a column or a grid | `BoxContainer`, `GridContainer` |
| Children in rows that wrap, such as button prompts | `FlowContainer` |
| A list longer than its frame | `ScrollContainer` |
| A frame nothing draws or points past | `ClipRect` |
| A panel, a fill or a caption | `NineSlice`, `ColorRect`, `Label` |
| An item a menu can focus and press | `Focusable` |
| An item shown but passed over, such as a greyed option | `Focusable.Enabled` |
| A menu | `FocusNavigator`, driven by the game's `FocusActions` |
| One response to any item's press or adjust, such as a menu's sound | `FocusNavigator.Pressed`, `SecondaryPressed` and `Adjusted` |
| A slider dragged by the pointer | `Focusable.Dragged`, which hands a `PointerDrag` |
| A held direction that repeats | `FocusNavigator.RepeatDelay` and `RepeatInterval` |
| A column as wide as the widest text it can show | `Label.Measure`, given `Run.GetText` for a keyed text |
| A panel that fades or slides in and out | A `ValueTween<float>` on the panel ([`animation.md`](animation.md#tweens-and-timers)) |

## Layout

A `ScreenEntity` sits at its `Anchor` and offset in the slot its parent gives it, or in the canvas for a
root. A resized canvas or parent moves everything under it. A parent's slot is its rect inset by its
`Padding`. A `BoxContainer`, `GridContainer` or `FlowContainer` gives each child a cell.

Under a plain entity the slot is the point at that entity's origin, and the `Anchor` picks the point of the
rect that stands there: `Anchor.Bottom` stands a prompt on it. Under a plain root the tree draws in the
world, in world units, and moves, snaps, sorts and zooms with the entity it stands on, a whole number of
units from it. Text and panels then follow their speaker on every frame, where a rect placed on the canvas
from `Camera.WorldToCanvas` trails the scrolling view. A tree in the world takes no clip, and the pointer
reaches none of its items.

A rect fits what it holds. A caption sizes its button in any language, on any device and after any
rebind, with no game code. Its `Label`, and a `ColorRect` or `NineSlice` given a size, set the rect's
extent, and a container's rect also fits its children. `Size` is the least extent and `MaxSize` the most,
and `Size` wins where they disagree. An axis the `Anchor` spans takes the span instead. A `ColorRect`,
`NineSlice`, `Label` or `Focusable` built without a size fills its entity's rect. A sprite draws by its own
pivot, and the rect fits it from its top-left corner to the far corner of the frame as drawn. An unflipped,
untiled frame pivoted at its top-left corner with no offset sizes the rect to itself.

Wrapped text takes the width its rect is given and asks for none. Under a `MaxSize` it asks for its
unwrapped width up to that bound, less the padding of the rects between. A tooltip then shrinks to a
short line and wraps a long one. The bound is the whole inside of the capped rect, which fits text alone
on its row. A rect's height is read at its width in the same step. A `FlowContainer` wraps its children
the same way: under a `MaxSize` or a capped ancestor it asks for its widest row, and its rows break again at
the width it takes.

A `ScrollContainer` grows the same way up to its `MaxSize`, clips its children, and moves them back by
`ContentOffset` on each axis their content overflows.

## Focus

A `FocusNavigator` built with only its actions gathers every `Focusable` under its entity when it starts,
and one focus then moves across every container beneath it. The pointer reaches only items on a
`ScreenEntity` on the screen layer, and never one a `ClipRect` cuts away. A prompt that owns the input, such as "press a
button", sets `FocusNavigator.Interactable` false while it waits
([`input.md`](input.md#rebind-at-a-settings-screen)).

A game declares its `FocusActions` once beside its other actions and hands them to every navigator. A
vertical menu of two buttons:

```csharp
public sealed class TitleScreen : Scene
{
    public TitleScreen()
    {
        BoxContainer menu = new(Axis.Vertical, Anchor.Center, Vector2.Zero) { Spacing = 4f };
        menu.Add(new FocusNavigator(GameInput.MenuFocus));
        Button(menu, "Start").Pressed += () => Run.RequestScene<PlayField>();
        Button(menu, "Quit").Pressed += () => Run.RequestExit();
        Add(menu);
    }

    private static Focusable Button(BoxContainer menu, string caption)
    {
        ScreenEntity button = new(Anchor.TopWide, Vector2.Zero) { Parent = menu, Size = new Vector2(88f, 16f) };
        Label label = new(BitmapFont.Default, caption) { HorizontalAlignment = HorizontalAlignment.Center };
        Focusable focus = new();
        focus.Focused += () => label.Color = ColorRgba.Gold;
        focus.Unfocused += () => label.Color = ColorRgba.White;
        button.Add(label);
        button.Add(focus);
        return focus;
    }
}
```

`GameInput.MenuFocus` is a `FocusActions` the game declares in its `GameInput` from its own up, down, left,
right and confirm actions ([`input.md`](input.md#declare-the-actions)):

```csharp
public static readonly FocusActions MenuFocus = new(MenuUp, MenuDown, MenuLeft, MenuRight, Confirm);
```
