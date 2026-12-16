namespace MinimalGame.Game.UI;

/// <summary>The time played in levels, in the top-right corner.</summary>
/// <remarks>A level shows it and counts each of its steps, and the main menu hides it.</remarks>
public sealed class PlayTime : ScreenEntity
{
    private readonly Label _time = new(CapsuleAssets.Fonts.MenuFont);
    private long _steps;

    public PlayTime()
        : base(Anchor.TopRight, new Vector2(-7f, 7f))
    {
        Visible = false;
        Add(_time);
    }

    /// <summary>Counts one step of play. A level calls it from its own step.</summary>
    public void Count() => _steps++;

    // The game scene's late step runs after the level's, and shows the step it counted.
    /// <inheritdoc/>
    protected override void OnLateStep(in StepContext context)
    {
        int seconds = (int)(_steps * context.DeltaSeconds);
        Span<char> text = stackalloc char[8];
        _ = (seconds / 60).TryFormat(text, out int written);
        text[written++] = ':';
        _ = (seconds % 60).TryFormat(text[written..], out int more, "D2");
        _time.SetText(text[..(written + more)]);
    }
}
