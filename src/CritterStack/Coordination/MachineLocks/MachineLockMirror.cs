using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CritterStack.Coordination.MachineLocks;

/// <summary>
/// The machine lock mirrored to the file convention it replaces: <c>~/.critter-gate/LOCK</c>, one human-readable line while the lock is
/// held, deleted when it is released or expires. A session that only knows the README's convention (check for LOCK, wait while it is
/// there) keeps working.
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ <b>It never deletes a LOCK it did not write.</b> Its own line starts with <see cref="Prefix"/> and carries the acquisition's id,
/// and only a line naming an acquisition THIS store knows (the one held, or one released or expired) is its own. Anything else is
/// someone else's: a hand-written LOCK, or another critterstack's. While one is there the machine is held by an external holder
/// (<see cref="ExternalHolder"/>), and an acquire waits for the file to go.
/// </para>
/// <para>
/// The directory is <c>CritterStack:MachineLockPath</c>, else <c>~/.critter-gate</c>, and only for a server that binds with Kestrel
/// (<see cref="From"/>): an in-process test host touches no file unless a test names a directory, so no test ever reads or writes this
/// machine's own LOCK. <c>CritterStack:MachineLockMirror=false</c> turns it off.
/// </para>
/// </remarks>
public sealed class MachineLockMirror
{
    public const string PathSetting = "CritterStack:MachineLockPath";
    public const string EnabledSetting = "CritterStack:MachineLockMirror";

    public const string FileName = "LOCK";

    /// <summary>Every line this writes starts so: <c>critterstack machine lock 3f2a…: …</c>.</summary>
    public const string Prefix = "critterstack machine lock ";

    private readonly ILogger _logger;
    private readonly Lock _gate = new();

    /// <param name="directory">The folder the LOCK file lives in; null turns the mirror off (nothing is read or written).</param>
    public MachineLockMirror(string? directory, ILogger? logger = null)
    {
        Directory = string.IsNullOrWhiteSpace(directory) ? null : directory;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>The folder, or null when the mirror is off.</summary>
    public string? Directory { get; }

    public string? FilePath => Directory is null ? null : Path.Combine(Directory, FileName);

    /// <summary>The default folder: <c>~/.critter-gate</c>.</summary>
    public static string DefaultDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".critter-gate");

    /// <summary>The mirror a host gets: the configured folder, else the default for a server that binds with Kestrel, else none.</summary>
    public static MachineLockMirror From(IConfiguration configuration, bool bindsSockets, ILogger? logger = null)
    {
        if (!configuration.GetValue(EnabledSetting, true)) return new MachineLockMirror(null, logger);
        if (configuration[PathSetting] is { Length: > 0 } configured) return new MachineLockMirror(configured, logger);
        return new MachineLockMirror(bindsSockets ? DefaultDirectory : null, logger);
    }

    /// <summary>The line written for a held lock.</summary>
    public static string Line(MachineLock state)
    {
        var line = $"{Prefix}{state.LockId:N}: held by {state.Holder}";
        if (state.Reason is { } reason) line += $" ({oneLine(reason)})";
        if (state.ReservedFor.Count > 0) line += $", reserved for {string.Join(", ", state.ReservedFor)}";
        if (state.Since is { } since) line += $", since {since.UtcDateTime:yyyy-MM-dd HH:mm}Z";
        if (state.ExpiresAt is { } expires) line += $", lease until {expires.UtcDateTime:yyyy-MM-dd HH:mm}Z";
        return line + " — release with `critterstack lock release` or release_machine_lock";
    }

    /// <summary>The acquisition id an own line names, or null for any other line.</summary>
    public static Guid? OwnId(string? line)
    {
        if (line is null || !line.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var rest = line[Prefix.Length..];
        var colon = rest.IndexOf(':');
        return colon > 0 && Guid.TryParseExact(rest[..colon], "N", out var id) ? id : null;
    }

    /// <summary>The LOCK file's first line, or null when there is no file (or the mirror is off). Never throws.</summary>
    public string? ReadLine()
    {
        if (FilePath is not { } path) return null;
        try
        {
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path);
            var first = text.Split('\n', 2)[0].Trim();
            // An empty LOCK is still a LOCK: the convention is the file, not its words.
            return first.Length > 0 ? first : "(an empty LOCK file)";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(e, "Could not read {Path}", path);
            return null;
        }
    }

    /// <summary>The line of a LOCK this store did not write, or null: no file, the mirror off, or a line naming an acquisition
    /// <paramref name="state"/> knows.</summary>
    public string? ExternalHolder(MachineLock? state)
    {
        var line = ReadLine();
        if (line is null) return null;
        return knows(state, OwnId(line)) ? null : line;
    }

    /// <summary>
    /// Bring the file into line with the lock: write the line while it is held (unless someone else's LOCK is there, which is left as it
    /// is), delete this store's own line once it is not. Never throws: the file mirrors the lock, it never decides it.
    /// </summary>
    public void Sync(MachineLock? state, DateTimeOffset now)
    {
        if (FilePath is not { } path) return;

        lock (_gate)
        {
            try
            {
                var line = ReadLine();
                var own = line is not null && knows(state, OwnId(line));

                if (state is not null && state.IsHeldAt(now))
                {
                    if (line is not null && !own) return;
                    var wanted = Line(state);
                    if (line == wanted) return;

                    System.IO.Directory.CreateDirectory(Directory!);
                    var temporary = path + $".{Environment.ProcessId}.tmp";
                    File.WriteAllText(temporary, wanted + "\n");
                    File.Move(temporary, path, overwrite: true);
                    return;
                }

                if (own) File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(e, "Could not mirror the machine lock to {Path}", path);
            }
        }
    }

    // An id this store knows: the acquisition held now, or one it released or saw expire.
    private static bool knows(MachineLock? state, Guid? id)
        => id is { } known && state is not null && (state.LockId == known || state.Ended.Contains(known));

    private static string oneLine(string text) => text.ReplaceLineEndings(" ");
}
