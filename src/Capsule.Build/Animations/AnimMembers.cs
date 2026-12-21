using System.Text;
using Capsule.Assets;
using Capsule.Build.Registry;
using Capsule.Build.Sheets;

namespace Capsule.Build.Animations;

/// <summary>
/// Writes a library's member: a class holding the library, each clip of it, and each part, channel and event name as a
/// constant.
/// </summary>
/// <remarks>Keys and rest values are constant data one call builds into the library, and the code does not grow per key.</remarks>
internal static class AnimMembers
{
    /// <summary>The generated class a library's clips are declared on.</summary>
    internal const string ClipsClass = "Clips";

    /// <summary>The generated class a library's part names are declared on.</summary>
    internal const string PartsClass = "Parts";

    /// <summary>The generated class a library's channel names are declared on.</summary>
    internal const string ChannelsClass = "Channels";

    /// <summary>The generated class a library's event names are declared on.</summary>
    internal const string EventsClass = "Events";

    internal static void Write(StringBuilder code, string indent, string identifier, Source anim, Anim document)
    {
        string member = GeneratedClass.Open(code, indent, $"The animation library <c>{anim.Key}{anim.Extension}</c>.", identifier);
        string argument = member + "    ";
        AnimTrack[] tracks = [.. document.Clips.SelectMany(static clip => clip.Tracks)];
        int trackEnd = 0;
        int eventEnd = 0;

        code.Append(member).AppendLine("/// <summary>The parts, rest pose, channels, events and clips every animator playing these clips is built on.</summary>");
        code.Append(member).Append("public static ").Append(GeneratedTypes.AnimationLibrary).Append(" Library { get; } = ")
            .Append(GeneratedTypes.AnimationTables).AppendLine(".Library(");
        Argument(code, argument, document.Parts.Select(Literal.Of));
        Argument(code, argument, document.Channels.Select(Literal.Of));
        Argument(code, argument, document.Events.Select(Literal.Of));
        Argument(code, argument, document.Frames.Select(frame => $"{SheetMembers.ClassOf(frame.Sheet)}.{SheetMembers.FramesClass}.{AssetPaths.Identifier(frame.Name)}"));
        Argument(code, argument, document.SpriteClips.Select(clip => $"{SheetMembers.ClassOf(clip.Sheet)}.{SheetMembers.ClipsClass}.{AssetPaths.Identifier(clip.Name)}"));
        Argument(code, argument, document.Owned.SelectMany(static owned => new[] { owned.Target, (int)owned.Property, owned.Rest is null ? 0 : 1 }).Select(Literal.Of));
        Argument(code, argument, document.Owned.SelectMany(static owned => owned.Rest ?? []).Select(Literal.Of));
        Argument(code, argument, document.Clips.Select(static clip => Literal.Of(clip.Name)));
        Argument(code, argument, document.Clips.Select(static clip => Literal.Of(clip.Duration)));
        Argument(code, argument, document.Clips.Select(static clip => clip.Loop ? "true" : "false"));
        Argument(code, argument, document.Clips.Select(clip => Literal.Of(trackEnd += clip.Tracks.Length)));
        Argument(code, argument, tracks.SelectMany(static track => new[] { track.Target, (int)track.Property, track.Ticks.Length }).Select(Literal.Of));
        Argument(code, argument, tracks.SelectMany(static track => track.Ticks).Select(Literal.Of));
        Argument(code, argument, tracks.SelectMany(static track => track.Modes).Select(static mode => Literal.Of(mode)));
        Argument(code, argument, tracks.SelectMany(static track => track.Values).Select(Literal.Of));
        Argument(code, argument, document.Clips.Select(clip => Literal.Of(eventEnd += clip.EventTicks.Length)));
        Argument(code, argument, document.Clips.SelectMany(static clip => clip.EventTicks).Select(Literal.Of));
        Argument(code, argument, document.Clips.SelectMany(static clip => clip.EventNames).Select(Literal.Of), last: true);

        // Each member holds one clip of the library, which every animator playing it shares.
        code.AppendLine();
        string clips = GeneratedClass.Open(code, member, "Every clip this library plays.", ClipsClass);
        for (int i = 0; i < document.Clips.Length; i++)
        {
            AnimClip clip = document.Clips[i];
            if (i > 0)
            {
                code.AppendLine();
            }

            code.Append(clips).Append("/// <summary><c>").Append(clip.Name).Append("</c>: ")
                .Append(Literal.Of(clip.Duration)).Append(" ticks, ").Append(clip.Loop ? "looping" : "played once").AppendLine(".</summary>");
            code.Append(clips).Append("public static ").Append(GeneratedTypes.AnimationClip).Append(' ').Append(AssetPaths.Identifier(clip.Name))
                .Append(" { get; } = Library.Clip(").Append(Literal.Of(clip.Name)).AppendLine(");");
        }

        GeneratedClass.Close(code, member);

        // A library declaring no part gets no empty class, and naming Parts is then a compile error. Channels and events
        // work the same way.
        SheetMembers.WriteNames(code, member, PartsClass, "Every part this library binds, by the name its code gives the part's entity.", document.Parts);
        SheetMembers.WriteNames(code, member, ChannelsClass, "Every channel this library's clips key, by name.", document.Channels);
        SheetMembers.WriteNames(code, member, EventsClass, "Every event this library's clips raise, by name.", document.Events);
        GeneratedClass.Close(code, indent);
    }

    // One argument of the library's call: a collection expression of the values on its own line.
    private static void Argument(StringBuilder code, string indent, IEnumerable<string> values, bool last = false) =>
        code.Append(indent).Append('[').AppendJoin(", ", values).AppendLine(last ? "]);" : "],");
}
