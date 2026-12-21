using Capsule.Build.Caching;
using Capsule.Build.Sheets;

namespace Capsule.Build.Animations;

/// <summary>
/// Reads every animation library and declares it as a class of its library, its clips and the names of its parts,
/// channels and events. A misspelt clip or name is a compile error, and no library ships beside the executable.
/// </summary>
internal static class AnimStep
{
    private const string Step = "animations";

    /// <param name="sheets">Every sheet that read, by key, whose frames and clips sprite values name.</param>
    internal static void Run(PipelinePass pass, IReadOnlyDictionary<string, Sheet> sheets)
    {
        foreach ((Source anim, Anim document) in pass.Each(
            Step,
            pass.Of(AssetType.Animations),
            Derivation.Of,
            (source, _) => AnimFile.Read(pass.Full(source.Path)),
            DerivationCacheJsonContext.Default.Anim))
        {
            // Checked on every run, since the sheets are not the library's. A sheet that failed its own read has
            // reported that, and the library waits for it.
            string? defect = null;
            bool waits = false;
            foreach ((SheetMember member, bool clip) in document.Frames.Select(static frame => (frame, false)).Concat(document.SpriteClips.Select(static clip => (clip, true))))
            {
                if (!sheets.TryGetValue(member.Sheet, out Sheet sheet))
                {
                    waits |= pass.Of(AssetType.Sheets).Any(source => string.Equals(source.Key, member.Sheet, StringComparison.Ordinal));
                    defect ??= waits ? null : $"names sheet \"{member.Sheet}{AssetType.Sheets.Extensions[0]}\", which this game does not ship. Name a sheet authored under Assets/.";
                }
                else if (clip ? !sheet.Clips.Any(declared => declared.Name == member.Name) : !sheet.Frames.Any(declared => declared.Name == member.Name && !declared.IsEmpty))
                {
                    string kind = clip ? "clip" : "frame";
                    defect ??= $"names {kind} \"{member.Name}\" of \"{member.Sheet}{AssetType.Sheets.Extensions[0]}\", which has no {kind} of that name. Name one of its {kind}s.";
                }
            }

            if (defect is not null)
            {
                pass.Fail(anim.Path, defect);
            }
            else if (!waits)
            {
                pass.Declare(anim, document, AnimMembers.Write);
            }
        }
    }
}
