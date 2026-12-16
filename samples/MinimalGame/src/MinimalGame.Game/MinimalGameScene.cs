using MinimalGame.Game.UI;

namespace MinimalGame.Game;

/// <summary>The scene that lasts the whole run: what the game keeps across rooms, and what it does once as the run starts and stops.</summary>
public sealed class MinimalGameScene(Run run) : Scene
{
    /// <summary>The run's one music track, crossfaded between the menu and a level.</summary>
    public Music Music { get; } = new(run.Audio);

    /// <summary>The time played in levels, shown over every level and its pause.</summary>
    public PlayTime PlayTime { get; } = new();

    protected override void OnStart()
    {
        GameSettings settings = Run.Saves.Read(GameSaves.Settings);

        // The run starts in the system's language. The player's own choice wins.
        if (settings.Language is { } language)
        {
            Run.Language = language;
        }

        // The window has not opened yet. It opens as the player left it.
        settings.ApplyDisplay(Run.Display);
        GameInput.Configure(Run.Input, settings);
        Run.Audio.SetVolume(AudioBuses.Sfx, settings.EffectsVolume);
        Run.Audio.SetVolume(AudioBuses.Music, settings.MusicVolume);
        Run.Display.ShakeStrength = settings.ShakeStrength;
        Run.Rumble.Volume = settings.RumbleVolume;

        Add(PlayTime);
    }

    // A save moment at quit, whichever way the player quits: the run's length is banked in the profile.
    protected override void OnStop()
    {
        GameProfile profile = Run.Saves.Read(GameSaves.Profile);
        profile.PlayedSeconds += Run.TotalSeconds;
        Run.Saves.Write(GameSaves.Profile, profile);
    }
}
