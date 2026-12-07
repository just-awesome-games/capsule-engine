using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Capsule.Generators;

/// <summary>An array compared by its elements, for a model holding one to cache between generator runs.</summary>
internal readonly struct EquatableArray<T>(ImmutableArray<T> items) : IEquatable<EquatableArray<T>>
{
    private readonly ImmutableArray<T> _items = items;

    internal ImmutableArray<T> Items => _items.IsDefault ? ImmutableArray<T>.Empty : _items;

    public bool Equals(EquatableArray<T> other)
    {
        ImmutableArray<T> left = Items;
        ImmutableArray<T> right = other.Items;
        if (left.Length != right.Length)
        {
            return false;
        }

        for (int i = 0; i < left.Length; i++)
        {
            if (!EqualityComparer<T>.Default.Equals(left[i], right[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

    public override int GetHashCode() => Items.Length;
}

/// <summary>
/// A declaration's position as plain text instead of a <see cref="Location"/>. A cached Location
/// would keep its syntax tree alive for the life of the generator's cache.
/// </summary>
internal readonly record struct DeclaredAt(string FilePath, TextSpan Span, LinePositionSpan LineSpan)
{
    internal static DeclaredAt From(Location location)
    {
        FileLinePositionSpan lines = location.GetLineSpan();

        return new DeclaredAt(lines.Path, location.SourceSpan, lines.Span);
    }

    /// <summary>Rebuilds the location to report a diagnostic at.</summary>
    internal Location Location() => Microsoft.CodeAnalysis.Location.Create(FilePath, Span, LineSpan);

    // Collected models arrive in the compiler's syntax-tree order, which is not stable across
    // builds. Order by name, then source path, then span.
    internal static int Order(string leftName, DeclaredAt left, string rightName, DeclaredAt right)
    {
        int byName = string.CompareOrdinal(leftName, rightName);
        if (byName != 0)
        {
            return byName;
        }

        int byPath = string.CompareOrdinal(left.FilePath, right.FilePath);

        return byPath != 0 ? byPath : left.Span.Start.CompareTo(right.Span.Start);
    }
}
