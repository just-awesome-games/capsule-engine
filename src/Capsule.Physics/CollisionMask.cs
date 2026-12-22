namespace Capsule.Physics;

/// <summary>
/// A set of layers named once and usable with any collision world.
/// </summary>
/// <remarks>
/// A mask is immutable and safe to share across threads. A layer not yet in a world matches from the
/// first collider placed on it.
/// <see cref="With"/> and <see cref="Without"/> return a new mask rather than change this one. Each
/// world interns its names the first time the mask reaches it. Declare a mask once, as a
/// <c>static readonly</c> field. A mask a query or a move takes keeps a slot in every world it reaches, and a
/// mask built per call grows that table without bound. A mask set on a collider or a body takes no
/// slot.
/// </remarks>
/// <example>
/// A probe that sweeps an entity's collider sideways against door layers only:
/// <code>
/// private static readonly CollisionMask Doors = new(CollisionLayers.Doors);
///
/// if (_collider.Cast(new Vector2(reach, 0f), Doors, out ShapeCastHit2D hit))
/// {
///     // A door is within reach, hit.Fraction of the way along.
/// }
/// </code>
/// </example>
public sealed class CollisionMask
{
    // Query masks are numbered from zero in the order they first reach a query. The number indexes
    // each world's table of resolved masks. The lock covers masks first queried on several threads.
    private static readonly Lock Numbering = new();
    private static int QueryMasks;

    private readonly string[] _names;

    private int _id = -1;

    // This mask's slot in each world's table of resolved masks, taken the first time a query needs it.
    internal int Id
    {
        get
        {
            int id = Volatile.Read(ref _id);

            return id >= 0 ? id : TakeId();
        }
    }

    /// <summary>The mask that names no layer and matches nothing.</summary>
    /// <example>
    /// A body passes through everything for one move:
    /// <code>
    /// _body.Move(move, CollisionMask.None);
    /// </code>
    /// </example>
    public static CollisionMask None { get; } = new();

    /// <summary>A mask matching every layer in <paramref name="names"/>.</summary>
    public CollisionMask(params ReadOnlySpan<string> names)
    {
        Validate(names);
        _names = names.ToArray();
    }

    // Takes ownership of names, which the caller has validated.
    private CollisionMask(string[] names) => _names = names;

    // The layer names, in the order given.
    internal ReadOnlySpan<string> Names => _names;

    // How many masks have reached a query so far, which a new world's table starts with room for.
    internal static int QueryMaskCount => Volatile.Read(ref QueryMasks);

    /// <summary>A mask matching this mask's layers and every layer in <paramref name="names"/>.</summary>
    /// <remarks>It returns this mask when it already holds every name and allocates a new one otherwise.</remarks>
    /// <example>
    /// A component that adds a layer to a collider its owner configured, keeping what the owner set:
    /// <code>
    /// collider.Detects = collider.Detects.With(CollisionLayers.Wind);
    /// </code>
    /// </example>
    public CollisionMask With(params ReadOnlySpan<string> names)
    {
        Validate(names);

        int added = 0;
        for (int index = 0; index < names.Length; index++)
        {
            if (IsNew(names, index))
            {
                added++;
            }
        }

        if (added == 0)
        {
            return this;
        }

        string[] combined = new string[_names.Length + added];
        _names.CopyTo(combined, 0);
        int next = _names.Length;
        for (int index = 0; index < names.Length; index++)
        {
            if (IsNew(names, index))
            {
                combined[next++] = names[index];
            }
        }

        return new CollisionMask(combined);
    }

    /// <summary>A mask matching this mask's layers except every layer in <paramref name="names"/>.</summary>
    /// <remarks>It returns this mask when it holds none of the names and allocates a new one otherwise.</remarks>
    public CollisionMask Without(params ReadOnlySpan<string> names)
    {
        Validate(names);

        int kept = 0;
        foreach (string name in _names)
        {
            if (!names.Contains(name))
            {
                kept++;
            }
        }

        if (kept == _names.Length)
        {
            return this;
        }

        string[] remaining = new string[kept];
        int next = 0;
        foreach (string name in _names)
        {
            if (!names.Contains(name))
            {
                remaining[next++] = name;
            }
        }

        return new CollisionMask(remaining);
    }

    /// <summary>Whether this mask matches the layer <paramref name="name"/>.</summary>
    public bool Contains(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return _names.AsSpan().Contains(name);
    }

    private static void Validate(ReadOnlySpan<string> names)
    {
        foreach (string name in names)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(names));
        }
    }

    // Whether names[index] is in neither this mask nor earlier in names. With adds each name once.
    private bool IsNew(ReadOnlySpan<string> names, int index) =>
        !_names.AsSpan().Contains(names[index]) && !names[..index].Contains(names[index]);

    private int TakeId()
    {
        lock (Numbering)
        {
            if (_id < 0)
            {
                Volatile.Write(ref _id, QueryMasks++);
            }

            return _id;
        }
    }
}
