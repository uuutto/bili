using System.Security.Cryptography;
using Bili.Core;

internal static partial class Test
{
    static async Task CacheVerificationTests(string source)
    {
        string root = Path.Combine(folder, "shared-read");
        using var store = new LocalStore(root);
        using var client = Catalog.CreateHttp();
        var options = new Preferences();
        var item = Item.Local(source);
        var job = new DownloadJob
        {
            Media = item,
            Id = CacheQueue.Identity(item, "原文件"),
            State = JobState.Completed,
            Total = new FileInfo(source).Length,
            Digest = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(source)))
        };
        string path = Path.Combine(store.VideoRoot, job.Id + ".mp4");
        File.Copy(source, path);
        store.Save(job);
        await using var queue = new CacheQueue(store, client, () => options);
        job = queue.Snapshot.Single();
        Check(CacheQueue.VerificationLeadSeconds(job.Total) == 12 &&
            CacheQueue.VerificationLeadSeconds(2L << 30) == 24 &&
            CacheQueue.VerificationLeadSeconds(20L << 30) == 40, "large-file preparation has bounded, size-aware lead");
        Check(!queue.ShouldPrepareEarly(item.PartKey, 28), "short copy does not trigger early preparation");
        queue.SetLocalPlayback(true);
        Check(queue.TransferLimitMiBs == 24, "native playback caps background transfer");
        options = options with { LimitMiBs = 2 };
        Check(queue.TransferLimitMiBs == 2, "playback cannot raise a lower user transfer limit");
        queue.SetLocalPlayback(false);
        options = options with { LimitMiBs = 0 };
        Check(queue.TransferLimitMiBs == 0, "ordinary background rate restored");
        queue.Prepare(job);
        queue.Prepare(job);
        using (var lease = await queue.OpenVerifiedAsync(job, default))
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => queue.OpenAsync(job, default)));
            Check(results.All(p => p == path) && queue.VerificationPasses == 1 && queue.VerificationJoins == 5,
                "prepared and overlapping reads share one SHA-256 pass");
            await Throws<OperationCanceledException>(() => queue.OpenAsync(job, new CancellationToken(true)),
                "a canceled reader does not release another reader's file");
            queue.ForgetPrepared();
            await Throws<IOException>(() => Task.Run(() =>
            {
                using var writer = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            }), "verified playback handle prevents writes after handoff");
            await Throws<InvalidOperationException>(() => queue.OpenAsync(job with { Expires = 1 }, default),
                "expired copy cannot borrow a verified handle");
            await Throws<InvalidOperationException>(() => queue.OpenAsync(job with { Digest = new string('0', 64) }, default),
                "stale download identity cannot borrow a verified handle");
        }
        Check(await queue.OpenAsync(job, default) == path && queue.VerificationPasses == 2,
            "after last release a new click rechecks SHA-256");
        DateTime stamp = File.GetLastWriteTimeUtc(path);
        var bytes = File.ReadAllBytes(path);
        bytes[^1] ^= 1;
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, stamp);
        await Throws<InvalidDataException>(() => queue.OpenAsync(job, default),
            "same-length same-timestamp replacement cannot bypass verification");
        Check(queue.Snapshot.Single().State == JobState.Missing, "failed copy is no longer offered for playback");
        await queue.DeleteAsync(job.Id);
    }
}
