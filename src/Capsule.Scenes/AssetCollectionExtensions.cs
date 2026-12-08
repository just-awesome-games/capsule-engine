using Capsule.Assets;

namespace Capsule.Scenes;

/// <summary>Declarations a <c>CollectAssets</c> hook makes about the entities its scene holds.</summary>
public static class AssetCollectionExtensions
{
    /// <summary>
    /// Declares that the caller takes up to <paramref name="capacity"/> entities from its scene's shared
    /// pool of <typeparamref name="T"/>, which is preloaded before the scene starts.
    /// </summary>
    /// <remarks>
    /// The scene's pool holds the sum of every declaration made by what the scene holds when it collects
    /// its preloads, capped by <see cref="PoolLimit{T}"/>, and never shrinks. Each declarer states its own
    /// worst case. A pooled entity's declaration of its own pool, or of a pool its pool grew from through
    /// any chain of declarations, counts once as the largest such declaration. A declaration into a
    /// collection no scene gathers builds nothing.
    /// </remarks>
    /// <example>
    /// <code>
    /// protected override void CollectAssets(AssetCollection assets) =&gt; assets.Pool&lt;SparkBurst&gt;(capacity: 8);
    /// </code>
    /// </example>
    /// <param name="assets">The collection the caller's hook was handed.</param>
    /// <param name="capacity">How many entities the caller can have taken at once. Positive.</param>
    /// <typeparam name="T">The pooled entity type, which <see cref="Scene.Pool{T}"/> finds.</typeparam>
    public static void Pool<T>(this AssetCollection assets, int capacity)
        where T : Entity, new()
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(capacity, 0);

        if (assets.GatheringScene is Scene scene)
        {
            scene.Pools.Declare<T>(capacity);
        }
    }

    /// <summary>
    /// Caps how many entities the <see cref="Pool{T}"/> declarations build in the scene's shared pool of
    /// <typeparamref name="T"/>.
    /// </summary>
    /// <remarks>
    /// Declarations add up every declarer's worst case, which overcounts declarers that are never live
    /// together, such as placements across a long level. The scene knows how many can be live at once and
    /// states it from its own <c>CollectAssets</c>, which runs before every entity's. The smallest limit
    /// wins, and a limit alone builds nothing. A take that finds no idle entity still builds one, and
    /// <see cref="EntityPool{T}.Peak"/> shows the most a run took at once.
    /// </remarks>
    /// <example>
    /// <code>
    /// protected override void CollectAssets(AssetCollection assets) =&gt; assets.PoolLimit&lt;SparkBurst&gt;(capacity: 4);
    /// </code>
    /// </example>
    /// <param name="assets">The collection the caller's hook was handed.</param>
    /// <param name="capacity">The most entities the declarations build. Positive.</param>
    /// <typeparam name="T">The pooled entity type, which <see cref="Scene.Pool{T}"/> finds.</typeparam>
    /// <exception cref="InvalidOperationException">A hook other than the scene's own <c>CollectAssets</c> declared the limit.</exception>
    public static void PoolLimit<T>(this AssetCollection assets, int capacity)
        where T : Entity, new()
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(capacity, 0);

        if (assets.GatheringScene is Scene scene)
        {
            scene.Pools.Limit<T>(capacity);
        }
    }
}
