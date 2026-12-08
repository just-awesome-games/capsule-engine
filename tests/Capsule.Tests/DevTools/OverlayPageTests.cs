using Capsule.Assets;
using Capsule.Input;
using Capsule.Runtime.DevTools.Overlay;
using Capsule.Scenes;
using static Capsule.Tests.DevTools.OverlayFixtures;

namespace Capsule.Tests.DevTools;

// What the overlay's pages hold, how the focus moves over them, and how one page opens another.
public sealed class OverlayPageTests
{
    private const string UnclaimedDocument = "attic";

    // A run that records offers Save Recording.
    [Fact]
    public void TheRootPage_ListsTheEngineRowsForARecordedRunOfScenes()
    {
        using OverlayRig rig = new(CreateHost(), CreateRegistry(), recordings: "unwritten");

        rig.Open();

        Assert.Equal(
            ["Scene", "Step", "Debug Draw", "Time Scale", "Restart", "Load Scene", "Game Camera", "Frame Pane", "Save Recording", "Hide", "Help", "Exit"],
            rig.Rows());
        Assert.Equal(0, rig.Overlay.Focus);
        Assert.Null(rig.Overlay.Title);
    }

    [Fact]
    public void ARowWithAHotkey_DrawsItInASharedColumn()
    {
        using OverlayRig rig = new(CreateHost());

        rig.Open();
        string[] shown = rig.Overlay.Scene.ShownRows();

        Assert.Equal(rig.Overlay.Rows.Count, shown.Length);
        Assert.Equal("Scene        S", shown[0]);
        Assert.Equal("Debug Draw   D", shown[2]);
    }

    // Inside a submenu an opener's hotkey changes nothing, not even the status line. Exit acts on the
    // run from any depth.
    [Fact]
    public void TheHotkeys_OpenPagesOnlyFromTheRootAndExitThroughTheRunAtAnyDepth()
    {
        using OverlayRig rig = new(CreateHost(), CreateRegistry());

        rig.Open();
        rig.Press(Key.L);
        rig.Press(Key.L);
        rig.Press(Key.D);
        rig.Press(Key.T);

        Assert.Equal("Load Scene", rig.Overlay.Title);
        Assert.Equal(2, rig.Overlay.Depth);
        Assert.Equal(string.Empty, rig.Overlay.Scene.Status);

        rig.Press(Key.E);

        Assert.True(rig.Host.ExitRequested);
        Assert.Equal(1, rig.Scheduler.Tick);
    }

    // A control the overlay never shows is one a developer never learns. Each action no root row shows is
    // listed with the line of the Help page that teaches it and the keys that line shows.
    [Fact]
    public void EveryOverlayAction_IsTaughtByARootRowOrALineOfTheHelpPage()
    {
        (InputAction Action, string Line, string Keys)[] helpTeaches =
        [
            (OverlayActions.MenuUp, "Move the focus", "Up/Down, Point"),
            (OverlayActions.MenuDown, "Move the focus", "Up/Down, Point"),
            (OverlayActions.Confirm, "Activate the row", "Enter, Click"),
            (OverlayActions.Click, "Activate the row", "Enter, Click"),
            (OverlayActions.Back, "Go back", "Backspace/Left"),
            (OverlayActions.Sideways, "Scroll sideways", "Shift/Alt+Wheel"),
            (OverlayActions.Zoom, "Zoom", "Control+Wheel"),
            (OverlayActions.Pan, "Pan", "Middle-drag, Space+left-drag"),
            (OverlayActions.Grab, "Pan", "Middle-drag, Space+left-drag"),
            (OverlayActions.Move, "Move the open entity here", "G"),
            (OverlayActions.Frame, "Frame the open entity", "F"),
        ];
        using OverlayRig rig = new(CreateHost(), CreateRegistry(), recordings: "unwritten");
        rig.Open();
        HashSet<InputAction> taught = [];
        foreach (OverlayRow row in rig.Overlay.Rows)
        {
            if (row.Hotkey is { } hotkey)
            {
                taught.Add(hotkey);
            }
        }

        rig.Press(Key.F1);
        Assert.Equal("Help", rig.Overlay.Title);
        foreach ((InputAction action, string line, string keys) in helpTeaches)
        {
            Assert.Contains(rig.Overlay.Rows, row => row.Label == line && row.Value == keys);
            taught.Add(action);
        }

        Assert.Equal([], OverlayActions.Actions.Where(action => !taught.Contains(action)).ToArray());
    }

