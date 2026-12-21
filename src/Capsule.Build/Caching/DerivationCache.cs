using System.Buffers.Binary;
using System.IO.Enumeration;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Capsule.Build.Scenes;
using Capsule.Build.Shaders;

namespace Capsule.Build.Caching;

/// <summary>
/// Every derivation the last run completed, read from <see cref="FileName"/> under the output
/// directory, and every one this run completes, written back when it ends.
/// </summary>
/// <remarks>
/// <para>
/// A derivation is reused when its stamp matches its entry and every file the entry wrote is still
/// there at the length and write time it recorded. Otherwise it runs, and its entry is replaced.
/// </para>
/// <para>
/// The file holds exactly the derivations the run that wrote it completed. It is written after every
/// file it vouches for, and a derivation that failed leaves no entry. A stale entry never skips the
/// work that would restore its files.
/// </para>
/// <para>
/// A derivation may read files its description cannot name before it runs, as an import reads the
/// files its source names. Its entry records them. The next run stamps it over the files that entry
/// recorded, and a file deleted since never matches.
/// </para>
/// </remarks>
internal sealed class DerivationCache
{
    internal const string FileName = "derivation-cache.json";

    private readonly string _path;

    private readonly DateTime _started;

    private readonly DateTime _previousStarted;

    private readonly CleanBuildJson? _previousClean;

    private readonly int _parallelism;

    private readonly ToolBuilds _tools;

    private readonly Dictionary<string, Dictionary<string, DerivationJson>> _previous = new(StringComparer.Ordinal);

    private readonly Dictionary<string, Dictionary<string, DerivationJson>> _completed = new(StringComparer.Ordinal);

    /// <summary>The hash of every file a derivation reads.</summary>
    internal ContentHashes Hashes { get; }

    private DerivationCache(
        string path,
        DateTime started,
        DateTime previousStarted,
        CleanBuildJson? previousClean,
        CapsuleBuild configuration,
        ContentHashes hashes)
    {
        _path = path;
        _started = started;
        _previousStarted = previousStarted;
        _previousClean = previousClean;
        _parallelism = configuration.Parallelism;
        _tools = new ToolBuilds(configuration.IdentifyTool);
        Hashes = hashes;
    }

    /// <summary>Reads the cache under <paramref name="outputDirectory"/>, a full path. A missing file, or one this build cannot read, is an empty cache.</summary>
    /// <param name="project">The full path of the project directory, which every path the cache records is relative to.</param>
    /// <param name="started">When this run started, on the output volume's clock, UTC. It took no hash before then.</param>
    /// <param name="requests">Every file this run found.</param>
    internal static DerivationCache Read(string project, string outputDirectory, DateTime started, IEnumerable<Request> requests, CapsuleBuild configuration)
    {
        string path = Path.Combine(outputDirectory, FileName);
        DerivationCacheJson? read = null;
        try
        {
            using FileStream file = File.OpenRead(path);
            read = JsonSerializer.Deserialize(file, DerivationCacheJsonContext.Default.DerivationCacheJson);
        }
        catch (Exception ex) when (ex is JsonException || PipelinePass.IsReportable(ex))
        {
            // The build's own cache. A file it cannot read is no cache, and every derivation runs.
        }

        read ??= new DerivationCacheJson();

        Dictionary<string, FileRecordJson> files = new(Keys.PathComparer);
        foreach ((string file, FileRecordJson? record) in read.Files)
        {
            if (record?.Sha256 is not null)
            {
                files.TryAdd(file, record);
            }
        }

        DerivationCache cache = new(path, started, read.Started, read.Clean, configuration, new ContentHashes(files, read.Started, requests, project));
        foreach ((string step, Dictionary<string, DerivationJson>? entries) in read.Derivations)
        {
            Dictionary<string, DerivationJson> byName = new(Keys.PathComparer);
            foreach ((string name, DerivationJson? entry) in entries ?? [])
            {
                if (entry is not null)
                {
                    byName.TryAdd(name, entry);
                }
            }

            cache._previous[step] = byName;
        }

        return cache;
    }

