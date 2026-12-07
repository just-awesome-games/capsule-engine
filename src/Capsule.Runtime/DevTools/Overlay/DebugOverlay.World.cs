using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Capsule.Rendering;
using Capsule.Runtime.DevTools.Recordings;
using Capsule.Runtime.Rendering;
using Capsule.Scenes;
using Capsule.Tiles;

namespace Capsule.Runtime.DevTools.Overlay;

// The world tools: the pointer line, picking, moving and framing the selection, and its highlight.
internal sealed partial class DebugOverlay
{
    // A camera following the entity or anything under it cuts with it. Closing shows no sweep. A replay
    // repeats a recorded move through this.
    internal static void MoveTo(Entity entity, Vector2 world)
    {
        entity.Teleport(entity.Parent is { } parent ? parent.WorldTransform.InverseTransformPoint(world) : world);

        Camera camera = entity.Scene.Camera;
        for (Entity? carried = camera.Subject; carried is not null; carried = carried.Parent)
        {
            if (ReferenceEquals(carried, entity))
            {
                camera.Teleport(camera.Subject!.WorldPosition + camera.FollowOffset);

                return;
            }
        }
    }

    // The entity the overlay is highlighting: the world entity whose panel is on top while the run is held.
    private Entity? Selection() =>
        _state != OverlayState.Closed
        && _pages[^1] is { Kind: PageKind.Entity, Subject: { } entity }
        && _panelRows.Holds(entity)
        && entity.Space == RenderSpace.World
            ? entity
            : null;

    // Hands the selection to the draws. The held scene emits too. A selection made before any step has no
    // draws yet.
    private void Highlight()
    {
        _draws.Selected = Selection();
        if (_draws.Selected is not null)
        {
            _draws.Emit();
        }
    }

    // A click selects the topmost entity drawn under the pointer, outermost first, and another on the same spot
    // the next one down from the selection. The pick replaces an entity panel on top.
    private void Pick(Vector2 window)
    {
        ForgetPointerOnSceneChange();
        if (_pointerWorld is not { } point)
        {
            return;
        }

        bool sameSpot = _lastPick is { } last && Vector2.Distance(last, window) <= SameSpotPixels;
        _lastPick = window;
        PickUnder(point);
        if (_picked.Count == 0)
        {
            SetStatus("Nothing is drawn here");

            return;
        }

        int next = sameSpot && Selection() is { } selected ? _picked.IndexOf(selected) + 1 : 0;
        Entity entity = _picked[next % _picked.Count];
        SetStatus(string.Empty);
        if (_pages[^1].Kind == PageKind.Entity)
        {
            Pop();
        }

        Open(entity);
    }

    // Asks the held frame for its attribution, which rebuilds it once, then reads what it draws at point.
    private void PickUnder(Vector2 point)
    {
        if (!ReferenceEquals(_scenes.DrawRuns, _drawRuns))
        {
            _scenes.DrawRuns = _drawRuns;
        }

        _picker.Pick(_scenes.View, CollectionsMarshal.AsSpan(_drawRuns), point, _pointerParallax, _picked);
    }

    // The pointer line names the entity on top, which a first click selects, and the cell of a tile map on top.
    private void ReadPointer()
    {
        if (_pointerWorld == _pointerReadAt && _pointerParallax == _pointerReadParallax && _scheduler.Tick == _pointerReadTick)
        {
            return;
        }

        _pointerReadAt = _pointerWorld;
        _pointerReadParallax = _pointerParallax;
        _pointerReadTick = _scheduler.Tick;
        Entity? under = null;
        (int X, int Y) cell = default;
        if (_pointerWorld is { } point)
        {
            PickUnder(point);
            under = _picked.Count > 0 ? _picked[0] : null;
            if (under is TileMap map)
            {
                cell = map.CellAt(ScrollLayout.InLayer(point, _pointerParallax, map.ScrollFactor, map.ScrollOffset));
            }
        }

        Scene.SetPointer(_pointerWorld, under, cell);
    }

    // The entity whose panel is on top moves to the world point last under the pointer, inside one stepped
    // tick. With no entity panel on top nothing moves.
    private void MoveSelection()
    {
        ForgetPointerOnSceneChange();
        if (_pages[^1] is not { Kind: PageKind.Entity, Subject: { } entity, Name: { } name } || !_panelRows.Holds(entity))
        {
            SetStatus("Move needs an entity. Open its panel from the Scene page");

            return;
        }

        if (entity.Space == RenderSpace.Screen)
        {
            SetStatus($"{name} is on the screen layer and has no world position");

            return;
        }

        if (_pointerWorld is not { } point)
        {
            SetStatus("Move needs a world point. Point at the world first");

            return;
        }

        // Set first. A failure the step reports replaces it.
        SetStatus(string.Create(CultureInfo.InvariantCulture, $"Moved {name} to {point.X:0.##}, {point.Y:0.##}"));
        _scheduler.Recorder?.Act(HostAct.Move(entity, point));
        StepGameReporting("Move", () => MoveTo(entity, point));
    }

    // The view flies to the union of the open entity's renderer and collider bounds, grown by a margin. An
    // entity with none is centred at the span the view has. The game's camera is not written.
    private void FrameSelection()
    {
        if (_pages[^1] is not { Kind: PageKind.Entity, Subject: { } entity, Name: { } name } || !_panelRows.Holds(entity))
        {
            SetStatus("Frame needs an entity. Open its panel from the Scene page");

            return;
        }

        if (entity.Space == RenderSpace.Screen)
        {
            SetStatus($"{name} is on the screen layer and has no world position");

            return;
        }

        if (SelectionBounds.TryUnion(entity, out Rect bounds))
        {
            Vector2 size = bounds.Size;
            _freeCamera.Frame(bounds.Position + (size / 2f), size * (1f + (2f * FrameMargin)));
        }
        else
        {
            _freeCamera.Frame(entity.WorldPosition, null);
        }
    }

    // A row's act may have moved the run to another scene since the point was read.
    private void ForgetPointerOnSceneChange()
    {
        if (!ReferenceEquals(_pointerScene, _scenes.Scene))
        {
            _pointerScene = _scenes.Scene;
            _pointerWorld = null;
        }
    }
}
