using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Bili.Core;

public sealed record DownloadJob
{
    public required string Id
    {
        get; init;
    }
    public required Item Media
    {
        get; init;
    }
    public string Quality { get; init; } = "原文件";
    public string? InputPath
    {
        get; init;
    }
    public string? Validator
    {
        get; init;
    }
    public string? ExpectedDigest
    {
        get; init;
    }
    public string? Digest
    {
        get; init;
    }
    public long Created { get; init; } = DateTimeOffset.Now.ToUnixTimeMilliseconds();
    public long Expires
    {
        get; init;
    }
    public long Total
    {
        get; init;
    }
    public long Received
    {
        get; init;
    }
    public JobState State
    {
        get; init;
    }
    public string Note { get; init; } = "";
    public bool Expired => Expires > 0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= Expires;
    public bool Complete => State == JobState.Completed && !Expired;
    public double Percent => Total <= 0 ? 0 : Math.Clamp(Received * 100d / Total, 0, 100);
    public string Status => Expired ? "已到期" : State switch
    {
        JobState.Queued => "等待中",
        JobState.Downloading => "正在缓存",
        JobState.Paused => "已暂停",
        JobState.Verifying => "正在校验",
        JobState.Completed => "可离线播放",
        JobState.Missing => "文件缺失",
        JobState.Expired => "已到期",
        _ => "缓存失败"
    };
}

public sealed record ResumeEntry(Item Media, int Seconds);