    [Fact]
    public void TheFocus_WrapsAtEitherEnd()
    {
        using OverlayRig rig = new(CreateHost());

        rig.Open();
        rig.Press(Key.Up);

        Assert.Equal("Exit", rig.Focused());

        rig.Press(Key.Down);

        Assert.Equal(0, rig.Overlay.Focus);
    }

    [Fact]
    public void Back_PopsTheSubmenuAndReturnsTheFocusToTheRowThatOpenedIt()
    {
        using OverlayRig rig = new(CreateHost(), CreateRegistry());

        rig.Open();
        for (int row = 0; row < 5; row++)
        {
            rig.Press(Key.Down);
        }

        Assert.Equal("Load Scene", rig.Focused());

        rig.Press(Key.Enter);
        rig.Press(Key.Down);

        Assert.Equal("Load Scene", rig.Overlay.Title);
        Assert.Equal(1, rig.Overlay.Focus);

        rig.Press(Key.Backspace);

        Assert.Equal(1, rig.Overlay.Depth);
        Assert.Null(rig.Overlay.Title);
        Assert.Equal("Load Scene", rig.Focused());

        rig.Press(Key.Left);

        Assert.Equal(1, rig.Overlay.Depth);
        Assert.Equal(0, rig.Scheduler.Tick);
    }

    // A document, claimed by a class or not, loads by name. A plain class loads by type.
    [Fact]
    public void TheLoadScenePage_ListsEveryRegistrationSortedAndRequestsEachByItsRegisteredForm()
    {
        List<SceneTransition> resolved = [];
        using OverlayRig rig = new(
            CreateHost(resolved: resolved),
            new SceneRegistry(new EntityRegistry([]), [.. CreateRegistry().Registrations, Unclaimed()]));

        rig.Open();
        rig.Press(Key.L);

        Assert.Equal([UnclaimedDocument, "NamedScene", "PayloadScene", "PlainScene"], rig.Rows());
        Assert.Equal("Load Scene", rig.Overlay.Title);

        rig.Frame(DeviceSnapshot.Of(Key.Enter));

        Assert.IsType<NamedScene>(rig.Host.Scene);
        Assert.Equal(SceneTransitionKind.Named, resolved[^1].Kind);
        Assert.Equal(UnclaimedDocument, resolved[^1].DocumentName);
        Assert.Null(resolved[^1].Payload);
        Assert.Equal(1, rig.Scheduler.Tick);

        rig.Frame();

        Assert.Equal(2, rig.Overlay.Depth);
        Assert.Equal([UnclaimedDocument, "tick 1", ""], rig.Overlay.Scene.Readout());

        rig.Press(Key.Up);
        rig.Press(Key.Enter);

        Assert.IsType<PlainScene>(rig.Host.Scene);
        Assert.Equal(SceneTransitionKind.Scene, resolved[^1].Kind);
        Assert.Equal(typeof(PlainScene), resolved[^1].SceneType);
    }

    [Fact]
    public void TheLoadScenePage_IsOfferedToAGameWhoseOnlyRegistrationIsAShippedDocument()
    {
        using OverlayRig rig = new(CreateHost(), new SceneRegistry(new EntityRegistry([]), [Unclaimed()]));

        rig.Open();
        rig.Press(Key.L);

        Assert.Equal([UnclaimedDocument], rig.Rows());
    }

