using System.Collections.Concurrent;
using System.ComponentModel;

namespace Capsule.Scenes;

/// <summary>The facts the build records about each entity and component class.</summary>
/// <remarks>
/// Each project's generated code records its own classes as its assembly loads. A class it did not record, such as a
/// file-local one, steps in both walks, which costs it speed and nothing else.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ClassTraits
{
    // One bit per fact. The step hooks take the bits of StepWalks, which ClassTraitsDescriber writes too.
    private const int Hooks = (int)(StepWalks.Step | StepWalks.Late);

    private static readonly ConcurrentDictionary<Type, int> Recorded = new();

    /// <summary>Records what the build read from one class. Called by generated code.</summary>
    /// <param name="type">The class, or the definition of a generic class.</param>
    /// <param name="traits">The bits the generator wrote for the class.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Register(Type type, int traits)
    {
        ArgumentNullException.ThrowIfNull(type);
        Recorded[type] = traits;
    }

    // The step walks whose hook the class overrides.
    internal static StepWalks Walks(Type type) => (StepWalks)((Traits(type) ?? Hooks) & Hooks);

    private static int? Traits(Type type) =>
        Recorded.TryGetValue(type, out int traits) ? traits
        : type.IsConstructedGenericType && Recorded.TryGetValue(type.GetGenericTypeDefinition(), out traits) ? traits
        : null;
}
