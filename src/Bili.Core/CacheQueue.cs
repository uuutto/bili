using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Threading.Channels;

namespace Bili.Core;

/// <summary>One bounded transfer at a time. Only an explicitly supplied local file or authorized HTTPS file can enter the queue.</summary>
public sealed partial class CacheQueue : IAsyncDisposable
{
    readonly LocalStore store;
    readonly HttpClient client;
    readonly Func<Preferences> preferences;
    readonly Lock sync = new();
    readonly Dictionary<string, DownloadJob> jobs = [];
    readonly Dictionary<string, Uri> tempUrls = [];
    readonly Channel<string> pending = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    readonly CancellationTokenSource shutdown = new();
    readonly Task worker;
    CancellationTokenSource? current;
    string? active;
    TaskCompletionSource? stopped;
    public event Action<DownloadJob>? Changed;
    public IReadOnlyList<DownloadJob> Snapshot
    {
        get
        {
            lock (sync)
                return jobs.Values.OrderByDescending(j => j.Created).ToList();
        }
    }
    public static string Identity(Item item, string quality) => Address.Hash($"{item.PartKey}|{quality}");
    public static bool ValidId(string id) => id.Length == 64 && id.All(char.IsAsciiHexDigit);
    string FileOf(string id, string suffix)
    {
        if (!ValidId(id))
            throw new ArgumentException("未知的缓存文件。");
        return Path.Combine(store.VideoRoot, id + suffix);
    }
    public string PathOf(DownloadJob job) => FileOf(job.Id, ".mp4");
    public DownloadJob? Find(Item item)
    {
        lock (sync)
            return jobs.Values.FirstOrDefault(j => j.Media.PartKey == item.PartKey && j.Complete && File.Exists(PathOf(j)));
    }
    public bool NeedsSource(DownloadJob job)
    {
        lock (sync)
            return string.IsNullOrEmpty(job.InputPath) && !tempUrls.ContainsKey(job.Id);
    }
    public CacheQueue(LocalStore store, HttpClient client, Func<Preferences> preferences)
    {
        this.store = store;
        this.client = client;
        this.preferences = preferences;
        foreach (var saved in store.Jobs())
        {
            if (!ValidId(saved.Id) || saved.Media == null)
                continue;
            var j = saved;
            var file = new FileInfo(PathOf(j));
            var temp = new FileInfo(FileOf(j.Id, ".part"));
            if (j.Expired)
                j = j with
                {
                    State = JobState.Expired,
                    Note = "离线许可已过期。"
                };
            else if (j.State == JobState.Completed && (!file.Exists || file.Length != j.Total))
                j = j with
                {
                    State = JobState.Missing,
                    Note = "缓存文件缺失或大小已变化，请重新缓存。"
                };
            else if (j.State is JobState.Queued or JobState.Downloading or JobState.Verifying)
            {
                if (file.Exists && file.Length == j.Total && j.Digest != null && j.State == JobState.Verifying)
                    j = j with
                    {
                        State = JobState.Completed,
                        Received = j.Total,
                        Note = ""
                    };
                else
                    j = j with
                    {
                        State = JobState.Paused,
                        Received = temp.Exists ? temp.Length : 0,
                        Note = string.IsNullOrEmpty(j.InputPath) ? "请重新提供授权文件地址。" : "已保留上次的缓存进度。"
                    };
            }
            jobs[j.Id] = j;
            if (j != saved)
                store.Save(j);
        }
        worker = Task.Run(RunAsync);
    }
    public static Uri VerifiedUrl(string input)
    {
        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            !url.IsDefaultPort || url.IsLoopback || !string.IsNullOrEmpty(url.UserInfo) || url.IdnHost.Length < 4 ||
            url.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || !url.IdnHost.Contains('.') ||
            url.HostNameType != UriHostNameType.Dns || Address.IsBili(url))
            throw new InvalidDataException("请输入获准下载的 HTTPS 文件地址，视频网页不能作为缓存源。");
        return url;
    }
    public DownloadJob Add(Item item, string input, bool authorized, string quality = "原文件", string? digest = null, long expires = 0)
    {
        if (!authorized || item.IsLive)
            throw new InvalidOperationException("请确认拥有此文件的离线使用许可。直播不可缓存。");
        if (expires > 0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= expires)
            throw new InvalidOperationException("该文件的离线授权已失效。");
        if (!string.IsNullOrEmpty(digest) && !ValidId(digest))
            throw new InvalidDataException("SHA-256 校验值应为 64 位十六进制。");
        string? path = null;
        Uri? url = null;
        if (Path.IsPathFullyQualified(input) && !input.StartsWith(@"\\") && !input.StartsWith("//"))
        {
            path = Path.GetFullPath(input);
            if (!File.Exists(path) || !Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException("请提供可访问的本机 MP4 文件。");
            if (path.StartsWith(store.VideoRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("该文件已经在缓存库中。");
            if (new FileInfo(path).Length > preferences().Quota)
                throw new IOException("文件超过缓存配额，请先调整容量。");
        }
        else
            url = VerifiedUrl(input);
        var id = Identity(item, quality);
        DownloadJob next;
        lock (sync)
        {
            if (jobs.TryGetValue(id, out var known) && known.State is JobState.Completed or JobState.Verifying or JobState.Downloading or JobState.Queued && !known.Expired)
                return known;
            if (active == id)
                throw new InvalidOperationException("任务正在暂停，请稍候再试。");
            if (url != null)
                tempUrls[id] = url;
            else
                tempUrls.Remove(id);
            bool keep = known != null && path == known.InputPath && (path != null || known.ExpectedDigest != null && known.ExpectedDigest == digest);
            next = new DownloadJob
            {
                Id = id,
                Media = item,
                InputPath = path,
                Quality = quality,
                ExpectedDigest = digest,
                Expires = expires,
                State = JobState.Queued,
                Validator = keep ? known?.Validator : null,
                Received = keep ? known!.Received : 0,
                Total = keep ? known!.Total : 0
            };
            SaveLocked(next);
        }
        pending.Writer.TryWrite(id);
        Signal(next);
        return next;
    }
    void SaveLocked(DownloadJob job)
    {
        store.Save(job);
        jobs[job.Id] = job;
    }
    void Signal(DownloadJob j) => Changed?.Invoke(j);
    void Update(DownloadJob j, bool persist = true)
    {
        lock (sync)
        {
            if (!jobs.ContainsKey(j.Id))
                return;
            if (persist)
                SaveLocked(j);
            else
                jobs[j.Id] = j;
        }
        Signal(j);
    }
    public async Task PauseAsync(string id)
    {
        Task? finish = null;
        DownloadJob? queued = null;
        lock (sync)
        {
            if (!jobs.TryGetValue(id, out var job))
                return;
            if (id == active)
            {
                current?.Cancel();
                finish = stopped?.Task;
            }
            else if (job.State == JobState.Queued)
            {
                queued = job with
                {
                    State = JobState.Paused
                };
                SaveLocked(queued);
            }
        }
        if (queued != null)
            Signal(queued);
        if (finish != null)
            await finish.ConfigureAwait(false);
    }
    public void Resume(string id, string? url = null)
    {
        DownloadJob next;
        lock (sync)
        {
            if (!jobs.TryGetValue(id, out var j) || active == id || j.State is JobState.Queued or JobState.Completed)
                return;
            if (j.Expired)
                throw new InvalidOperationException("该授权已过期，请重新添加。");
            if (j.InputPath == null)
            {
                if (url != null)
                {
                    var address = VerifiedUrl(url);
                    if (!tempUrls.TryGetValue(id, out var old) || old.GetLeftPart(UriPartial.Path) != address.GetLeftPart(UriPartial.Path))
                    {
                        string key = Address.Hash(address.GetLeftPart(UriPartial.Path));
                        if (j.Validator?.StartsWith(key + "|", StringComparison.Ordinal) != true)
                            j = j with
                            {
                                Validator = null,
                                Received = 0,
                                Total = 0
                            };
                    }
                    tempUrls[id] = address;
                }
                if (!tempUrls.ContainsKey(id))
                    throw new InvalidOperationException("请重新提供授权文件地址。");
            }
            next = j with
            {
                State = JobState.Queued,
                Note = ""
            };
            SaveLocked(next);
        }
        pending.Writer.TryWrite(id);
        Signal(next);
    }
    public async Task DeleteAsync(string id)
    {
        await PauseAsync(id).ConfigureAwait(false);
        lock (sync)
        {
            if (!jobs.ContainsKey(id))
                return;
            if (active == id)
                throw new IOException("任务仍在结束，请重试。");
            if (prepared?.Job.Id == id) ForgetPrepared();
            if (reads.ContainsKey(id))
                throw new IOException("请先结束本机播放，再移除缓存。");
            File.Delete(FileOf(id, ".part"));
            File.Delete(FileOf(id, ".mp4"));
            store.DeleteJob(id);
            jobs.Remove(id);
            tempUrls.Remove(id);
        }
    }
    async Task RunAsync()
    {
        await foreach (var id in pending.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            DownloadJob job;
            CancellationToken ct;
            lock (sync)
            {
                if (shutdown.IsCancellationRequested)
                    break;
                if (!jobs.TryGetValue(id, out var j) || j.State != JobState.Queued)
                    continue;
                active = id;
                current = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
                ct = current.Token;
                stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
                job = j;
            }
            try
            {
                await TransferAsync(job, ct).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                DownloadJob j;
                lock (sync)
                    j = jobs[id];
                bool paused = ct.IsCancellationRequested;
                string note = paused ? "" : error switch
                {
                    HttpRequestException => "网络传输中断，请稍后重试。",
                    OperationCanceledException => "文件传输超时，请检查网络。",
                    FileNotFoundException => "原始文件已移动，请重新指定文件。",
                    InvalidDataException => error.Message,
                    UnauthorizedAccessException => "缓存目录无写入权限。",
                    _ => "未能写入文件，请检查磁盘空间和源文件。"
                };
                var partial = new FileInfo(FileOf(id, ".part"));
                if (error is InvalidDataException && j.State == JobState.Verifying)
                {
                    // A complete but invalid payload has no resumable prefix.
                    try
                    {
                        partial.Delete();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    j = j with
                    {
                        Validator = null
                    };
                }
                partial.Refresh();
                j = j with
                {
                    Received = partial.Exists ? partial.Length : 0
                };
                Update(j with
                {
                    State = paused ? JobState.Paused : JobState.Failed,
                    Note = note
                });
            }
            finally
            {
                lock (sync)
                {
                    current?.Dispose();
                    current = null;
                    active = null;
                    stopped?.TrySetResult();
                    stopped = null;
                }
            }
        }
    }

    async Task TransferAsync(DownloadJob j, CancellationToken ct)
    {
        var part = FileOf(j.Id, ".part");
        long position = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (position >= j.Total || string.IsNullOrEmpty(j.Validator))
            position = 0;
        long length;
        string? validator;
        Stream input;
        HttpResponseMessage? remote = null;
        try
        {
            if (j.InputPath != null)
            {
                var f = new FileInfo(j.InputPath);
                length = f.Length;
                validator = $"file|{f.LastWriteTimeUtc.Ticks}|{length}";
                if (validator != j.Validator)
                    position = 0;
                input = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
                input.Position = position;
            }
            else
            {
                Uri url;
                lock (sync)
                    url = tempUrls[j.Id];
                string source = Address.Hash(url.GetLeftPart(UriPartial.Path)) + "|";
                string? tag = j.Validator?.StartsWith(source, StringComparison.Ordinal) == true ? j.Validator[source.Length..] : null;
                if (tag == null || !EntityTagHeaderValue.TryParse(tag, out var eTag) || eTag.IsWeak)
                    position = 0;
                async Task<HttpResponseMessage> Send(long begin)
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.UserAgent.ParseAdd(Catalog.ClientAgent);
                    req.Headers.AcceptEncoding.ParseAdd("identity");
                    if (begin > 0)
                    {
                        req.Headers.Range = new RangeHeaderValue(begin, null);
                        req.Headers.IfRange = new RangeConditionHeaderValue(new EntityTagHeaderValue(tag!));
                    }
                    return await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                }
                remote = await Send(position).ConfigureAwait(false);
                var range = remote.Content.Headers.ContentRange;
                if (position > 0 && (remote.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable ||
                   remote.StatusCode == HttpStatusCode.PartialContent &&
                   (remote.Headers.ETag?.ToString() != tag || range?.From != position || range?.Length != j.Total || range?.To != j.Total - 1 || range.Unit != "bytes")))
                {
                    remote.Dispose();
                    position = 0;
                    remote = await Send(0).ConfigureAwait(false);
                }
                if (remote.StatusCode == HttpStatusCode.OK)
                    position = 0;
                else if (position == 0 || remote.StatusCode != HttpStatusCode.PartialContent)
                    throw new InvalidDataException("文件源未提供可直接下载的 MP4，请检查地址与授权。");
                var headers = remote.Content.Headers;
                if (headers.ContentType?.MediaType is "text/html" or "application/json" || headers.ContentLength == null)
                    throw new InvalidDataException("文件源没有提供可核实的 MP4 大小或格式。");
                length = checked(position + headers.ContentLength.Value);
                if (position > 0 && length != j.Total)
                    throw new InvalidDataException("续传长度不一致，请重新缓存。");
                validator = remote.Headers.ETag is { IsWeak: false } et ? source + et.ToString() : null;
                input = await remote.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            }
            await using (input)
            {
                if (length < 32 || length > preferences().Quota)
                    throw new InvalidDataException("文件为空或超过缓存配额。");
                long taken = Snapshot.Where(x => x.Id != j.Id).Sum(x => Math.Max(0, x.Received));
                if (length > preferences().Quota - taken)
                    throw new InvalidDataException("缓存空间不足，请清理缓存或调整配额。");
                if (new DriveInfo(Path.GetPathRoot(part)!).AvailableFreeSpace < length - position + 64L * 1024 * 1024)
                    throw new InvalidDataException("磁盘剩余空间不足。");
                j = j with
                {
                    Received = position,
                    Total = length,
                    State = JobState.Downloading,
                    Validator = validator,
                    Note = ""
                };
                Update(j);
                long mark = Environment.TickCount64, pace = mark, progress = mark, burst = 0;
                int previousLimit = TransferLimitMiBs;
                byte[] buffer = new byte[131072];
                await using (var output = new FileStream(part, position > 0 ? FileMode.Open : FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    output.Position = position;
                    while (position < length)
                    {
                        int n;
                        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            timeout.CancelAfter(TimeSpan.FromSeconds(25));
                            n = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(length - position, buffer.Length)), timeout.Token).ConfigureAwait(false);
                        }
                        if (n == 0)
                            throw new IOException("Transfer interrupted");
                        await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                        position += n;
                        burst += n;
                        int limit = TransferLimitMiBs;
                        if (previousLimit != limit)
                        {
                            previousLimit = limit;
                            burst = n;
                            pace = Environment.TickCount64;
                        }
                        if (limit > 0)
                        {
                            long delay = burst * 1000 / (limit * 1048576L) - (Environment.TickCount64 - pace);
                            if (delay > 0)
                                await Task.Delay((int)Math.Min(1100, delay), ct).ConfigureAwait(false);
                        }
                        long now = Environment.TickCount64;
                        if (now - pace >= 1100)
                        {
                            pace = now;
                            burst = 0;
                        }
                        if (now - progress >= 300 || position == length)
                        {
                            j = j with
                            {
                                Received = position
                            };
                            bool save = now - mark >= 1500 || position == length;
                            if (save)
                                mark = now;
                            Update(j, save);
                            progress = now;
                        }
                    }
                    await output.FlushAsync(ct).ConfigureAwait(false);
                    output.Flush(true);
                }
            }
        }
        finally { remote?.Dispose(); }
        j = j with
        {
            State = JobState.Verifying
        };
        Update(j);
        if (!HasMp4Video(part))
            throw new InvalidDataException("文件不是完整的 MP4 视频。");
        var digest = await HashAsync(part, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(j.ExpectedDigest) && !string.Equals(digest, j.ExpectedDigest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("文件 SHA-256 与提供的校验值不符。");
        if (j.Expired)
            throw new InvalidDataException("离线许可已到期。");
        ct.ThrowIfCancellationRequested();
        j = j with
        {
            Digest = digest
        };
        Update(j);
        File.Move(part, PathOf(j), true);
        lock (sync)
            tempUrls.Remove(j.Id);
        Update(j with
        {
            State = JobState.Completed,
            Note = ""
        });
    }

    public static bool HasMp4Video(string path)
    {
        using var input = File.OpenRead(path);
        bool type = false, video = false, data = false;
        int boxes = 0;
        bool Scan(long end, int depth)
        {
            Span<byte> head = stackalloc byte[16];
            while (input.Position + 8 <= end)
            {
                if (++boxes > 20000)
                    return false;
                long start = input.Position;
                input.ReadExactly(head[..8]);
                long size = BinaryPrimitives.ReadUInt32BigEndian(head);
                long prefix = 8;
                if (size == 0)
                    size = end - start;
                else if (size == 1)
                {
                    if (input.Position + 8 > end)
                        return false;
                    input.ReadExactly(head[8..]);
                    size = BinaryPrimitives.ReadInt64BigEndian(head[8..]);
                    prefix = 16;
                }
                if (size < prefix || size > end - start)
                    return false;
                var name = head[4..8];
                if (depth == 0 && name.SequenceEqual("ftyp"u8))
                    type = true;
                if (depth == 0 && name.SequenceEqual("mdat"u8) && size > prefix)
                    data = true;
                if (depth == 3 && name.SequenceEqual("hdlr"u8) && size >= prefix + 12)
                {
                    input.ReadExactly(head[..12]);
                    if (head[8..12].SequenceEqual("vide"u8))
                        video = true;
                }
                else if (depth == 0 && name.SequenceEqual("moov"u8) || depth == 1 && name.SequenceEqual("trak"u8) || depth == 2 && name.SequenceEqual("mdia"u8))
                {
                    if (!Scan(start + size, depth + 1))
                        return false;
                }
                input.Position = start + size;
            }
            return input.Position == end;
        }
        return Scan(input.Length, 0) && type && video && data;
    }

    public async ValueTask DisposeAsync()
    {
        shutdown.Cancel();
        await FinishReadsAsync().ConfigureAwait(false);
        pending.Writer.TryComplete();
        await worker.ConfigureAwait(false);
        lock (sync)
        {
            foreach (var j in jobs.Values.Where(x => x.State == JobState.Queued).ToList())
                SaveLocked(j with
                {
                    State = JobState.Paused
                });
            tempUrls.Clear();
        }
        shutdown.Dispose();
    }
}
