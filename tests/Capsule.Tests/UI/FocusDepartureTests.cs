using System.Numerics;
using Capsule.Input;
using Capsule.Scenes;
using Capsule.UI;

using static Capsule.Tests.UI.FocusFixtures;

using Menu = Capsule.Tests.UI.FocusFixtures.Menu;

namespace Capsule.Tests.UI;

public sealed class FocusDepartureTests
{
    // A focused gathered item that leaves its scene stops being focused at once and raises nothing. A
    // torn-down menu never steps again, and the item read later under another navigator must not claim a
    // focus. A listed item stays in its navigator's list, and the navigator's next step releases it.
    [Fact]
    public void AFocusedGatheredItemLeavingItsScene_IsUnfocusedAtOnce_AndRaisesNothing()
    {
        (ScreenHolder root, _, Focusable first, _) = Rooted();
        int unfocused = 0;
        first.Unfocused += () => unfocused++;

        using SimulationHost run = Hosted(root);
        Scene scene = run.Simulation.Scene;
        Assert.True(first.IsFocused);

        scene.Remove(root);
        run.Step();

        Assert.False(first.IsFocused);

        FocusNavigator next = new(Actions);
        ScreenHolder nextRoot = new(new Vector2(100f, 0f), next);
        Focusable leading = Item(Vector2.Zero, parent: nextRoot);
        first.Entity!.Parent = nextRoot;
        scene.Add(nextRoot);
        run.Step();

        Assert.Same(leading, next.Focused);
        Assert.False(first.IsFocused);
        Assert.Equal(0, unfocused);
    }

    // Closing a menu from inside a step or stopping its scene tears down its items with it, raising
    // nothing, whether the navigator gathers its items or lists them. The same menu added back holds each
    // item once and gives its remembered focus back to the item it left with, raising nothing, and its
    // next steps keep the focus there.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TearingDownAMenu_RaisesNoFocusEvents_AndAddingItBackRestoresItsFocusQuietly(bool listed)
    {
        (ScreenHolder root, FocusNavigator navigator, Focusable first, Focusable second) = Rooted(listed);
        Closer closer = new();
        using SimulationHost run = Hosted(root, closer);
        navigator.Focus(second);

        List<string> log = [];
        first.Focused += () => log.Add("focused first");
        first.Unfocused += () => log.Add("unfocused first");
        second.Focused += () => log.Add("focused second");
        second.Unfocused += () => log.Add("unfocused second");
        navigator.FocusChanged += _ => log.Add("changed");

        closer.Closing = root;
        run.Step();

        Assert.Empty(log);
        Assert.Same(second, navigator.Focused);
        Assert.Equal(listed ? 2 : 0, navigator.Items.Length);

        run.Simulation.Scene.Add(root);
        run.Step();
        run.Step();

        Assert.Empty(log);
        Assert.Equal([first, second], navigator.Items.ToArray());
        Assert.Same(second, navigator.Focused);
        Assert.True(second.IsFocused);
        Assert.False(first.IsFocused);

        run.Dispose();
        Assert.Empty(log);
    }

    // A reopened menu is a fresh grant of the focus, which a disabled item never takes.
    [Fact]
    public void AddingBackAMenuWhoseFocusedItemWasDisabled_LandsTheFirstReachableItem()
    {
        (ScreenHolder root, FocusNavigator navigator, Focusable first, Focusable second) = Rooted();
        Closer closer = new();
        using SimulationHost run = Hosted(root, closer);
        navigator.Focus(second);

        closer.Closing = root;
        run.Step();
        second.Enabled = false;
        run.Simulation.Scene.Add(root);
        run.Step();

        Assert.Same(first, navigator.Focused);
        Assert.True(first.IsFocused);
        Assert.False(second.IsFocused);
    }

    // The item still leads the list, and the step that lands it again must focus it and not only name it.
    [Fact]
    public void AddingBackAMenuWhoseFocusedItemIsDisabledUntilTheNextStep_FocusesItOnThatStep()
    {
        (ScreenHolder root, FocusNavigator navigator, Focusable first, _) = Rooted();
        using SimulationHost run = Hosted(root);
        Scene scene = run.Simulation.Scene;

        scene.Remove(root);
        run.Step();
        first.Enabled = false;
        scene.Add(root);
        first.Enabled = true;
        run.Step();

        Assert.Same(first, navigator.Focused);
        Assert.True(first.IsFocused);
    }

    // A focus handler may close another gathered item's entity. The item drops out quietly where an Add,
    // Remove or Focus from the same handler would throw.
    [Fact]
    public void AGatheredItemLeavingFromAFocusHandler_DropsOutQuietly()
    {
        (ScreenHolder root, FocusNavigator navigator, Focusable first, Focusable second) = Rooted();
        using SimulationHost run = Hosted(root);
        navigator.FocusChanged += _ => run.Simulation.Scene.Remove(first.Entity!);

        navigator.Focus(second);

        Assert.Same(second, navigator.Focused);
        Assert.DoesNotContain(first, navigator.Items.ToArray());
    }

    // A navigator that leaves its scene mid-gesture rejoins with none: no drag holds an item, no held direction is part
    // way to its repeat, and no part notch waits to complete.
    [Theory]
    [InlineData(Gesture.Drag)]
    [InlineData(Gesture.Repeat)]
    [InlineData(Gesture.Notch)]
    public void ANavigatorRejoiningItsScene_CarriesNoGestureFromBeforeItLeft(Gesture gesture)
    {
        using Menu menu = Column();
        menu.At(0).Adjusts = Axis.Horizontal;
        menu.Navigator.RepeatDelay = 2;
        menu.Navigator.RepeatInterval = 1;
        int drags = 0;
        menu.At(0).Dragged += _ => drags++;
        menu.Open().Pointer(InFirst);
        Entity holder = menu.Navigator.Entity!;
        Scene scene = holder.Scene;

        _ = gesture switch
        {
            Gesture.Drag => menu.Hold(MouseButton.Left),
            Gesture.Repeat => menu.Hold(Key.Right),
            _ => menu.Wheel(0.5f),
        };
        int dragsBefore = drags;

        scene.Remove(holder);
        menu.Rest();
        scene.Add(holder);
        _ = gesture == Gesture.Notch ? menu.Wheel(0.5f) : menu.Pointer(InSecond).Rest();

        Assert.Equal(dragsBefore, drags);
        Assert.DoesNotContain(menu.Log, entry => entry.StartsWith("adjusted", StringComparison.Ordinal));
    }

    public enum Gesture
    {
        Drag,
        Repeat,
        Notch,
    }

    // Removes the entity it is handed from inside its own step, as a menu's close does.
    private sealed class Closer() : ScreenEntity(Anchor.TopLeft, Vector2.Zero)
    {
        internal Entity? Closing { get; set; }

        protected internal override void OnStep(in StepContext context)
        {
            if (Closing is { } closing)
            {
                Closing = null;
                Scene.Remove(closing);
            }
        }
    }
}
