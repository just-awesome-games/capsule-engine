using System.Numerics;
using Capsule.Input;
using Capsule.UI;

using static Capsule.Tests.UI.FocusFixtures;

using Menu = Capsule.Tests.UI.FocusFixtures.Menu;

namespace Capsule.Tests.UI;

public sealed class FocusEnabledTests
{
    // A greyed row stays on screen. Only the flag keeps a direction, a hover and a click off it.
    [Fact]
    public void ADisabledItem_IsPassedOverByADirectionAndThePointer()
    {
        using Menu menu = Triple().Open();
        menu.At(1).Enabled = false;

        menu.Tap(Key.Down);

        Assert.Equal(["unfocused 0", "focused 2", "changed 2"], menu.Log);

        menu.Pointer(InSecond).Rest();
        menu.Tap(MouseButton.Left);

        Assert.Empty(menu.Log);
        Assert.Equal(2, menu.FocusedIndex);
    }

    // Geometry would land the cell below. The chain must be read through the disabled link, and end with it.
    [Fact]
    public void ANamedNeighbourThatIsDisabled_PassesTheMoveOnAlongItsChain()
    {
        using Menu menu = Grid();
        menu.At(0).Down = menu.At(1);
        menu.At(1).Down = menu.At(3);
        menu.At(1).Enabled = false;

        menu.Open().Tap(Key.Down);

        Assert.Equal(3, menu.FocusedIndex);

        menu.At(1).Down = null;
        menu.FocusOn(0).Tap(Key.Down);

        Assert.Equal(0, menu.FocusedIndex);
    }

    // An item that disables itself on its press must not throw the focus to the top of the list. It stays
    // until the player moves on, and its own slider axis moves on rather than adjusting.
    [Fact]
    public void TheFocusedItemTurningDisabled_KeepsTheFocus_TakesNoPressOrAdjust_AndADirectionLeavesIt()
    {
        using Menu menu = Grid();
        menu.At(0).Adjusts = Axis.Horizontal;
        menu.At(0).Pressed += () => menu.At(0).Enabled = false;

        menu.Open().Tap(Key.Enter);

        Assert.Equal(["pressed 0"], menu.Log);

        menu.Tap(Key.Enter);

        Assert.Empty(menu.Log);

        menu.Pointer(InFirst).Wheel(1f);

        Assert.Empty(menu.Log);
        Assert.Equal(0, menu.FocusedIndex);

        menu.Tap(Key.Right);

        Assert.Equal(["unfocused 0", "focused 1", "changed 1"], menu.Log);
    }

    // A greyed first row is the usual case: the menu opens past it, and a request for it lands where the
    // menu would open.
    [Fact]
    public void ADisabledItem_IsNeverGivenTheFocus_AtTheStartOrOnRequest()
    {
        using Menu menu = Column();
        menu.At(0).Enabled = false;

        menu.Open();

        Assert.Equal(1, menu.FocusedIndex);

        menu.FocusOn(0);

        Assert.Empty(menu.Log);
        Assert.Equal(1, menu.FocusedIndex);
    }

    [Fact]
    public void DisablingADraggedItem_EndsTheDrag_AndFreesThePointer()
    {
        using Menu menu = Column().Open();
        int drags = 0;
        menu.At(0).Dragged += _ => drags++;

        menu.Pointer(InFirst).Hold(MouseButton.Left);
        menu.At(0).Enabled = false;
        menu.Pointer(InSecond).Rest();

        Assert.Equal(1, drags);
        Assert.Equal(1, menu.FocusedIndex);
    }
}
