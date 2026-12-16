using Capsule.Input;
using Capsule.Runtime.DevTools.Recordings;
using Capsule.Scenes;

namespace Capsule.Runtime.DevTools.Overlay;

// The menu's pages: the root's rows and hotkeys, the page stack and each page's rows.
internal sealed partial class DebugOverlay
{
    // A registration is named by its class, or by its document's key when it has none.
    private void BuildRoot(IReadOnlyList<SceneRegistration> registrations)
    {
        foreach (SceneRegistration registration in registrations)
        {
            SceneTransition target = registration.DocumentName is { } name
                ? SceneTransition.ToName(name, null)
                : SceneTransition.ToScene(registration.SceneType!, null);
            _loadRows.Add(new OverlayRow(registration.Name, () => Load(in target, registration.Name)));
        }

        _loadRows.Sort(static (a, b) => OverlayRow.CompareLabels(a.Label, b.Label));

        Add("Scene", () => Open(PageKind.Scene), OverlayActions.ScenePage, opensPage: true);
        if (_scenes.Run.GameSceneOrNull is not null)
        {
            _rootRows.Add(new OverlayRow("Game", () => Open(PageKind.Game), OpensPage: true));
        }

        Add("Step", () => StepGame(null), OverlayActions.Step, repeats: true);
        Add("Debug Draw", OpenDebugDraw, OverlayActions.DebugDraw, opensPage: true);
        Add("Time Scale", () => Open(PageKind.TimeScale), OverlayActions.TimeScale, opensPage: true);
        Add("Restart", () => Request("Restart", SceneTransition.Restart(null, false), HostAct.Restart()), OverlayActions.Restart);
        if (_loadRows.Count > 0)
        {
            Add("Load Scene", () => Open(PageKind.LoadScene), OverlayActions.LoadScene, opensPage: true);
        }

        Add("Game Camera", _freeCamera.Attach, OverlayActions.GameCamera);
        Add("Frame Pane", ToggleFramePane, OverlayActions.FramePane);
        if (_recordings is not null)
        {
            Add("Save Recording", SaveRecording, OverlayActions.SaveRecording);
        }

        Add("Hide", () => _state = OverlayState.Hidden, OverlayActions.Hide);
        Add("Help", () => Open(PageKind.Help), OverlayActions.Help, opensPage: true);
        Add("Exit", Exit, OverlayActions.Exit);

        void Add(string label, Action activate, InputAction hotkey, bool repeats = false, bool opensPage = false) =>
            _rootRows.Add(new OverlayRow(label, activate, OverlayActions.KeyName(hotkey), hotkey, repeats, opensPage));
    }

    private void ReadRows()
    {
        BuildRows();

        bool held = _input.IsHeld(OverlayActions.MenuUp) || _input.IsHeld(OverlayActions.MenuDown);
        bool pressed = _input.WasPressed(OverlayActions.MenuUp) || _input.WasPressed(OverlayActions.MenuDown);
        foreach (OverlayRow row in _rootRows)
        {
            if (row is { Repeats: true, Hotkey: { } hotkey })
            {
                held |= _input.IsHeld(hotkey);
                pressed |= _input.WasPressed(hotkey);
            }
        }

        bool repeat = _repeat.Next(held, pressed, RepeatDelayFrames, RepeatIntervalFrames);

        if (_input.WasPressed(OverlayActions.Back))
        {
            Pop();
            BuildRows();
        }

        if (Pressed(OverlayActions.MenuDown, repeat))
        {
            _cursor.Move(1);
        }

        if (Pressed(OverlayActions.MenuUp, repeat))
        {
            _cursor.Move(-1);
        }

        _cursor.Scroll(_overMenu ? _input.Axis(OverlayActions.Scroll) : 0f);

        // A page rebuilt this frame is not on screen yet, and the pointer is over the last page's rows.
        int pointed = _pageShown ? Scene.RowAt(_input.Pointer) : -1;
        if (_cursor.Point(pointed, _input.PointerMoved, _input.WasPressed(OverlayActions.Click)))
        {
            Activate(_rows[_cursor.Focus]);
        }

        if (_input.WasPressed(OverlayActions.Confirm) && _cursor.Focus < _rows.Count)
        {
            Activate(_rows[_cursor.Focus]);
        }

        bool atRoot = _pages.Count == 1;
        foreach (OverlayRow row in _rootRows)
        {
            if (row.Hotkey is { } hotkey && (atRoot || !row.OpensPage) && !(_shownByHide && hotkey == OverlayActions.Hide)
                && Pressed(hotkey, row.Repeats && repeat))
            {
                Activate(row);
            }
        }
    }

