using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace CritterStack.Persistence;

/// <summary>What the start-up did about a store written under the earlier names.</summary>
/// <param name="Migrated">A store was copied under the new names.</param>
/// <param name="Failed">The migration was needed and did not finish: the earlier file is untouched, and the server must not start.</param>
public sealed record StoreMigrationResult(bool Migrated, bool Failed, string? Message)
{
    public static readonly StoreMigrationResult NotNeeded = new(false, false, null);
}

/// <summary>
/// The one-time move of a store written by an earlier version, under the names critterstack's code had before
/// critterstack#72, to today's names. ⚠️ This file, its tests and the two fixtures they read are the only places that
/// still spell the earlier name, because a migration has to name what it migrates from.
/// </summary>
/// <remarks>
/// <para>
/// What the store keys on, and so what has to move: every table, index, view, trigger and constraint carried the earlier
/// prefix (<see cref="EarlierPrefix"/>); every event row's <c>dotnet_type</c> names its type by namespace and assembly,
/// which is how Fisher resolves it on read (a name that no longer loads is a row silently skipped), and a
/// <c>Compacted&lt;T&gt;</c> names its argument the same way inside its own; documents record their type's full name;
/// Wolverine's envelopes record message type names; the live subscription's progress is kept under its name; and two
/// strings live in the JSON itself, the anonymous actor and the base-fix marker in briefs.
/// </para>
/// <para>
/// A NEW file is built rather than the old one renamed in place: the old schema's own DDL with the names replaced, every
/// row copied, then the rewrites, all in one transaction, checked before it is put in place. The earlier file is never
/// written to, so it stays a complete backup, and an FTS5 table (whose <c>content=</c> names its source view inside its
/// DDL) and constraint names come out right with no special case. Fisher then brings the schema current on start, as it
/// does for any older file.
/// </para>
/// </remarks>
public static class EarlierStoreMigration
{
    // ⚠️ The earlier names, spelled here because this is what the migration migrates from.
    public const string EarlierFileName = "stoat.db";
    public const string EarlierPrefix = "stoat_";
    public const string EarlierCodeName = "Stoat";
    public const string EarlierSubscription = "stoat-live";
    public const string EarlierAnonymousActor = "stoat-ui";
    public const string EarlierBaseFixMarker = "stoat-base-red:";
    public const string EarlierModelName = "Stoat";

    public const string CurrentPrefix = CritterStackStorage.SchemaName + "_";
    public const string CurrentCodeName = "CritterStack";
    public const string CurrentSubscription = CritterStackStorage.LiveSubscription;
    public const string CurrentAnonymousActor = "critterstack-ui";
    public const string CurrentBaseFixMarker = Coordination.GitHub.BaseBreaks.MarkerPrefix;

    /// <summary>Where the earlier file goes when the migration replaces a file named outright by a connection string.</summary>
    public const string BackupSuffix = ".before-rename";

    private const string eventsTable = "fi_events";
    private static readonly string[] ftsShadows = ["_data", "_idx", "_content", "_docsize", "_config"];

    /// <summary>
    /// Migrate the store the connection string names, when it needs it: the default file absent and an earlier
    /// <see cref="EarlierFileName"/> beside it, or the named file itself still under the earlier names.
    /// </summary>
    public static StoreMigrationResult Run(string connectionString)
    {
        if (CritterStackDatabaseFile.PathOf(connectionString) is not { } target) return StoreMigrationResult.NotNeeded;

        if (File.Exists(target))
        {
            if (hasTable(target, CurrentPrefix + eventsTable) || !hasTable(target, EarlierPrefix + eventsTable))
            {
                return StoreMigrationResult.NotNeeded;
            }

            return Migrate(target, target);
        }

        var earlier = Path.Combine(Path.GetDirectoryName(target)!, EarlierFileName);
        return File.Exists(earlier) && hasTable(earlier, EarlierPrefix + eventsTable)
            ? Migrate(earlier, target)
            : StoreMigrationResult.NotNeeded;
    }

