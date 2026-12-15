using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Bili.Core;

public sealed record ReleaseInfo(string Version, string Sha256, string Notes)
{
    public static ReleaseInfo Parse(byte[] bytes)
    {
        var data = JsonSerializer.Deserialize<ReleaseInfo>(bytes);
        if (data == null || !System.Version.TryParse(data.Version, out var version) || version.Build < 0 ||
            version.Revision != -1 || data.Version != version.ToString() || data.Sha256?.Length != 64 ||
            !data.Sha256.All(char.IsAsciiHexDigit) || data.Notes is not { Length: <= 1500 })
            throw new InvalidDataException("更新清单无效");
        return data;
    }

    public static async Task<ReleaseInfo> Read(HttpClient client, Uri manifest, CancellationToken token)
    {
        using var response = await client.GetAsync(manifest, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(16384, token);
        return Parse(await response.Content.ReadAsByteArrayAsync(token));
    }

    public async Task<string> Install(HttpClient client, Uri manifest, string parent, CancellationToken token)
    {
        var url = new Uri(manifest, $"bili-{Version}-win-x64.zip");
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is not (> 0 and <= 160L * 1024 * 1024) ||
            response.Content.Headers.ContentEncoding.Count != 0) throw new InvalidDataException("请检查更新包大小和编码");
        var dest = Path.Combine(Path.GetFullPath(parent), $"bili-{Version}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dest);
        string temp = Path.Combine(dest, "download.tmp");
        await using var archive = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 131072, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        await using (var incoming = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
        {
            await incoming.CopyToAsync(archive, token).ConfigureAwait(false);
            if (archive.Length != response.Content.Headers.ContentLength) throw new InvalidDataException("更新包长度不符");
        }
        archive.Position = 0;
        if (!Convert.ToHexString(await SHA256.HashDataAsync(archive, token)).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新包校验失败");
        archive.Position = 0;
        return await Task.Run(() => Extract(archive, dest, token), token);
    }

    static string Extract(Stream stream, string dest, CancellationToken token)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, true);
        if (zip.Entries.Count > 3000 || zip.GetEntry("bili/bili.exe") == null || zip.GetEntry("bili/bili.dll") == null)
            throw new InvalidDataException("更新包内容无效");
        long budget = 700L * 1024 * 1024;
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith("bili/", StringComparison.Ordinal) ||
                entry.FullName.Split('/').Any(s => s == "" || s.EndsWith('.') || s.EndsWith(' ') || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ||
                entry.Length > budget) throw new InvalidDataException("更新包目录或大小无效");
            budget -= entry.Length;
        }
        var stage = Path.Combine(dest, ".partial");
        byte[] buffer = new byte[131072];
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            var file = Path.GetFullPath(Path.Combine(stage, entry.FullName));
            if (!file.StartsWith(stage + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("更新目录无效");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var input = entry.Open();
            using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            long left = entry.Length;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int count = input.Read(buffer);
                if (count == 0) break;
                if ((left -= count) < 0) throw new InvalidDataException("解压长度不符");
                output.Write(buffer, 0, count);
            }
            if (left != 0) throw new InvalidDataException("解压文件不完整");
        }
        Directory.Move(Path.Combine(stage, "bili"), Path.Combine(dest, "bili"));
        Directory.Delete(stage);
        return Path.Combine(dest, "bili");
    }
}