public sealed class LocalStore : IDisposable
{
    static readonly JsonSerializerOptions Json = new() { IgnoreReadOnlyProperties = true, MaxDepth = 32 };
    readonly SqliteConnection db;
    readonly Lock sync = new();
    public string Root
    {
        get;
    }
    public string VideoRoot => Path.Combine(Root, "Media");
    public string ImageRoot => Path.Combine(Root, "Thumbnails");
    public LocalStore(string root)
    {
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(VideoRoot);
        Directory.CreateDirectory(ImageRoot);
        SQLitePCL.Batteries_V2.Init();
        db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(Root, "bili.db"),
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        db.Open();
        try
        {
            Execute("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;");
            var version = Scalar<long>("PRAGMA user_version;");
            if (version > 1)
                throw new InvalidOperationException("本机数据库由较新的 bili 版本创建，请使用更新的版本。");
            if (version == 0)
                Execute("""
                BEGIN IMMEDIATE;
                CREATE TABLE IF NOT EXISTS preference(id INTEGER PRIMARY KEY CHECK(id=1), body TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS library(kind TEXT NOT NULL,id TEXT NOT NULL,stamp INTEGER NOT NULL,body TEXT NOT NULL,PRIMARY KEY(kind,id));
                CREATE INDEX IF NOT EXISTS library_time ON library(kind,stamp DESC);
                CREATE TABLE IF NOT EXISTS cachejob(id TEXT PRIMARY KEY, stamp INTEGER NOT NULL, body TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS snapshot(id TEXT PRIMARY KEY, stamp INTEGER NOT NULL, body TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS position(id TEXT PRIMARY KEY, seconds INTEGER NOT NULL);
                PRAGMA user_version=1;
                COMMIT;
                """);
            Execute("CREATE TABLE IF NOT EXISTS playback_queue(id INTEGER PRIMARY KEY CHECK(id=1), body TEXT NOT NULL)");
        Execute("CREATE TABLE IF NOT EXISTS recovery(id INTEGER PRIMARY KEY CHECK(id=1), part TEXT NOT NULL)");
        }
        catch { db.Dispose(); throw; }
    }
    static string Pack<T>(T value) => JsonSerializer.Serialize(value, Json);
    static T? Unpack<T>(string? body)
    {
        if (string.IsNullOrEmpty(body))
            return default;
        try
        {
            return JsonSerializer.Deserialize<T>(body, Json);
        }
        catch (JsonException) { return default; }
    }
    SqliteCommand Query(string sql, params object[] values)
    {
        var q = db.CreateCommand();
        q.CommandText = sql;
        for (var i = 0; i < values.Length; i++)
            q.Parameters.AddWithValue("@v" + i, values[i]);
        return q;
    }
    void Execute(string sql, params object[] values)
    {
        lock (sync)
        {
            using var q = Query(sql, values);
            q.ExecuteNonQuery();
        }
    }
    T? Scalar<T>(string sql, params object[] values)
    {
        lock (sync)
        {
            using var q = Query(sql, values);
            var item = q.ExecuteScalar();
            return item is T v ? v : default;
        }
    }
    List<T> Read<T>(string sql, params object[] values) where T : class
    {
        lock (sync)
        {
            using var q = Query(sql, values);
            using var reader = q.ExecuteReader();
            List<T> result = [];
            while (reader.Read())
                if (Unpack<T>(reader.GetString(0)) is { } item)
                    result.Add(item);
            return result;
        }
    }
    public Preferences LoadPreferences()
    {
        var p = Unpack<Preferences>(Scalar<string>("SELECT body FROM preference WHERE id=1")) ?? new();
        return p with
        {
            Performance = Enum.IsDefined(p.Performance) ? p.Performance : PerformanceMode.Balanced,
            Volume = p.Volume is >= 1 and <= 100 ? p.Volume : -1,
            ShortcutKeys = PlaybackKeys.Valid(p.ShortcutKeys) ? p.ShortcutKeys : PlaybackKeys.Defaults,
            SeekSeconds = PlaybackKeys.Steps.Contains(p.SeekSeconds) ? p.SeekSeconds : 5,
            HoldRate = p.HoldRate is 1.5 or 2 or 2.5 or 3 ? p.HoldRate : 2,
            Speed = PlaybackPolicy.ValidSpeed(p.Speed) ? p.Speed : 1,
            PreferredQuality = p.PreferredQuality is >= -1 and <= 999 ? p.PreferredQuality : 0,
            Filtering = Enum.IsDefined(p.Filtering) ? p.Filtering : FilterLevel.Standard,
            Words = p.Words ?? [],
            DescriptionWords = p.DescriptionWords ?? [],
            TrustedAuthors = p.TrustedAuthors ?? [],
            HiddenVideos = p.HiddenVideos ?? [],
            Exceptions = p.Exceptions ?? [],
            BlockedAuthors = p.BlockedAuthors ?? [],
            QuotaGiB = Math.Clamp(p.QuotaGiB, 1, 500),
            MiniWidth = Math.Clamp(p.MiniWidth, 224, 16384),
            MiniHeight = p.MiniHeight <= 0 ? 0 : Math.Clamp(p.MiniHeight, 126, 16384)
        };
    }
    public void Save(Preferences prefs) => Execute("INSERT OR REPLACE INTO preference VALUES(1,@v0)", Pack(prefs));
    public void Save(DownloadJob job) => Execute("INSERT OR REPLACE INTO cachejob VALUES(@v0,@v1,@v2)", job.Id, job.Created, Pack(job));
    public List<DownloadJob> Jobs() => Read<DownloadJob>("SELECT body FROM cachejob ORDER BY stamp DESC");
    public void DeleteJob(string id) => Execute("DELETE FROM cachejob WHERE id=@v0", id);
    public List<Item> Library(PageId kind) => Read<Item>("SELECT body FROM library WHERE kind=@v0 ORDER BY stamp DESC,rowid DESC", kind.ToString());
    public bool Contains(PageId kind, Item item) => Scalar<long>("SELECT COUNT(*) FROM library WHERE kind=@v0 AND id=@v1", kind.ToString(), item.Key) > 0;
    public void Add(PageId kind, Item item)
    {
        Execute("INSERT OR REPLACE INTO library VALUES(@v0,@v1,@v2,@v3)", kind.ToString(), item.Key, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Pack(item));
        if (kind == PageId.History)
            Execute("DELETE FROM library WHERE kind='History' AND rowid IN (SELECT rowid FROM library WHERE kind='History' ORDER BY stamp DESC,rowid DESC LIMIT -1 OFFSET 1000)");
    }
    public void Remove(PageId kind, Item item)
    {
        Execute("DELETE FROM library WHERE kind=@v0 AND id=@v1", kind.ToString(), item.Key);
        if (kind == PageId.History)
            Execute("DELETE FROM position WHERE id LIKE @v0", item.Key + ":%");
    }
    public void Clear(PageId kind)
    {
        Execute("DELETE FROM library WHERE kind=@v0", kind.ToString());
        if (kind == PageId.History)
        {
            Execute("DELETE FROM position");
            SetRecovery(null);
        }
    }
    public void SetRecovery(Item? item)
    {
        if (item == null || item.IsLive) Execute("DELETE FROM recovery");
        else Execute("INSERT OR REPLACE INTO recovery VALUES(1,@v0)", item.PartKey);
    }

