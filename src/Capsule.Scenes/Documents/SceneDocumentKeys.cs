using System.ComponentModel;
using Capsule.Assets;

namespace Capsule.Scenes;

/// <summary>The keys a scene document reserves for its own structure, grouped by the object that holds them.</summary>
/// <remarks>
/// Every other key of an object sets the <see cref="AuthorableAttribute"/> member of that name. An authorable
/// member that would take a reserved key is a compile error.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class SceneDocumentKeys
{
    /// <summary>The keys of the document object itself.</summary>
    public static class Document
    {
        /// <summary>The URL of the format's JSON Schema, which gives an editor completion. The build ignores its value.</summary>
        public const string Schema = SchemaKeyConverter.Key;

        /// <summary>The key of the abstract <see cref="Scene"/> subclass the composed scene derives from.</summary>
        public const string BaseScene = "baseScene";

        /// <summary>The scene's root entries, in composition order.</summary>
        public const string Entities = "entities";

        // Every key the document object reserves.
        internal static string[] Keys { get; } = [Schema, BaseScene, Entities];
    }

    /// <summary>The keys of one entry, in the document's <c>entities</c> list or another entry's <c>children</c>.</summary>
    public static class Entry
    {
        /// <summary>The type key of the entity class the entry places.</summary>
        public const string Type = "type";

        /// <summary>The id an entity reference names the entry by.</summary>
        public const string Id = "id";

        /// <summary>The entity's <see cref="Entity.Name"/>.</summary>
        public const string Name = "name";

        /// <summary>The placed x coordinate, from the parent's for a nested entry.</summary>
        public const string X = "x";

        /// <summary>The placed y coordinate, from the parent's for a nested entry.</summary>
        public const string Y = "y";

        /// <summary>The turn in degrees, clockwise on screen.</summary>
        public const string Rotation = "rotation";

        /// <summary>The scale factors, written <c>[x, y]</c>. A negative one mirrors its axis.</summary>
        public const string Scale = "scale";

        /// <summary>The draw band.</summary>
        public const string ZIndex = "zIndex";

        /// <summary>Whether the draw band is the entity's whole band, with no ancestor's added, written <c>true</c> or <c>false</c>.</summary>
        public const string ZIndexIsAbsolute = "zIndexIsAbsolute";

        /// <summary>How far the entity moves with the camera, written <c>[x, y]</c>.</summary>
        public const string ScrollFactor = "scrollFactor";

        /// <summary>How far the entity's drawing moves after its scroll factor, written <c>[x, y]</c>.</summary>
        public const string ScrollOffset = "scrollOffset";

        /// <summary>Whether the entity draws, written <c>true</c> or <c>false</c>. A hidden one still steps and collides.</summary>
        public const string Visible = "visible";

        /// <summary>The colour multiplied into everything the entity draws, written <c>"#rrggbb"</c> or <c>"#rrggbbaa"</c>.</summary>
        public const string Tint = "tint";

        /// <summary>Whether everything the entity draws keeps its own colour in a lit frame, written <c>true</c> or <c>false</c>.</summary>
        public const string Unlit = "unlit";

        /// <summary>The entries placed under this one, each of the same form.</summary>
        public const string Children = "children";

        // Every key an entry reserves.
        internal static string[] Keys { get; } = [Type, Id, Name, X, Y, Rotation, Scale, ZIndex, ZIndexIsAbsolute, ScrollFactor, ScrollOffset, Visible, Tint, Unlit, Children];
    }

    /// <summary>The keys of an object a member holds, at any depth below the document or an entry.</summary>
    public static class MemberObject
    {
        /// <summary>The type key of the subclass to construct in place of the member's own class.</summary>
        public const string Type = Entry.Type;
    }
}
