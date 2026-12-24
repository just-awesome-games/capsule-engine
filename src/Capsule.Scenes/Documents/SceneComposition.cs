using System.Numerics;
using Capsule.Assets;
using Capsule.Tiles;

namespace Capsule.Scenes;

// Composes a scene document into a scene: one entity per entry in authored order, each under its own entry's parent,
// then the scene's own members.
internal static class SceneComposition
{
    // Adds every entry's entity to scene and applies the document's members. Returns every texture and
    // sound the placements author, which the preload collects.
    internal static AssetCollection Compose(Scene scene, SceneContent content)
    {
        ArgumentNullException.ThrowIfNull(content.Document);
        ArgumentNullException.ThrowIfNull(content.Entities);

        // References are set once every entry is constructed. A reference may name a later entry.
        ReadOnlySpan<SceneDocumentEntry> entries = content.Document.Entries;
        AssetCollection assets = new();
        AuthoredMembers.Composition composition = new(content.Document, assets);
        Entity? parent = null;
        int depth = 0;
        for (int i = 0; i < entries.Length; i++)
        {
            SceneDocumentEntry entry = entries[i];
            AuthoredMembers authored = new(composition, entry.Authored, i);

            // Up from the last entity built, to the one this entry is nested in or to null for a root.
            for (; depth > entry.Depth; depth--)
            {
                parent = parent!.Parent;
            }

            Entity entity;
            try
            {
                entity = content.Entities.Create(entry.Spawn with { Type = entry.Type }, authored);
                if (parent is null)
                {
                    scene.Add(entity);
                }
                else
                {
                    entity.Parent = parent;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                throw authored.Refused(ex);
            }

            (parent, depth) = (entity, entry.Depth + 1);
            if (entry.Id is { } id)
            {
                composition.Placed.Add(id, entity);
            }

            // The size the scene authors, applied below, overrides the one its maps span.
            if (entity is TileMap map)
            {
                scene.Size = Vector2.Max(scene.Size, map.Size);
            }
        }

        composition.Link();

        // The scene's own members land once every entry is built, before a subclass constructor body runs.
        AuthoredMembers members = new(composition, content.Document.Authored, -1);
        try
        {
            (content.Apply ?? (static (_, members) => members.Declares()))(scene, members);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            throw members.Refused(ex);
        }

        composition.Link();
        return assets;
    }
}