    // The pick is the host's multiplier: the run the game reads keeps its pace, and a frame's time buys a quarter of
    // the steps it did.
    [Fact]
    public void TheTimeScalePage_SlowsTheRunWithoutChangingItsPaceOrATickAndKeepsItForThePlaySession()
    {
        using OverlayRig rig = new(CreateHost());
        Run run = rig.Host.Run;

        rig.Open();
        rig.Press(Key.T);

        Assert.Equal("Time Scale", rig.Overlay.Title);
        AssertLadder(rig, 1);

        rig.Press(Key.Enter);

        Assert.Equal(1, run.TimeScale);
        Assert.Equal(0.25, rig.Scheduler.OverlayTimeScale);
        AssertLadder(rig, 0.25);
        Assert.Equal(0, rig.Overlay.Focus);
        Assert.Equal(0, rig.Scheduler.Tick);

        // Closed, four frames worth one step each buy one, the closing frame among them.
        rig.Press(Key.Backspace);
        rig.Frame(DeviceSnapshot.Of(Key.Grave));
        rig.Frame();
        rig.Frame();

        Assert.False(rig.Overlay.IsOpen);
        Assert.Equal(0, rig.Scheduler.Tick);

        rig.Frame();

        Assert.Equal(1, rig.Scheduler.Tick);

        // Reopened, hidden, shown again and across a Restart, the overlay never resets it.
        rig.Press(Key.Grave);
        rig.Press(Key.H);
        rig.Press(Key.H);
        rig.Press(Key.R);
        Assert.IsType<ReadoutScene>(rig.Host.Scene);

        rig.Press(Key.T);

        Assert.Equal(1, run.TimeScale);
        AssertLadder(rig, 0.25);
    }

    // A game's own pace and the overlay's pick multiply, and the page marks only the pick.
    [Fact]
    public void TheTimeScalePage_MultipliesThePaceTheGameSet()
    {
        using OverlayRig rig = new(CreateHost());
        Run run = rig.Host.Run;
        run.TimeScale = 2;

        rig.Open();
        rig.Press(Key.T);

        AssertLadder(rig, 1);

        rig.Press(Key.Enter);

        Assert.Equal(2, run.TimeScale);
        AssertLadder(rig, 0.25);

        // At 0.5x, the closing frame and the next buy one step between them.
        rig.Press(Key.Backspace);
        rig.Frame(DeviceSnapshot.Of(Key.Grave));

        Assert.Equal(0, rig.Scheduler.Tick);

        rig.Frame();

        Assert.Equal(1, rig.Scheduler.Tick);
        Assert.Equal(2, rig.Scheduler.TimeScale);
    }

    // The scene takes two of the three puffs it declares as it starts.
    [Fact]
    public void TheScenePage_ListsEachSharedPoolWithItsPeakBesideItsCapacity()
    {
        using OverlayRig rig = new(PanelFixtures.CreateHost(new Puffing()));

        rig.Open();
        rig.Press(Key.S);

        string[] head = PanelFixtures.Head;
        Assert.Equal([.. head[..^2], "", "[Pools]", "Puff", .. head[^2..], "Puff", "Puff (1)"], rig.Rows());
        Assert.EndsWith("2 active, peak 2 of 3", PanelFixtures.Drawn(rig, head.Length), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1079, 1)]
    [InlineData(1080, 2)]
    [InlineData(2159, 2)]
    [InlineData(2160, 3)]
    public void TheOverlaysScale_StepsWithTheWindowsHeight(int height, int scale) =>
        Assert.Equal(scale, DebugOverlay.ScaleFor(height));

    private static SceneRegistration Unclaimed() =>
        SceneRegistration.DocumentOnly(UnclaimedDocument, static content => new Scene(content!.Value));

    private sealed class Puffing : Scene
    {
        protected internal override void CollectAssets(AssetCollection assets) => assets.Pool<Puff>(capacity: 3);

        protected override void OnStart()
        {
            Add(Pool<Puff>().Take());
            Add(Pool<Puff>().Take());
        }
    }

    private sealed class Puff : Entity;

    // A mark on exactly the row of the overlay's multiplier.
    private static void AssertLadder(OverlayRig rig, double pace)
    {
        string[] labels = rig.Rows();

        Assert.Equal(DebugOverlay.TimeScales.Length, labels.Length);
        for (int index = 0; index < labels.Length; index++)
        {
            (double scale, string label) = DebugOverlay.TimeScales[index];

            Assert.EndsWith(label, labels[index], StringComparison.Ordinal);
            Assert.Equal(scale == pace, labels[index].StartsWith("(x)", StringComparison.Ordinal));
        }
    }
}
