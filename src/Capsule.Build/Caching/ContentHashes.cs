using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Capsule.Build.Caching;

/// <summary>
/// The SHA-256 of each file a derivation reads, one kept per file for the run.
/// </summary>
/// <remarks>
/// A file whose length and write time match the last run's record reuses that record's hash without
/// being read. Derivations read hashes concurrently, and two reading one file at once may both hash
/// it. Only <see cref="Found"/> runs alone.
/// </remarks>
internal sealed class ContentHashes
{
    private readonly IReadOnlyDictionary<string, FileRecordJson> _previous;

    private readonly DateTime _previousStarted;

    private readonly DateTime _started;

    // What stands in for the hash of a file that changed under this run. No other run makes it, and none is told of it.
    private readonly string _stale;

    private readonly string _project;

    private readonly Dictionary<string, Request> _walked = new(Keys.PathComparer);

    private readonly ConcurrentDictionary<string, FileRecordJson> _hashed = new(Keys.PathComparer);

    /// <param name="previous">The last run's records by path.</param>
    /// <param name="previousStarted">When the last run started, on the output volume's clock, UTC.</param>
    /// <param name="started">When this run started, on the same clock.</param>
    /// <param name="walked">Every file this run found, with the length and write time it found.</param>
    /// <param name="project">The full path of the project directory, which every path is relative to.</param>
    internal ContentHashes(IReadOnlyDictionary<string, FileRecordJson> previous, DateTime previousStarted, DateTime started, IEnumerable<Request> walked, string project)
    {
        _previous = previous;
        _previousStarted = previousStarted;
        _started = started;
        _stale = $"changed under the run of {started:O}";
        _project = project;
        foreach (Request request in walked)
        {
            _walked[request.Path] = request;
        }
    }

    /// <summary>
    /// Every file hashed this run in ordinal path order, each with the length and write time it was hashed at. One that
    /// changed under the run is left out.
    /// </summary>
    internal IEnumerable<KeyValuePair<string, FileRecordJson>> Hashed =>
        _hashed.Where(file => file.Value.Sha256 != _stale).OrderBy(static file => file.Key, StringComparer.Ordinal);

    /// <summary>Adds files the run wrote after its walk, each with the hash of the bytes it wrote.</summary>
    internal void Found(IEnumerable<Request> written)
    {
        foreach (Request request in written)
        {
            _walked[request.Path] = request;
        }
    }

    /// <summary>The hash <see cref="Of"/> reads, or null when no file is at <paramref name="path"/>.</summary>
    internal string? OfPresent(string path) =>
        _hashed.ContainsKey(path) || _walked.ContainsKey(path) || File.Exists(Full(path)) ? Of(path) : null;

    /// <summary>The lower-case hex SHA-256 of the file at <paramref name="path"/>.</summary>
    internal string Of(string path)
    {
        if (_hashed.TryGetValue(path, out FileRecordJson? known))
        {
            return known.Sha256!;
        }

        if (!_walked.TryGetValue(path, out Request found))
        {
            // First met after a derivation read it. One saved since the run started may have held something else then.
            FileInfo file = new(Full(path));
            found = new Request(path, file.Length, file.LastWriteTimeUtc, Sha256: file.LastWriteTimeUtc < _started ? null : _stale);
        }

        // The last run took every hash after its start. An edit that kept a file's length and write time
        // came before that start only when the write time is strictly earlier than the start's tick.
        FileRecordJson record = _previous.TryGetValue(path, out FileRecordJson? previous)
            && previous.Length == found.Length && previous.Written == found.Written && found.Written < _previousStarted
                ? previous
                : new FileRecordJson { Length = found.Length, Written = found.Written, Sha256 = found.Sha256 ?? Hash(Full(path), found) };

        // Two derivations reading one file may both hash it. Both hashes are the same.
        return _hashed.GetOrAdd(path, record).Sha256!;
    }

    // Every path is keyed relative to the project directory, and opened at its full path.
    private string Full(string path) => Path.GetFullPath(path, _project);

    // Stale for a file saved since the run found it. A derivation may have read what it held before.
    private string Hash(string path, in Request found)
    {
        string hash;
        using (FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
        {
            hash = Convert.ToHexStringLower(SHA256.HashData(file));
        }

        FileInfo now = new(path);

        return now.Length == found.Length && now.LastWriteTimeUtc == found.Written ? hash : _stale;
    }
}
