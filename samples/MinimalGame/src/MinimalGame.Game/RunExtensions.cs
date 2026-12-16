namespace MinimalGame.Game;

/// <summary>The game's typed door onto the run's <see cref="MinimalGameScene"/>.</summary>
public static class RunExtensions
{
    extension(Run run)
    {
        /// <summary>The scene that lasts the whole run.</summary>
        public MinimalGameScene Game => run.GameScene<MinimalGameScene>();
    }
}