    /// <summary>
    /// Copy <paramref name="source"/> to <paramref name="target"/> under today's names. With the two the same file, the
    /// earlier one is kept beside it with <see cref="BackupSuffix"/>; otherwise the source is never touched.
    /// </summary>
    public static StoreMigrationResult Migrate(string source, string target)
    {
        var building = target + ".migrating";
        try
        {
            deleteDatabase(building);
            var counted = build(source, building);
            var warnings = check(building, counted);

            SqliteConnection.ClearAllPools();
            if (source == target)
            {
                var backup = target + BackupSuffix;
                deleteDatabase(backup);
                foreach (var suffix in new[] { "", "-wal", "-shm" })
                {
                    if (File.Exists(target + suffix)) File.Move(target + suffix, backup + suffix);
                }

                File.Move(building, target);
                return new StoreMigrationResult(true, false,
                    $"critterstack: moved the store in {target} to critterstack's names ({counted[EarlierPrefix + eventsTable]} events). "
                    + $"The file as it was is kept as {backup}." + warnings);
            }

            File.Move(building, target);
            return new StoreMigrationResult(true, false,
                $"critterstack: copied the store in {source} to {target} under critterstack's names ({counted[EarlierPrefix + eventsTable]} events). "
                + $"{source} was left exactly as it was: delete it once you no longer want it as a backup." + warnings);
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SqliteConnection.ClearAllPools();
            try { deleteDatabase(building); } catch (IOException) { }

            return new StoreMigrationResult(false, true,
                $"critterstack did not start: the store in {source} could not be moved to critterstack's names ({e.Message}). "
                + $"{source} was left exactly as it was.");
        }
    }

    /// <summary>
    /// Take every half of the Event Model critterstack published under its earlier name out of the console's Event Model store
    /// (Bobcat.Ui's, not the SQLite file), so the model picker no longer offers it: today's model is
    /// <see cref="Coordination.EventModel.OwnEventModel.ModelName"/>, published again at start-up, and a spec run pushes its half
    /// under it. Returns how many halves went; a store with none is left as it is, so after the first start this does nothing.
    /// </summary>
    public static int ForgetEarlierModel(global::Bobcat.Ui.EventModel.EventModelStore store)
    {
        var removed = 0;
        foreach (var model in store.Models().Where(x => x.Name == EarlierModelName).ToList())
        {
            foreach (var half in model.Sources.ToList())
            {
                if (store.Remove(half.Source, model.Name)) removed++;
            }
        }

        return removed;
    }

    /// <summary>
    /// A type name as the store records it, under today's names: <c>{ns}.T, {asm}</c> for an event, <c>{ns}.T</c> for a
    /// document or a message, and the same inside a generic argument (<c>Compacted`1[[{ns}.T, {asm}, Version=…]]</c>).
    /// Any other type is left as it is.
    /// </summary>
    public static string RenameType(string name)
    {
        var renamed = Regex.Replace(name, $@"(?<=^|\[){EarlierCodeName}\.", CurrentCodeName + ".");
        return Regex.Replace(renamed, $@"(?<=, ){EarlierCodeName}(?=,|\]|$)", CurrentCodeName);
    }

    /// <summary>A schema object's name or its DDL, under today's prefix.</summary>
    public static string RenameObject(string sql) => sql.Replace(EarlierPrefix, CurrentPrefix, StringComparison.Ordinal);

    private sealed record SchemaObject(string Type, string Name, string Sql);