    public ResumeEntry? TakeRecovery()
    {
        var key = Scalar<string>("SELECT part FROM recovery WHERE id=1");
        if (key == null) return null;
        SetRecovery(null);
        return ResumeItems().FirstOrDefault(e => e.Media.PartKey == key);
    }
    public void SavePosition(Item item, int seconds) => Execute("INSERT OR REPLACE INTO position VALUES(@v0,@v1)", item.PartKey, Math.Max(0, seconds));
    // A negative marker in the existing column means watched to the end.
    // Older clients already skip negative positions when resuming.
    public void Finish(Item item) => Execute("INSERT OR REPLACE INTO position VALUES(@v0,-1)", item.PartKey);
    int Stored(Item item) => (int)Scalar<long>("SELECT seconds FROM position WHERE id=@v0", item.PartKey);
    public int Position(Item item) => Math.Max(0, Stored(item));
    public int Watched(Item item) => Stored(item) is int s && s >= 0 ? s : Math.Max(0, item.Duration);
    static bool Playable(Item? item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.Title) || string.IsNullOrEmpty(item.Id) ||
            item.Page is < 1 or > 9999 || item.Parts == null) return false;
        if (item.Kind == MediaKind.Video) return Address.Bv(item.Id) || Address.Av(item.Id);
        if (item.Kind != MediaKind.File || item.SourceFile is not { } path || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\") || path.StartsWith("//") || !File.Exists(path)) return false;
        return item.Page == 1 && Address.VideoFile(path) && Item.Local(path).Id == item.Id;
    }

    // Join the latest history row for each BV to that specific part. Never
    // resume an older part just because it still has a saved position.
    public List<ResumeEntry> ResumeItems()
    {
        List<ResumeEntry> result = [];
        lock (sync)
        {
            using var q = Query("""
                SELECT h.body, p.seconds FROM library h
                JOIN position p ON p.id = h.id || ':' || CASE WHEN json_valid(h.body)
                    THEN coalesce(json_extract(h.body,'$.Page'), 1) END
                WHERE h.kind='History' AND p.seconds > 1
                ORDER BY h.stamp DESC,h.rowid DESC
                """);
            using var reader = q.ExecuteReader();
            while (result.Count < 12 && reader.Read())
            {
                var item = Unpack<Item>(reader.GetString(0));
                if (item == null || !Playable(item)) continue;
                int seconds = PlaybackPolicy.Resume(null, reader.GetInt32(1), item.Duration);
                if (seconds > 0) result.Add(new(item, seconds));
            }
        }
        return result;
    }

    // Persist only a playback reference and the text needed for the queue.
    sealed record QueueEntry(MediaKind Kind, string Id, string Title, int Page, string Author, string? File);
    public void SaveQueue(IReadOnlyList<Item> items)
    {
        if (items.Count == 0)
        {
            Execute("DELETE FROM playback_queue");
            return;
        }
        var entries = items.Take(300).Select(i => new QueueEntry(i.Kind, i.Id, i.Title, i.Page,
            i.Author, i.Kind == MediaKind.File ? i.SourceFile : null)).ToArray();
        Execute("INSERT OR REPLACE INTO playback_queue VALUES(1,@v0)", Pack(entries));
    }
    public List<Item> LoadQueue()
    {
        var rows = Unpack<QueueEntry?[]>(Scalar<string>("SELECT body FROM playback_queue WHERE id=1")) ?? [];
        List<Item> items = [];
        HashSet<string> seen = [];
        foreach (var row in rows.Take(300))
        {
            if (row == null) continue;
            var item = new Item { Kind = row.Kind, Id = row.Id, Title = row.Title, Page = row.Page,
                Author = row.Author ?? "", SourceFile = row.Kind == MediaKind.File ? row.File : null };
            if (Playable(item) && seen.Add(item.PartKey)) items.Add(item);
        }
        return items;
    }

    public void SaveBrowse(string key, IReadOnlyList<Item> items)
    {
        if (items.Count == 0)
            return;
        Execute("INSERT OR REPLACE INTO snapshot VALUES(@v0,@v1,@v2)", key, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Pack(items.Take(100).ToArray()));
        Execute("DELETE FROM snapshot WHERE rowid IN (SELECT rowid FROM snapshot ORDER BY stamp DESC LIMIT -1 OFFSET 16)");
    }
    public long BrowseStamp(string key) => Scalar<long>("SELECT stamp FROM snapshot WHERE id=@v0", key);
    public List<Item> ReadBrowse(string key) => Unpack<List<Item>>(Scalar<string>("SELECT body FROM snapshot WHERE id=@v0", key)) ?? [];
    public List<Item> SearchKnown(MediaKind kind, string query)
    {
        var prior = Read<List<Item>>("SELECT body FROM snapshot WHERE id LIKE @v0 ORDER BY stamp DESC", kind == MediaKind.Live ? "live%" : "home%");
        IEnumerable<Item> personal = kind == MediaKind.Live ? Library(PageId.Live) : Library(PageId.Later);
        return Match(personal.Concat(Library(PageId.History)).Concat(prior.SelectMany(x => x))
            .Where(x => x.Kind == kind), query).Take(1000).ToList();
    }
    public static IEnumerable<Item> Match(IEnumerable<Item> items, string query)
    {
        var key = RuleSet.Normalize(query);
        if (key.Length == 0)
            return [];
        return items.Where(v => RuleSet.Normalize(v.Title + " " + v.Author + " " + v.Section + " " + v.Id)
            .Contains(key, StringComparison.Ordinal)).DistinctBy(v => v.Key);
    }
    public void ClearBrowse() => Execute("DELETE FROM snapshot");
    public void Dispose()
    {
        lock (sync)
            db.Dispose();
    }
}
