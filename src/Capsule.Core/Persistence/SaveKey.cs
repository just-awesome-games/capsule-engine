using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Capsule.Persistence;

/// <summary>
/// The name of one document in a run's <see cref="SaveStore"/>. A game declares its keys once at
/// its assembly root as <see cref="SaveKey{T}"/> instances over its own
/// <c>JsonSerializerContext</c>.
/// </summary>
public abstract class SaveKey
{
    /// <summary>The document's name, one safe file name, compared ordinally.</summary>
    /// <remarks>
    /// A file system that folds case maps two names differing only by case onto one file. A game
    /// must not declare such a pair.
    /// </remarks>
    public string Name { get; }

    private protected SaveKey(string name)
    {
        if (!SafeName.IsOneSafeDirectoryName(name))
        {
            throw new ArgumentException(
                "Save name is not a single file name. Remove separators, relative segments, reserved device names, and any trailing dot or space.",
                nameof(name));
        }

        Name = name;
    }
}

/// <summary>
/// A key that also says what its document holds, through the game context's
/// <see cref="JsonTypeInfo{T}"/>, and optionally what an absent document reads as.
/// </summary>
/// <typeparam name="T">The document's type, which is any type the game's context serializes.</typeparam>
/// <remarks>
/// A save written by an older build still loads. A field it lacks reads as its property's initializer, and a
/// field the type no longer declares is ignored. A missing positional record parameter takes the parameter's default.
/// A document the type cannot hold, such as one missing a <see langword="required"/> member, naming an enum member
/// the type lacks or holding a value a setter throws on, fails the read: the store sets it aside and reads its backup,
/// else it is absent. A <see cref="NotSupportedException"/> propagates, because the serializer throws it for a type it
/// cannot build.
/// </remarks>
/// <example>
/// <code>
/// public static readonly SaveKey&lt;GameSettings&gt; Settings =
///     new("settings", GameSaveContext.Default.GameSettings, new GameSettings());
///
/// // From a step, at a save moment:
/// Run.Saves.Write(GameSaves.Settings, settings);
/// GameSettings stored = Run.Saves.Read(GameSaves.Settings);
/// </code>
/// </example>
public sealed class SaveKey<T> : SaveKey
{
    internal JsonTypeInfo<T> TypeInfo { get; }

    internal string? FallbackJson { get; }

    /// <summary>A key with no fallback. <see cref="SaveStore.Read{T}"/> of its absent document throws.</summary>
    public SaveKey(string name, JsonTypeInfo<T> typeInfo)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);

        TypeInfo = typeInfo;
    }

    /// <summary>
    /// A key whose absent document reads as <paramref name="fallback"/>. The fallback is serialized
    /// once here, and each such read deserializes a fresh copy.
    /// </summary>
    /// <exception cref="JsonException">The fallback cannot be serialized through the type info.</exception>
    public SaveKey(string name, JsonTypeInfo<T> typeInfo, T fallback)
        : this(name, typeInfo)
    {
        FallbackJson = JsonSerializer.Serialize(fallback, typeInfo);
    }
}
