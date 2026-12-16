using System.Numerics;
using Capsule.Diagnostics;
using Capsule.Scenes;

namespace Capsule.Runtime.DevTools.Recordings;

internal enum HostActKind : byte
{
    Restart = 1,
    Load = 2,
    Move = 3,
    Command = 4,
    Exit = 5,
}

// Whose panel a command came from. An entity is named by its tree path.
internal enum PanelSubject : byte
{
    Scene = 0,
    Camera = 1,
    Entity = 2,

    // The run's game scene, and an entity it holds.
    Game = 3,
    GameEntity = 4,
}

// How the overlay, a replay and a trace build a subject's panel and number its repeated labels.
internal static class PanelSubjects
{
    // Refills panel with the rows of the scene, of its camera, or of entity. scene is the game scene for the
    // game's subjects.
    internal static void Fill(DebugPanel panel, Scene scene, PanelSubject subject, Entity? entity)
    {
        panel.Clear();
        switch (subject)
        {
            case PanelSubject.Scene or PanelSubject.Game:
                scene.RunDebugPanel(panel);
                break;
            case PanelSubject.Camera:
                scene.Camera.RunDebugPanel(panel);
                break;
            default:
                entity!.RunDebugPanel(panel);
                break;
        }
    }

    // Whether subject names an entity, whose act then carries its path.
    internal static bool NamesEntity(PanelSubject subject) => subject is PanelSubject.Entity or PanelSubject.GameEntity;

    // How many rows before index share its label and its kind, a command and a toggle counting as one
    // kind. A command is recorded by it, and a trace numbers a repeated section by it.
    internal static int Occurrence(ReadOnlySpan<DebugPanelRow> rows, int index)
    {
        DebugPanelRow row = rows[index];
        int occurrence = 0;
        for (int before = 0; before < index; before++)
        {
            if (rows[before].Label == row.Label && (IsAct(rows[before]) ? IsAct(row) : rows[before].Kind == row.Kind))
            {
                occurrence++;
            }
        }

        return occurrence;
    }

    // The command or toggle Occurrence numbers occurrence among those labelled label, or null.
    internal static Action? Find(ReadOnlySpan<DebugPanelRow> rows, string label, int occurrence)
    {
        for (int index = 0; index < rows.Length; index++)
        {
            if (IsAct(rows[index]) && rows[index].Label == label && Occurrence(rows, index) == occurrence)
            {
                return rows[index].Activate;
            }
        }

        return null;
    }

    private static bool IsAct(in DebugPanelRow row) => row.Kind is DebugPanelRowKind.Command or DebugPanelRowKind.Toggle;
}

// An overlay act a recording holds and a replay repeats at the same tick. Name is a Load's registration
// or a Command's row label. Occurrence counts the same-labelled commands and toggles before it in its
// panel. Path is a Move's or an entity panel's entity: its root's index among the roots, then a child
// index per level.
internal readonly record struct HostAct(
    HostActKind Kind,
    string? Name = null,
    int[]? Path = null,
    Vector2 Point = default,
    PanelSubject Subject = PanelSubject.Scene,
    int Occurrence = 0)
{
    internal static HostAct Restart() => new(HostActKind.Restart);

    internal static HostAct Exit() => new(HostActKind.Exit);

    internal static HostAct Load(string registration) => new(HostActKind.Load, registration);

    internal static HostAct Move(Entity entity, Vector2 point) => new(HostActKind.Move, Path: EntityPath.Of(entity), Point: point);

    internal static HostAct Command(PanelSubject subject, Entity? entity, string label, int occurrence) =>
        new(HostActKind.Command, label, entity is null ? null : EntityPath.Of(entity), Subject: subject, Occurrence: occurrence);
}

// An entity's place in its scene's tree, which names it across runs.
internal static class EntityPath
{
    internal static int[] Of(Entity entity)
    {
        List<int> path = [];
        Entity current = entity;
        while (current.Parent is { } parent)
        {
            path.Add(SlotOf(parent.Children, current));
            current = parent;
        }

        int root = 0;
        foreach (Entity held in current.Scene.Entities)
        {
            if (ReferenceEquals(held, current))
            {
                break;
            }

            if (held.Parent is null)
            {
                root++;
            }
        }

        path.Add(root);
        path.Reverse();

        return [.. path];
    }

    // Null when the scene holds nothing at that path.
    internal static Entity? Find(Scene scene, int[] path)
    {
        if (path.Length == 0)
        {
            return null;
        }

        Entity? found = null;
        int root = 0;
        foreach (Entity held in scene.Entities)
        {
            if (held.Parent is null && root++ == path[0])
            {
                found = held;
                break;
            }
        }

        for (int level = 1; found is not null && level < path.Length; level++)
        {
            ReadOnlySpan<Entity> children = found.Children;
            found = (uint)path[level] < (uint)children.Length ? children[path[level]] : null;
        }

        return found is not null && ReferenceEquals(found.SceneOrNull, scene) ? found : null;
    }

    private static int SlotOf(ReadOnlySpan<Entity> entities, Entity entity)
    {
        for (int index = 0; index < entities.Length; index++)
        {
            if (ReferenceEquals(entities[index], entity))
            {
                return index;
            }
        }

        return -1;
    }
}
