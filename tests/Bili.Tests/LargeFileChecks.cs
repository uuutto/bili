using System.Diagnostics;
using System.Security.Cryptography;
using Bili.Core;

internal static partial class Test
{
    // Run explicitly with --offline-bench. Only the disposable test library
    // is used. Expand the bundled clip with a valid MP4 free-space box.
    static async Task LargeFileChecks(string sample)
    {
        var root = Path.Combine(folder, "large-file");
        using var store = new LocalStore(root);
        using var client = Catalog.CreateHttp();
        var item = Item.Local(sample);
        string id = CacheQueue.Identity(item, "原文件");
        var path = Path.Combine(store.VideoRoot, id + ".mp4");
        File.Copy(sample, path);
        const int bytes = 128 * 1024 * 1024;
        await using (var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None))
        {
            byte[] atom = new byte[8];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(atom, bytes - (int)file.Length);
            "free"u8.CopyTo(atom.AsSpan(4));
            await file.WriteAsync(atom);
            file.SetLength(bytes);
        }
        if (!CacheQueue.HasMp4Video(path)) throw new InvalidOperationException("Invalid MP4");
        string digest;
        using (var read = File.OpenRead(path)) digest = Convert.ToHexStringLower(SHA256.HashData(read));
        store.Save(new DownloadJob { Id=id, Media=item, Total=bytes, Digest=digest, State=JobState.Completed });
        var options = new Preferences();
        var q = new CacheQueue(store, client, () => options);
        var job = q.Snapshot.Single();
        int loops = 5;
        var before=new List<double>();
        var after=new List<double>();
        for (int i=0;i<loops;i++)
        {
            var watch=Stopwatch.StartNew();
            await using (var stream=new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.Asynchronous|FileOptions.SequentialScan))
                if (digest != Convert.ToHexStringLower(await SHA256.HashDataAsync(stream))) throw new Exception("SHA256 failed");
            before.Add(watch.Elapsed.TotalMilliseconds);
            watch.Restart();
            await q.OpenAsync(job,default);
            after.Add(watch.Elapsed.TotalMilliseconds);
        }
        Console.WriteLine("128 MiB warm read SHA256 ms baseline="+string.Join(',',before.Select(v=>v.ToString("F1"))));
        Console.WriteLine("128 MiB warm read SHA256 ms candidate="+string.Join(',',after.Select(v=>v.ToString("F1"))));
        int passes=q.VerificationPasses;
        q.SetLocalPlayback(true);
        q.Prepare(job);
        Check(q.TransferLimitMiBs == 8,"preparation throttles concurrent download activity");
        using (var cancellation = new CancellationTokenSource())
        {
            var first = q.OpenAsync(job,cancellation.Token);
            var others = Enumerable.Range(0,8).Select(_=>q.OpenVerifiedAsync(job,default)).ToArray();
            cancellation.Cancel();
            try { await first; throw new InvalidOperationException("Expected canceled claim"); }
            catch (OperationCanceledException){}
            var leases=await Task.WhenAll(others);
            Check(q.VerificationPasses == passes+1 && leases.All(l=>l.Path==path),"one canceled and eight simultaneous verified readers share a single SHA256");
            Check(q.TransferLimitMiBs == 24,"post-verification download activity still yields to local playback");
            Parallel.ForEach(leases,lease=>{lease.Dispose();lease.Dispose();});
        }
        q.SetLocalPlayback(false);
        Check(q.TransferLimitMiBs == 0,"no throttle after playback");
        for(int i=0;i<50;i++) {q.Prepare(job);q.ForgetPrepared();}
        q.Prepare(job);
        var outstanding=q.OpenAsync(job,default);
        await q.DisposeAsync();
        try {await outstanding;}catch(Exception e) when(e is IOException or ObjectDisposedException or OperationCanceledException){}
        using(File.Open(path,FileMode.Open,FileAccess.Write,FileShare.None)){}
        Check(true,"50 cancel/reprepare cycles then shutdown leave file writable");
        File.Delete(path);
    }
}