    private bool Pressed(InputAction action, bool repeat) =>
        _input.WasPressed(action) || (repeat && _input.IsHeld(action));

    private void Activate(in OverlayRow row)
    {
        if (row.Activate is { } activate)
        {
            SetStatus(string.Empty);
            activate();
        }
    }

    private void BuildRows()
    {
        if (!_pageStale)
        {
            return;
        }

        _pageShown = false;
        PopDeparted();

        // Cleared after the pops, which mark the page stale, or the surviving page builds twice.
        _pageStale = false;
        _rows.Clear();
        Page page = _pages[^1];
        _title = page.Kind switch
        {
            PageKind.Root => Copy(_rootRows, null),
            PageKind.Scene => _panelRows.ScenePage(_rows),
            PageKind.Game => _panelRows.ScenePage(_rows, game: true),
            PageKind.Entity => _panelRows.EntityPanel(page.Subject!, _rows),
            PageKind.Camera => _panelRows.CameraPanel(_rows),
            PageKind.DebugDraw => BuildDebugDraw(),
            PageKind.TimeScale => BuildTimeScale(),
            PageKind.Help => BuildHelp(),
            _ => Copy(_loadRows, "Load Scene"),
        };

        _cursor.Fit();
        Scene.SetReadout(_scenes.SceneKey, _scheduler.Tick);
    }

    // Closes the entity pages on top whose entity has left the held scene.
    private void PopDeparted()
    {
        while (_pages[^1] is { Kind: PageKind.Entity } departed && !_panelRows.Holds(departed.Subject!))
        {
            SetStatus($"{departed.Name} left the scene");
            Pop();
        }
    }

    private string? Copy(List<OverlayRow> rows, string? title)
    {
        _rows.AddRange(rows);

        return title;
    }

    private string BuildDebugDraw()
    {
        foreach (string channel in _draws.Channels)
        {
            _rows.Add(new OverlayRow(OverlayRow.Marked(_draws.IsEnabled(channel), channel), () => ToggleChannel(channel)));
        }

        if (_rows.Count == 0)
        {
            _rows.Add(new OverlayRow("<No channel has emitted yet>", null));
        }

        return "Debug Draw";
    }

    // Sections are set apart as the panels set theirs.
    private string BuildHelp()
    {
        foreach (HelpLine line in OverlayActions.HelpLines)
        {
            if (line.Keys is null && _rows.Count > 0)
            {
                _rows.Add(new OverlayRow(string.Empty, null));
            }

            _rows.Add(line.Keys is null ? new OverlayRow($"[{line.Label}]", null) : new OverlayRow(line.Label, null, line.Keys));
        }

        return "Help";
    }

    // The row of the overlay's own multiplier is marked, whatever pace the game set.
    private string BuildTimeScale()
    {
        foreach ((double scale, string label) in TimeScales)
        {
            _rows.Add(new OverlayRow(OverlayRow.Marked(_scheduler.OverlayTimeScale == scale, label, choice: true), () => SetTimeScale(scale)));
        }

        return "Time Scale";
    }

    // The host's multiplier on the game's own pace. The run is observed, never changed, and a game reading or
    // setting Run.TimeScale sees nothing of it.
    private void SetTimeScale(double scale)
    {
        _scheduler.OverlayTimeScale = scale;
        _pageStale = true;
    }

    // The scene emits first. A run held before its first step still lists its channels.
    private void OpenDebugDraw()
    {
        _draws.Emit();
        Open(PageKind.DebugDraw);
    }

    private void Open(PageKind kind) => Open(new Page(kind, null, _cursor.Focus, null));

    private void Open(Entity subject) =>
        Open(new Page(PageKind.Entity, subject, _cursor.Focus, subject.Name));

    private void Open(Page page)
    {
        _pages.Add(page);
        _cursor.Reset(0);
        _pageStale = true;
    }

    private void Pop()
    {
        if (_pages.Count < 2)
        {
            return;
        }

        _cursor.Reset(_pages[^1].ReturnFocus);
        _pages.RemoveAt(_pages.Count - 1);
        _pageStale = true;
    }
}
