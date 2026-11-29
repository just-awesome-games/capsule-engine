using System.Numerics;
using Capsule.Input;
using Capsule.UI;

using static Capsule.Tests.UI.FocusFixtures;

using Menu = Capsule.Tests.UI.FocusFixtures.Menu;

namespace Capsule.Tests.UI;

public sealed class FocusItemEventTests
{
    // One listener on the navigator must hear an item added after it subscribed, by every press and adjust the item
    // hears, and after the item's own handlers.
    [Fact]
    public void TheNavigator_RaisesEachPressAndAdjustAfterTheItem_ForAnItemAddedAfterItsListener()
    {
        using Menu menu = Column().Open();
        List<string> heard = [];
        menu.Navigator.Pressed += item => heard.Add(Heard(menu, item, "pressed"));
        menu.Navigator.SecondaryPressed += (item, action) => heard.Add(Heard(menu, item, action.Name));
        menu.Navigator.Adjusted += (item, step) => heard.Add(Heard(menu, item, $"adjusted {step}"));
        Focusable latecomer = menu.Latecomer(new Vector2(0f, 80f));
        latecomer.Adjusts = Axis.Horizontal;
        menu.Navigator.Add(latecomer);
        menu.FocusOn(2).Pointer(new Vector2(10f, 85f)).Rest();

        menu.Tap(Key.Enter).Tap(Key.Delete).Tap(Key.Right).Wheel(-1f);

        Assert.Equal(
            ["pressed 2, then pressed 2", "Reset 2, then Reset 2", "adjusted 2 1, then adjusted 1 2", "adjusted 2 -1, then adjusted -1 2"],
            heard);
    }

    private static string Heard(Menu menu, Focusable item, string what) =>
        $"{string.Join(", ", menu.Log)}, then {what} {(ReferenceEquals(item, menu.At(2)) ? 2 : -1)}";
}