    private static Dictionary<string, long> build(string source, string building)
    {
        using var connection = open(building);
        execute(connection, $"ATTACH DATABASE {literal(source)} AS earlier");

        var objects = new List<SchemaObject>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "select type, name, sql from earlier.sqlite_master where sql is not null order by rowid";
            using var reader = command.ExecuteReader();
            while (reader.Read()) objects.Add(new SchemaObject(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        var virtualTables = objects.Where(x => x.Type == "table" && isVirtual(x)).ToList();
        foreach (var fts in virtualTables)
        {
            if (!fts.Sql.Contains("content=", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"{fts.Name} keeps its own content, which this migration does not copy");
            }
        }

        bool isShadow(SchemaObject x) => virtualTables.Any(v => ftsShadows.Any(s => x.Name == v.Name + s));
        var tables = objects.Where(x => x.Type == "table" && !isVirtual(x) && !isShadow(x) && !x.Name.StartsWith("sqlite_")).ToList();

        var counted = new Dictionary<string, long>();
        using var transaction = connection.BeginTransaction();

        foreach (var table in tables) execute(connection, RenameObject(table.Sql));
        foreach (var fts in virtualTables) execute(connection, RenameObject(fts.Sql));
        foreach (var view in objects.Where(x => x.Type == "view")) execute(connection, RenameObject(view.Sql));

        foreach (var table in tables)
        {
            execute(connection, $"INSERT INTO main.{quote(RenameObject(table.Name))} SELECT * FROM earlier.{quote(table.Name)}");
            counted[table.Name] = scalar(connection, $"select count(*) from earlier.{quote(table.Name)}");
        }

        // AUTOINCREMENT's high-water mark, not just the rows left: compaction deletes events, and a sequence restarted at
        // the highest seq_id still there would hand out numbers the daemon has already gone past.
        if (scalar(connection, "select count(*) from earlier.sqlite_master where name = 'sqlite_sequence'") > 0)
        {
            execute(connection, "DELETE FROM main.sqlite_sequence");
            execute(connection,
                $"INSERT INTO main.sqlite_sequence(name, seq) SELECT replace(name, '{EarlierPrefix}', '{CurrentPrefix}'), seq FROM earlier.sqlite_sequence");
        }

        foreach (var index in objects.Where(x => x.Type == "index")) execute(connection, RenameObject(index.Sql));
        foreach (var trigger in objects.Where(x => x.Type == "trigger")) execute(connection, RenameObject(trigger.Sql));

        foreach (var fts in virtualTables)
        {
            var name = quote(RenameObject(fts.Name));
            execute(connection, $"INSERT INTO {name}({name}) VALUES('rebuild')");
        }

        rewrite(connection);

        transaction.Commit();
        execute(connection, "DETACH DATABASE earlier");
        return counted;
    }

    private static void rewrite(SqliteConnection connection)
    {
        foreach (var table in tablesIn(connection))
        {
            var columns = columnsOf(connection, table);

            foreach (var column in columns.Where(x => x is "dotnet_type" or "message_type"))
            {
                foreach (var name in distinct(connection, table, column))
                {
                    var renamed = RenameType(name);
                    if (renamed == name) continue;

                    using var command = connection.CreateCommand();
                    command.CommandText = $"UPDATE {quote(table)} SET {column} = $new WHERE {column} = $old";
                    command.Parameters.AddWithValue("$new", renamed);
                    command.Parameters.AddWithValue("$old", name);
                    command.ExecuteNonQuery();
                }
            }

            foreach (var column in columns.Where(x => x is "name" or "projection_name" or "shard_name"))
            {
                execute(connection,
                    $"UPDATE {quote(table)} SET {column} = '{CurrentSubscription}' || substr({column}, {EarlierSubscription.Length + 1}) "
                    + $"WHERE substr({column}, 1, {EarlierSubscription.Length}) = '{EarlierSubscription}'");
            }

            if (columns.Contains("data") && (table.Contains("_fi_events") || table.Contains("_fi_doc_")))
            {
                execute(connection,
                    $"UPDATE {quote(table)} SET data = replace(replace(data, '\"{EarlierAnonymousActor}\"', '\"{CurrentAnonymousActor}\"'), "
                    + $"'{EarlierBaseFixMarker}', '{CurrentBaseFixMarker}') "
                    + $"WHERE instr(data, '\"{EarlierAnonymousActor}\"') > 0 OR instr(data, '{EarlierBaseFixMarker}') > 0");
            }
        }
    }

    /// <summary>
    /// The migrated file says no earlier name, holds every row the source did, and every type of critterstack's it names
    /// loads. A type critterstack no longer has at all (removed from the code, so unreadable before as after) is said,
    /// not refused; one that exists under another name than the one written is a migration fault, and refused.
    /// </summary>
    private static string check(string building, IReadOnlyDictionary<string, long> counted)
    {
        using var connection = open(building);

        var leftover = new List<string>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "select name from sqlite_master where instr(lower(name), $earlier) > 0 or instr(lower(sql), $earlier) > 0";
            command.Parameters.AddWithValue("$earlier", EarlierPrefix);
            using var reader = command.ExecuteReader();
            while (reader.Read()) leftover.Add(reader.GetString(0));
        }

        if (leftover.Count > 0) throw new InvalidOperationException($"still under the earlier names: {string.Join(", ", leftover)}");

        foreach (var (table, rows) in counted)
        {
            var copied = scalar(connection, $"select count(*) from {quote(RenameObject(table))}");
            if (copied != rows) throw new InvalidOperationException($"{table} held {rows} rows and {copied} were copied");
        }

        var assembly = typeof(EarlierStoreMigration).Assembly;
        var simpleNames = assembly.GetTypes().Select(x => x.Name).ToHashSet();
        var removed = new SortedSet<string>();

        foreach (var table in tablesIn(connection))
        {
            if (!columnsOf(connection, table).Contains("dotnet_type")) continue;

            foreach (var name in distinct(connection, table, "dotnet_type"))
            {
                var ours = RenamedTypesIn(name).ToList();
                if (ours.Count == 0) continue;

                var resolves = name.Contains(", ") ? Type.GetType(name) is not null : assembly.GetType(name) is not null;
                if (resolves) continue;

                var missing = ours.Where(x => assembly.GetType(x) is null).ToList();
                if (missing.Any(x => simpleNames.Contains(x[(x.LastIndexOfAny(['.', '+']) + 1)..])))
                {
                    throw new InvalidOperationException($"{name} in {table} names a type critterstack has under another name");
                }

                removed.Add(name);
            }
        }

        return removed.Count == 0
            ? ""
            : $" Rows naming types critterstack no longer has stay as they were, unread as before: {string.Join("; ", removed)}.";
    }

    /// <summary>The full names of critterstack's own types a stored type name mentions, itself and its generic arguments.</summary>
    public static IEnumerable<string> RenamedTypesIn(string name)
        => Regex.Matches(name, $@"(?<=^|\[)({CurrentCodeName}\.[^\[\],]+)").Select(x => x.Groups[1].Value);

    private static bool isVirtual(SchemaObject x) => x.Sql.StartsWith("CREATE VIRTUAL TABLE", StringComparison.OrdinalIgnoreCase);

    private static bool hasTable(string path, string table)
    {
        using var connection = open(path, readOnly: true);
        using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from sqlite_master where type = 'table' and name = $name";
        command.Parameters.AddWithValue("$name", table);
        var found = (long)command.ExecuteScalar()! > 0;
        connection.Close();
        SqliteConnection.ClearPool(connection);
        return found;
    }

    private static List<string> tablesIn(SqliteConnection connection)
    {
        var tables = new List<string>();
        using var command = connection.CreateCommand();
        command.CommandText = "select name from main.sqlite_master where type = 'table' and sql not like 'CREATE VIRTUAL TABLE%' and name not like 'sqlite_%'";
        using var reader = command.ExecuteReader();
        while (reader.Read()) tables.Add(reader.GetString(0));
        return tables;
    }

    private static HashSet<string> columnsOf(SqliteConnection connection, string table)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var command = connection.CreateCommand();
        command.CommandText = $"select name from pragma_table_info({literal(table)}, 'main')";
        using var reader = command.ExecuteReader();
        while (reader.Read()) columns.Add(reader.GetString(0));
        return columns;
    }

    private static List<string> distinct(SqliteConnection connection, string table, string column)
    {
        var values = new List<string>();
        using var command = connection.CreateCommand();
        command.CommandText = $"select distinct {column} from {quote(table)} where {column} is not null";
        using var reader = command.ExecuteReader();
        while (reader.Read()) values.Add(reader.GetString(0));
        return values;
    }

    private static SqliteConnection open(string path, bool readOnly = false)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate
        }.ToString());
        connection.Open();
        return connection;
    }

    private static void execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 0;
        command.ExecuteNonQuery();
    }

    private static long scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    private static string quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    private static string literal(string value) => "'" + value.Replace("'", "''") + "'";

    private static void deleteDatabase(string path)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            if (File.Exists(path + suffix)) File.Delete(path + suffix);
        }
    }
}
