using System.Globalization;
using Microsoft.Data.Sqlite;

namespace DriveChat.Core;

/// <summary>This PC's cache and read marks, outside OneDrive. Several processes may use it at once.</summary>
public sealed class LocalState : IDisposable
{
    private readonly SqliteConnection db;

    public LocalState(string path, DateTimeOffset now)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 30, Pooling = false }.ToString());
        db.Open();
        Execute("PRAGMA journal_mode = WAL");
        Execute("""
            CREATE TABLE IF NOT EXISTS events(id TEXT PRIMARY KEY, channel TEXT NOT NULL, json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS read_marks(reader TEXT NOT NULL, id TEXT NOT NULL, PRIMARY KEY(reader, id));
            CREATE TABLE IF NOT EXISTS joined(only INTEGER PRIMARY KEY CHECK(only = 1), at TEXT NOT NULL);
            """);
        Execute("INSERT OR IGNORE INTO joined VALUES(1, $at)", ("$at", now.ToString("O")));
        JoinedAt = Query("SELECT at FROM joined", r => DateTimeOffset.Parse(r.GetString(0), CultureInfo.InvariantCulture)).Single();
    }

    /// <summary>Older messages are history: they never count as new.</summary>
    public DateTimeOffset JoinedAt { get; }

    public IReadOnlyList<StoredEvent> Events() =>
        Query("SELECT id, channel, json FROM events", r =>
            new StoredEvent(r.GetString(1), ChatEvent.Parse(r.GetString(2), Guid.Parse(r.GetString(0)))
                ?? throw new InvalidDataException($"Local cache entry {r.GetString(0)} is damaged.")));

    public void Add(IEnumerable<StoredEvent> events)
    {
        using var transaction = db.BeginTransaction();
        foreach (var (channel, e) in events)
            Execute("INSERT OR IGNORE INTO events VALUES($id, $channel, $json)",
                ("$id", e.Id.ToString()), ("$channel", channel), ("$json", e.ToJson()));
        transaction.Commit();
    }

    public IReadOnlySet<Guid> ReadBy(Via reader) =>
        Query("SELECT id FROM read_marks WHERE reader = $r", r => Guid.Parse(r.GetString(0)), ("$r", reader.ToString())).ToHashSet();

    /// <summary>Returns only the ids this call marked, so of two sessions exactly one gets each id.</summary>
    public IReadOnlyList<Guid> MarkRead(Via reader, IEnumerable<Guid> ids)
    {
        using var transaction = db.BeginTransaction();
        var marked = ids.Where(id => Execute("INSERT OR IGNORE INTO read_marks VALUES($r, $id)",
            ("$r", reader.ToString()), ("$id", id.ToString())) == 1).ToList();
        transaction.Commit();
        return marked;
    }

    private int Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        return command.ExecuteNonQuery();
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(map(reader));
        return rows;
    }

    private SqliteCommand Command(string sql, (string Name, object Value)[] parameters)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return command;
    }

    public void Dispose() => db.Dispose();
}
