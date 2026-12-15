namespace Bili.Core;

public enum CacheStatus { All, Ready, Active, Paused, Attention }
public enum CacheOrder { Newest, Largest, Title }
public sealed record ImportFile(string Path, long Bytes, DateTime Modified);
public sealed record ImportPlan(List<ImportFile> Files, List<string> Skipped, long Bytes, string Error)
{
    public bool CanImport => Files.Count > 0 && Error == "";
}

public static class CacheLibrary
{
    public static bool Fits(long quota, long used, long requested, long free) =>
        requested > 0 && used >= 0 && requested <= quota - used && requested <= free - 64L * 1024 * 1024;

    public static List<DownloadJob> Select(IEnumerable<DownloadJob> jobs, CacheStatus status, string query, CacheOrder order)
    {
        var term = RuleSet.Normalize(query);
        var matches = jobs.Where(j => status == CacheStatus.All || status == Group(j))
            .Where(j => term.Length == 0 || RuleSet.Normalize($"{j.Media.Title} {j.Media.Author} {j.Media.Id} P{j.Media.Page}").Contains(term));
        return (order switch
        {
            CacheOrder.Title => matches.OrderBy(j => j.Media.Title, StringComparer.CurrentCultureIgnoreCase),
            CacheOrder.Largest => matches.OrderByDescending(j => Math.Max(j.Received, j.Total)),
            _ => matches.OrderByDescending(j => j.Created)
        }).ToList();
    }
    static CacheStatus Group(DownloadJob j) => j.Expired ? CacheStatus.Attention : j.State switch
    {
        JobState.Completed => CacheStatus.Ready,
        JobState.Queued or JobState.Downloading or JobState.Verifying => CacheStatus.Active,
        JobState.Paused => CacheStatus.Paused,
        _ => CacheStatus.Attention
    };
}

public sealed partial class CacheQueue
{
    public ImportPlan PreviewImport(IEnumerable<string> paths)
    {
        var snapshot = Snapshot;
        var known = snapshot.Select(j => j.InputPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<ImportFile> files = [];
        List<string> skipped = [];
        long bytes = 0;
        foreach (var input in paths)
        {
            if (!Path.IsPathFullyQualified(input) || input.StartsWith(@"\\") || input.StartsWith("//") ||
                !Path.GetExtension(input).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            {
                skipped.Add("仅支持本机 MP4 文件");
                continue;
            }
            try
            {
                var file = new FileInfo(input);
                if (!file.Exists)
                    skipped.Add(file.Name + " · 无法访问");
                else if (file.FullName.StartsWith(store.VideoRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    !known.Add(file.FullName))
                    skipped.Add(file.Name + " · 已添加");
                else if (!HasMp4Video(file.FullName))
                    skipped.Add(file.Name + " · 无有效 MP4 视频轨");
                else
                {
                    bytes = checked(bytes + file.Length);
                    files.Add(new(file.FullName, file.Length, file.LastWriteTimeUtc));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                skipped.Add(Path.GetFileName(input) + " · 读取失败");
            }
        }
        long used = snapshot.Sum(j => j.State is JobState.Downloading or JobState.Queued ? Math.Max(j.Total, j.Received) : j.Received);
        long free = new DriveInfo(Path.GetPathRoot(store.VideoRoot)!).AvailableFreeSpace;
        return new(files, skipped, bytes, files.Count == 0 ? "没有可导入的文件" :
            CacheLibrary.Fits(preferences().Quota, used, bytes, free) ? "" : "缓存配额或磁盘空间不足，请清理空间或减少文件数量");
    }

    public int Import(ImportPlan plan, bool authorized)
    {
        if (!authorized) throw new InvalidOperationException("请确认拥有离线使用许可。");
        if (!plan.CanImport) return 0;
        var currentPlan = PreviewImport(plan.Files.Select(f => f.Path));
        if (!currentPlan.CanImport || !plan.Files.SequenceEqual(currentPlan.Files)) return 0;
        int count = 0;
        foreach (var file in plan.Files)
        {
            var item = Item.Local(file.Path);
            lock (sync)
            {
                if (shutdown.IsCancellationRequested) break;
                if (jobs.ContainsKey(Identity(item, "原文件"))) continue;
                Add(item, file.Path, true);
                count++;
            }
        }
        return count;
    }

    public async Task PauseManyAsync(IEnumerable<string> ids)
    {
        var selected = ids.ToHashSet();
        List<DownloadJob> changed = [];
        Task? finish = null;
        lock (sync)
        {
            if (shutdown.IsCancellationRequested) return;
            foreach (var id in selected)
                if (id != active && jobs.TryGetValue(id, out var job) && job.State == JobState.Queued)
                {
                    var paused = job with { State = JobState.Paused };
                    SaveLocked(paused);
                    changed.Add(paused);
                }
            if (active != null && selected.Contains(active) && jobs[active].State is JobState.Downloading or JobState.Queued)
            {
                current?.Cancel();
                finish = stopped?.Task;
            }
        }
        foreach (var job in changed) Signal(job);
        if (finish != null) await finish.ConfigureAwait(false);
    }

    public int ResumeMany(IEnumerable<string> ids)
    {
        int count = 0;
        foreach (var id in ids.Distinct())
        {
            DownloadJob? j;
            lock (sync) jobs.TryGetValue(id, out j);
            if (j is not { State: JobState.Paused, Expired: false } || NeedsSource(j) ||
                j.InputPath != null && !File.Exists(j.InputPath)) continue;
            lock (sync)
            {
                if (shutdown.IsCancellationRequested) break;
                if (active == id || jobs.GetValueOrDefault(id) != j) continue;
                Resume(id);
                count++;
            }
        }
        return count;
    }
}