    /// <summary>
    /// A SHA-256 over <paramref name="step"/>, the build of the derivation's tool, its settings, and
    /// the path and content hash of each input and then of each file in <paramref name="read"/>.
    /// </summary>
    /// <param name="read">The files the derivation read beyond its inputs. One that is gone hashes as no content.</param>
    internal string Stamp(string step, Derivation derivation, IReadOnlyList<string> read)
    {
        using IncrementalHash stamp = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Add(stamp, step);
        Add(stamp, _tools.Of(derivation.Tool));
        Add(stamp, derivation.Settings);
        IReadOnlyList<string> inputs = derivation.Inputs;
        string[] hashes = new string[inputs.Count];
        Concurrently.For(hashes.Length, _parallelism, i => hashes[i] = Hashes.Of(inputs[i]));
        for (int i = 0; i < hashes.Length; i++)
        {
            Add(stamp, inputs[i]);
            Add(stamp, hashes[i]);
        }

        foreach (string file in read)
        {
            Add(stamp, file);
            Add(stamp, Hashes.OfPresent(file) ?? string.Empty);
        }

        return Convert.ToHexStringLower(stamp.GetHashAndReset());
    }

    /// <summary>
    /// The derivation's entry from the last run, when its stamp still matches and every file it wrote
    /// under <paramref name="written"/> is still there as it recorded. Safe to call concurrently.
    /// </summary>
    /// <param name="facts">How the entry's facts read, or null when the step keeps none.</param>
    /// <param name="value">The entry's facts, or the default when the step keeps none.</param>
    /// <returns>The entry to hand <see cref="Complete"/> once its files are claimed, or null when the derivation runs again.</returns>
    internal DerivationJson? Reusable<T>(string step, Derivation derivation, OutputFiles written, JsonTypeInfo<T>? facts, out T value)
    {
        value = default!;
        if (!_previous.TryGetValue(step, out Dictionary<string, DerivationJson>? entries)
            || !entries.TryGetValue(derivation.Name, out DerivationJson? entry)
            || entry.Stamp != Stamp(step, derivation, entry.Read ?? [])
            || entry.Outputs.Any(output => !written.Holds(output.Key, output.Value.Length, output.Value.Written)))
        {
            return null;
        }

        if (facts is not null)
        {
            try
            {
                if (entry.Facts is not { } element || element.Deserialize(facts) is not { } read)
                {
                    return null;
                }

                value = read;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return entry;
    }

    /// <summary>The entry for a derivation that just ran and succeeded. Safe to call concurrently.</summary>
    internal DerivationJson Entry<T>(string step, Derivation derivation, DerivedFiles files, T value, JsonTypeInfo<T>? facts)
    {
        string[] read = [.. files.Read.Where(file => !derivation.Inputs.Contains(file, Keys.PathComparer))];

        return new DerivationJson
        {
            Stamp = Stamp(step, derivation, read),
            Read = read.Length == 0 ? null : read,
            Outputs = files.Written.ToDictionary(
                static file => file.Path,
                static file => new FileRecordJson { Length = file.Length, Written = file.Written },
                StringComparer.Ordinal),
            Facts = facts is null ? null : JsonSerializer.SerializeToElement(value, facts),
        };
    }

    /// <summary>Records <paramref name="entry"/> as completed this run, replacing any entry the derivation had.</summary>
    /// <remarks>Safe to call concurrently.</remarks>
    internal void Complete(string step, string name, DerivationJson entry)
    {
        lock (_completed)
        {
            if (!_completed.TryGetValue(step, out Dictionary<string, DerivationJson>? entries))
            {
                entries = new Dictionary<string, DerivationJson>(Keys.PathComparer);
                _completed.Add(step, entries);
            }

            entries[name] = entry;
        }
    }

    /// <summary>
    /// Whether the last run completed with no defects or warnings under the same inputs, tools and options,
    /// and every file it left under <paramref name="written"/> still stands unchanged.
    /// </summary>
    internal bool IsClean(PipelinePass pass, IReadOnlyList<Request> walked, string written)
    {
        if (_previousClean is not { } clean)
        {
            return false;
        }

        // Every source must predate the last run's start so a same-tick edit is never trusted by timestamp alone.
        foreach (Request source in walked)
        {
            if (source.Written >= _previousStarted)
            {
                return false;
            }
        }

        string[] tileMaps = pass.Configuration.TileMaps ?? TileMapKeys.Built(written);
        if (CleanStamp(pass, walked, written, tileMaps, _previous, _previousStarted) is not { } stamp || stamp != clean.Stamp)
        {
            return false;
        }

        Dictionary<string, FileRecordJson> present = OutputsUnder(written);
        if (present.Count != clean.Outputs.Count)
        {
            return false;
        }

        foreach ((string file, FileRecordJson expected) in clean.Outputs)
        {
            if (!present.TryGetValue(file, out FileRecordJson? actual)
                || actual.Length != expected.Length
                || actual.Written != expected.Written)
            {
                return false;
            }
        }

        foreach ((string step, Dictionary<string, DerivationJson> entries) in _previous)
        {
            if (entries.Count > 0)
            {
                pass.Progress(step, $"{entries.Count} reused, 0 built");
            }
        }

        return true;
    }

    /// <summary>Captures a clean run's fingerprint and the outputs it left under <paramref name="written"/>.</summary>
    internal CleanBuildJson CaptureClean(PipelinePass pass, IReadOnlyList<Request> walked, string written, string[] tileMaps) => new()
    {
        Stamp = CleanStamp(pass, walked, written, tileMaps, _completed, previousStarted: null)!,
        Outputs = OutputsUnder(written),
    };

    /// <summary>Writes the cache through a temporary beside it, holding exactly the derivations this run completed.</summary>
    internal void Write() => Write(clean: null);

    /// <summary>Writes the cache through a temporary beside it, holding exactly the derivations this run completed.</summary>
    internal void Write(CleanBuildJson? clean)
    {
        DerivationCacheJson written = new()
        {
            Started = _started,
            Files = Hashes.Hashed.ToDictionary(static file => file.Key, static file => file.Value, StringComparer.Ordinal),
            // By step name, whichever lane completed first.
            Derivations = _completed.OrderBy(static step => step.Key, StringComparer.Ordinal).ToDictionary(StringComparer.Ordinal),
            Clean = clean,
        };

        // Each write has its own name. A concurrent build's write never shares or deletes it.
        string temporary = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (FileStream file = File.Create(temporary))
            {
                JsonSerializer.Serialize(file, written, DerivationCacheJsonContext.Default.DerivationCacheJson);
            }

            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    // A SHA-256 over the run's tools, configuration, shader tools, tile-map keys, walked sources and any
    // external reads outside the asset tree. Returns null when an external read is missing or as new as previousStarted.
    private string? CleanStamp(
        PipelinePass pass,
        IReadOnlyList<Request> walked,
        string written,
        string[] tileMaps,
        Dictionary<string, Dictionary<string, DerivationJson>> derivations,
        DateTime? previousStarted)
    {
        using IncrementalHash stamp = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Add(stamp, _tools.Of(typeof(AssetPipeline).Assembly));
        if (Assembly.GetEntryAssembly() is { } entry)
        {
            Add(stamp, _tools.Of(entry));
        }

        foreach ((string extension, IAssetImporter importer) in pass.Configuration.Claims.OrderBy(static claim => claim.Extension, StringComparer.Ordinal))
        {
            Add(stamp, extension);
            Add(stamp, importer.GetType().AssemblyQualifiedName ?? importer.GetType().FullName ?? string.Empty);
            Add(stamp, _tools.Of(importer.GetType().Assembly));
        }

        Add(stamp, pass.Requests.AssetRoot);
        Add(stamp, pass.Requests.Shipping ? 1 : 0);
        Add(stamp, pass.Configuration.TileSize ?? -1);
        Add(stamp, pass.Configuration.SourceLanguage);
        Add(stamp, pass.Configuration.FallbackLanguage ?? string.Empty);

        Add(stamp, tileMaps.Length);
        foreach (string key in tileMaps)
        {
            Add(stamp, key);
        }

        ShaderTools shaderTools = pass.Requests.ShaderTools;
        Add(stamp, shaderTools.Package);
        Add(stamp, ShaderLibraries.Stamp(shaderTools));
        foreach ((string format, string tool) in shaderTools.Further)
        {
            Add(stamp, format);
            Add(stamp, tool);
            Add(stamp, File.GetLastWriteTimeUtc(tool).Ticks);
        }

        Add(stamp, walked.Count);
        HashSet<string> walkedPaths = new(Keys.PathComparer);
        foreach (Request source in walked)
        {
            walkedPaths.Add(source.Path);
            Add(stamp, source.Path);
            Add(stamp, source.Length);
            Add(stamp, source.Written.Ticks);
        }

        string outputPrefix = BuildRequests.Relative(pass.Project, written) + "/";
        SortedSet<string> external = new(StringComparer.Ordinal);
        foreach (Dictionary<string, DerivationJson> step in derivations.Values)
        {
            foreach (DerivationJson item in step.Values)
            {
                foreach (string read in item.Read ?? [])
                {
                    if (!walkedPaths.Contains(read) && !read.StartsWith(outputPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        external.Add(read);
                    }
                }
            }
        }

        Add(stamp, external.Count);
        foreach (string read in external)
        {
            FileInfo file = new(pass.Full(read));
            Add(stamp, read);
            if (!file.Exists)
            {
                Add(stamp, 0);
                continue;
            }

            if (previousStarted is { } started && file.LastWriteTimeUtc >= started)
            {
                return null;
            }

            Add(stamp, 1);
            Add(stamp, file.Length);
            Add(stamp, file.LastWriteTimeUtc.Ticks);
        }

        return Convert.ToHexStringLower(stamp.GetHashAndReset());
    }

    // Every derived file under written, excluding the lock, the cache itself and tile-maps.txt (which the build
    // targets touch after each compile).
    private static Dictionary<string, FileRecordJson> OutputsUnder(string written)
    {
        Dictionary<string, FileRecordJson> outputs = new(Keys.PathComparer);
        if (!Directory.Exists(written))
        {
            return outputs;
        }

        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(written));
        EnumerationOptions options = new() { RecurseSubdirectories = true, AttributesToSkip = 0 };
        FileSystemEnumerable<(string Path, FileRecordJson Record)> files = new(
            full,
            (ref FileSystemEntry entry) =>
            {
                string directory = entry.Directory[full.Length..].ToString().Replace('\\', '/');
                string relative = directory.Length == 0
                    ? entry.FileName.ToString()
                    : string.Concat(directory.AsSpan(1), "/", entry.FileName);
                return (relative, new FileRecordJson { Length = entry.Length, Written = entry.LastWriteTimeUtc.UtcDateTime });
            },
            options)
        {
            ShouldIncludePredicate = static (ref FileSystemEntry entry) => !entry.IsDirectory,
        };

        foreach ((string path, FileRecordJson record) in files)
        {
            if (Keys.PathComparer.Equals(path, AssetPipeline.LockFile)
                || Keys.PathComparer.Equals(path, FileName)
                || Keys.PathComparer.Equals(path, TileMapKeys.FileName))
            {
                continue;
            }

            outputs[path] = record;
        }

        return outputs;
    }

    // Each part is prefixed with its length. No two lists of parts hash the same bytes.
    private static void Add(IncrementalHash hash, string part)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(part);
        Span<byte> length = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
        hash.AppendData(length);
        hash.AppendData(bytes);
    }

    private static void Add(IncrementalHash hash, long value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        hash.AppendData(bytes);
    }
}
