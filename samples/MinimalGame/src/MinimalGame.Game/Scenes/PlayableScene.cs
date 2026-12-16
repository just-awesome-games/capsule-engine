using MinimalGame.Game.Entities;
using MinimalGame.Game.UI;

namespace MinimalGame.Game.Scenes;

/// <summary>
/// The base of every level document (<c>"baseScene": "playable-scene"</c>): the sky, the head-up display,
/// the pause menu, arriving at the <see cref="Entrance"/> from the room an <see cref="Arrival"/> left, and returning to
/// the <see cref="MainMenu"/> at no health. The document supplies the level, the camera and the track.
/// </summary>
public abstract class PlayableScene : Scene
{
    // The centre texel is the hotspot. A bolt flies where the crosshair points.
    private static readonly Sprite Crosshair = new(CapsuleAssets.Textures.CrosshairTexture, new TextureRegion(0, 0, 9, 9), new Vector2(4f, 4f));

    private readonly PauseMenu _pauseMenu = new();

    private bool _dying;

    /// <summary>The body the document placed, for the level that wants to reach it.</summary>
    protected Player Player { get; private set; } = null!;

    /// <summary>The track the room plays, which its document names.</summary>
    [Authorable(Required = true)]
    public AudioClip Track { get; private set; }

    // The sky, the display and the menu are added here, where their assets join the scene's preload.
    protected PlayableScene(SceneContent content)
        : base(content)
    {
        Add(new Sky());
        Add(new PlayerHud());
        Add(_pauseMenu);
    }

    // The player's eight bolts declare a burst each and the player two more, ten in all. A burst lasts at
    // most 0.35 s, and few bolts land that close together. The overlay's scene page shows a run's peak.
    /// <inheritdoc/>
    protected override void CollectAssets(AssetCollection assets) => assets.PoolLimit<SparkBurst>(capacity: 4);

    /// <inheritdoc/>
    protected override void OnStart()
    {
        Player = FindSingle<Player>();
        Run.Game.PlayTime.Visible = true;

        if (EntryPayload is Arrival arrival)
        {
            Entrance entrance = FindFirst<Entrance>(entrance => entrance.From == arrival.From)
                ?? throw new InvalidOperationException(
                    $"No entrance in this room is from \"{arrival.From}\". Place an entrance whose from names that room.");
            Player.Arrive(entrance.Position);
        }

        // Crossfades from whatever was playing, or fades in alone under --scene scenes/room.
        Run.Game.Music.Play(Track);

        // The menus and the next room start with the system arrow again.
        Run.Cursor.Image = Crosshair;
    }

    // The scene steps through its own pause and owns the key that opens and closes it. Losing window
    // focus or the pad in play opens it too, and getting either back leaves it open. Every step counts as
    // play time, paused ones included.
    /// <inheritdoc/>
    protected override void OnStep(in StepContext context)
    {
        Run.Game.PlayTime.Count();

        if ((context.Input.WindowFocusLost || context.Input.PadLost) && !Paused)
        {
            _pauseMenu.Open();
        }
        else if (context.Input.WasPressed(GameInput.Pause))
        {
            if (Paused)
            {
                _pauseMenu.Close();
            }
            else
            {
                _pauseMenu.Open();
            }
        }
    }

    // Health is spent by a contact handler, and the death test runs where contacts have settled. The
    // step that lands the killing damage fades the music out, and the room is left once it has. The
    // fade runs on under the pause menu, and a Quit picked there ends the run instead.
    /// <inheritdoc/>
    protected override void OnLateStep(in StepContext context)
    {
        if (Player.Health > 0 || Run.ExitRequested)
        {
            return;
        }

        if (!_dying)
        {
            _dying = true;
            Run.Game.Music.Stop(seconds: 0.5f);
        }

        if (!Run.Game.Music.IsFading)
        {
            Run.RequestScene<MainMenu>();
        }
    }
}
