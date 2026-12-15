using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bili.Core;

internal static partial class Test
{
    static int total;
    static readonly string folder = Path.Combine(Path.GetTempPath(), "bili-verify-" + Guid.NewGuid().ToString("N"));
    static void Check(bool fact, string detail)
    {
        if (!fact)
            throw new InvalidOperationException("Failed: " + detail);
        Console.WriteLine($"  {++total:00}  {detail}");
    }
    static async Task Throws<T>(Func<Task> action, string detail) where T : Exception
    {
        try
        {
            await action();
        }
        catch (T) { Check(true, detail); return; }
        Check(false, detail);
    }
    static async Task<DownloadJob> Wait(CacheQueue q, string id, Func<DownloadJob, bool> done)
    {
        for (int i = 0; i < 500; i++)
        {
            var item = q.Snapshot.First(t => t.Id == id);
            if (done(item))
                return item;
            await Task.Delay(20);
        }
        var j = q.Snapshot.First(t => t.Id == id);
        throw new Exception($"Timed out: {j.State}, {j.Note}, {j.Received}/{j.Total}");
    }
    static Item video = new() { Id = "BV1xx411c7mD", Kind = MediaKind.Video, Title = "一台老相机", Author = "同名", AuthorId = 16 };
    static async Task Main(string[] args)
    {
        Directory.CreateDirectory(folder);
        Console.WriteLine("Test data: " + folder);
        var source = args.FirstOrDefault(s => s.EndsWith(".mp4")) ?? "src/Bili.App/Assets/Morning.mp4";
        if (args.Contains("--offline-bench"))
        {
            await LargeFileChecks(Path.GetFullPath(source));
            return;
        }
        var config = new Preferences { Words = [" 领券 ", "abc"], BlockedAuthors = [17] };
        var standard = new RuleSet(config);
        PlaybackTests();
        await MaintenanceTests();
        await CacheVerificationTests(Path.GetFullPath(source));
        Check(Address.TryParse("https://www.bilibili.com/video/BV1xx411c7mD/?p=2&t=37", false, out var link) && link.Page == 2 && link.Seconds == 37, "BV + P + t");
        Check(Address.TryParse("【分享一个视频-哔哩哔哩】 https://www.bilibili.com/video/BV1xx411c7mD/?p=3", false, out var shared) && shared.Page == 3, "shared text opens correct part");
        Check(Address.ExtractInput("【直播分享】b23.tv/xx111") == "https://b23.tv/xx111", "bare short link in copied share");
        Check(Address.ExtractInput("https://other.invalid/?url=https://b23.tv/xx111").StartsWith("https://other.invalid/"), "nested URL in a foreign link is ignored");
        Check(Address.TryParse("https://live.bilibili.com/123", false, out var room) && room.Id == "123" && room.Kind == MediaKind.Live, "room links");
        Check(Address.TryParse("av2", false, out var av) && av.Id == "av2" && !Address.TryParse("123", false, out _), "AV and contextual numbers");
        Check(!Address.TryParse("https://www.bilibili.com.not-bili.test/video/BV1xx411c7mD", false, out _) && !Address.TryParse("file:///video/BV1xx411c7mD", false, out _), "untrusted origins");
        await Throws<InvalidOperationException>(() => Task.FromResult(Address.Embed(video, false, false)), "VOD cannot revert to a low-quality outside embed");
        Check(Address.VideoPage(Address.Watch(video)) && Address.Embed(video with
        {
            Kind = MediaKind.Live,
            Id = "6"
        }, true, false).Contains("cid=6&"), "first-party video and official live host");
        Check(!standard.Evaluate(video with
        {
            Title = "广告设计中的留白"
        }).Hidden && !standard.Evaluate(video with
        {
            Title = "这条视频没有广告"
        }).Hidden, "no false positive for ordinary ads discussion");
        Check(standard.Evaluate(video with
        {
            Promotion = true
        }).Hidden && standard.Evaluate(video with
        {
            Title = "【广告】镜头"
        }).Hidden, "source and title disclosures");
        Check(standard.Evaluate(video with
        {
            Title = "Ａｂｃ 相机"
        }).Hidden, "NFKC / case matching");
        Check(!standard.Evaluate(video).Hidden && standard.Evaluate(video with
        {
            AuthorId = 17
        }).Hidden, "only exact UID");
        var sponsored = video with
        {
            Title = "耳机评测",
            Partnership = true
        };
        var strict = new RuleSet(config with
        {
            Filtering = FilterLevel.Strict
        });
        Check(!strict.Evaluate(sponsored).Hidden && strict.Evaluate(sponsored).Suspect, "weak signal not sufficient");
        Check(strict.Evaluate(sponsored with
        {
            Description = "点击购买"
        }).Hidden && !standard.Evaluate(sponsored with
        {
            Description = "点击购买"
        }).Hidden, "strict threshold");
        Check(!strict.Evaluate(video with
        {
            Promotion = true
        }, true).Hidden && !strict.Evaluate(video with
        {
            Promotion = true,
            AllowFilter = false
        }).Hidden, "personal or fixed list protection");
        Check(!new RuleSet(config with
        {
            Exceptions = [video.Key]
        }).Evaluate(video with
        {
            Promotion = true
        }).Hidden, "restore exception");
        Check(!new RuleSet(config with
        {
            Filtering = FilterLevel.Off
        }).Evaluate(video with
        {
            Promotion = true
        }).Hidden, "filter off");
        Check(standard.Evaluate(video with { Title = "【 广\u200b 告 】新款发布" }).Hidden &&
            standard.Evaluate(video with { Title = "［推 广］镜头" }).Hidden, "spaced disclosure and invisible characters");
        Check(!strict.Evaluate(video with { Title = "本期无商业合作", Description = "购买链接" }).Suspect &&
            !strict.Evaluate(video with { Title = "本期无商业合作", Description = "购买链接" }).Hidden, "negative disclosure is not sponsorship");
        Check(!strict.Evaluate(video with { Description = "本期由小明剪辑，点击下方看花絮" }).Hidden, "ordinary production credits");
        Check(strict.Evaluate(video with { Description = "本期由镜头厂商赞助，点击购买" }).Hidden, "explicit sponsorship with purchase prompt");
        var drafts = FilterEdit.Add(config, RuleKind.Description, "试用码\nＡＢＣ\r\nabc\n");
        Check(drafts.Count == 2 && drafts.Value.Words.Length == 2 && drafts.Value.DescriptionWords.Length == 2,
            "paste lines deduplicated by normalized form and scope");
        var inText = video with { Description = "领取试用码" };
        var updated = new RuleSet(drafts.Value);
        Check(updated.Evaluate(inText).Hidden && updated.Evaluate(inText).Explanation.Contains("简介") &&
            !updated.Evaluate(video with { Title = "试用码" }).Hidden && !updated.Evaluate(inText, true).Hidden, "description rules isolated and personal records protected");
        var invalid = FilterEdit.Add(config, RuleKind.Trust, "42\n-7");
        Check(invalid.Error != null && invalid.Value == config && FilterEdit.Add(config, RuleKind.Title, new string('字', 46)).Error != null, "reject invalid rule batch without partial writes");
        var whitelist = FilterEdit.Add(config with { Filtering = FilterLevel.Strict }, RuleKind.Trust, "16\n17").Value;
        var trusted = new RuleSet(whitelist);
        Check(!trusted.Evaluate(sponsored with { Description = "领券" }).Suspect &&
            !trusted.Evaluate(sponsored with { Description = "领券" }).Hidden && !whitelist.BlockedAuthors.Contains(17), "trusted authors bypass automatic text heuristics and remove opposite block");
        Check(trusted.Evaluate(video with { Promotion = true }).Hidden && trusted.Evaluate(video with { Title = "abc" }).Hidden, "source flags and custom words still apply to trusted authors");
        var reblocked = FilterEdit.Add(whitelist, RuleKind.Block, "16").Value;
        Check(!reblocked.TrustedAuthors.Contains(16) && new RuleSet(reblocked).Evaluate(video).Hidden, "blocking removes trust");
        var hidden = FilterEdit.Hide(whitelist with { Exceptions = [video.Key] }, video);
        Check(new RuleSet(hidden).Evaluate(video.AtPage(2)).Hidden && hidden.Exceptions.Length == 0 &&
            !new RuleSet(hidden).Evaluate(video, true).Hidden && !new RuleSet(hidden with { Filtering = FilterLevel.Off }).Evaluate(video).Hidden, "hide a single BV across parts with personal and off-mode safeguards");
        var restoredVideo = FilterEdit.Restore(hidden, video);
        Check(!new RuleSet(restoredVideo).Evaluate(video).Hidden && restoredVideo.HiddenVideos.Length == 0 && restoredVideo.Exceptions.Length == 0, "restoring a manual hide removes it without a permanent exemption");
        Check(!new RuleSet(FilterEdit.Restore(config, inText with { Promotion = true })).Evaluate(inText with { Promotion = true }).Hidden, "explicit restore from automatic rule");
        Check(Display.SafeName("C:ON") == "_CON" && Display.SafeName("/file?*.") == "file" && Display.SafeName(new string('a', 400)).Length <= 80, "Windows safe names");
        Check(Preferences.Resolve(SidebarMode.Auto, 926) == SidebarMode.Wide && Preferences.Resolve(SidebarMode.Auto, 910) == SidebarMode.Compact && Preferences.Resolve(SidebarMode.Auto, 649) == SidebarMode.Hidden, "automatic sidebar thresholds");
        Check(!Address.IsImageUrl("https://fake.invalid/x", out _) && Address.Image("//i0.hdslb.com/x.jpg") == "https://i0.hdslb.com/x.jpg", "cover URL policy");
        await Throws<InvalidDataException>(() => Task.FromResult(CoverFile.Validate(Encoding.UTF8.GetBytes("<html>not an image, this is invalid</html>"))), "reject HTML image response");
        var valid = CoverFile.Validate(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+XxjcAAAAASUVORK5CYII="));
        var folderRows = AccountLibrary.Folders("""{"code":0,"data":{"list":[{"id":21,"title":"音乐"},{"id":21,"title":"重复"}]}}"""u8.ToArray());
        Check(folderRows.Single() == new FavoriteFolder(21, "音乐"), "personal folders deduplicated");
        var favoritePage = AccountLibrary.Favorites("""{"code":0,"data":{"medias":[{"type":2,"bvid":"BV11pCEzHEA2","title":"音乐","upper":{"name":"演示","mid":30}},{"type":5,"title":"其他"}],"has_more":true}}"""u8.ToArray());
        Check(favoritePage.More && favoritePage.Videos.Single().AuthorId == 30, "favorites retain author and paging without non-videos");
        await Throws<CatalogError>(() => Task.FromResult(AccountLibrary.Favorites("""{"code":-101}"""u8.ToArray())), "invalid session does not become empty favorites");
        using var season = JsonDocument.Parse("""{"ugc_season":{"title":"合集","sections":[{"episodes":[{"bvid":"BV11pCEzHEA2"},{"bvid":"BV11pCEzHEB2","title":"第二期"}]}]}}""");
        Check(Series.Parse(season.RootElement, favoritePage.Videos[0])?.Episodes.Length == 2, "season follows ordered episodes");
        Check(Series.Parse(season.RootElement, video with { Id = "outside" }) == null, "unrelated season ignored");
        var chapters = Chapter.Parse("00:00 开场\n00:10 第二节\n00:10 重复\n02:00 结束\n99:99 无效", 120);
        Check(chapters.Length == 2 && chapters[1] == new Chapter(10, "第二节"), "chapter bounds and duplicate times");
        Check(Chapter.Parse("12:30 午饭", 800).Length == 0, "ignore isolated time of day");
        Check(Chapter.Parse("01:00:01 下集\n00:08 开头", 4000).Last().Seconds == 3601, "hour stamps in time order");
        var sequence = new[] { video, video with { Id = "BV11pCEzHEA2" }, video with { Id = "BV11pCEzHEB2" } };
        Check(PlaybackPolicy.After(sequence, video.AtPage(2)) == sequence[1], "later follows source order across parts");
        Check(PlaybackPolicy.After(sequence, sequence[^1]) == null && PlaybackPolicy.After(sequence, video with { Id = "unknown" }) == null, "later stops at end or absent current item");
        using (var previewServer = new PreviewStub(valid.Bytes))
        using (var client = new HttpClient(previewServer))
        {
            var service = new CoverService(client, folder);
            const string url = "https://i0.hdslb.com/shared.jpg";
            using var first = new CancellationTokenSource();
            var a = service.PreviewAsync(url, first.Token);
            var b = service.PreviewAsync(url, default);
            first.Cancel();
            await Throws<OperationCanceledException>(() => a, "one cover consumer cancels independently");
            previewServer.Ready.SetResult();
            Check((await b)!.SequenceEqual(valid.Bytes) && previewServer.Count == 1 && service.Joined == 1, "same URL shares a transfer");
            Check((await service.PreviewAsync(url, default))!.SequenceEqual(valid.Bytes) && service.Hits == 1 && previewServer.Count == 1, "disk lookup counted once");
            await service.PreviewAsync(url + "?private", default, true);
            Check(!File.Exists(service.CachePath(url + "?private")), "personal preview remains transient");
        }
        using (var busy = new PreviewStub(valid.Bytes))
        using (var client = new HttpClient(busy))
        {
            var service = new CoverService(client, folder);
            var pending = Enumerable.Range(0, 5).Select(i => service.PreviewAsync("https://i0.hdslb.com/other" + i + ".jpg", default)).ToArray();
            try
            {
                var cached = await service.PreviewAsync("https://i0.hdslb.com/shared.jpg", default).WaitAsync(TimeSpan.FromSeconds(2));
                Check(busy.Count == 5 && cached != null && service.Hits == 1, "disk hits independent of saturated network slots");
            }
            finally { busy.Ready.SetResult(); await Task.WhenAll(pending); }
        }
        await NativeChecks();
        await CoverPlaybackPriority(valid.Bytes);
        var coverDeadline = CoverPriorityDeadline(valid.Bytes);
        var png = Path.Combine(folder, "1.png");
        await valid.WriteNewAsync(png);
        await Throws<IOException>(() => valid.WriteNewAsync(png), "existing cover preserved");
        Check(File.ReadAllBytes(png).SequenceEqual(valid.Bytes), "cover remains byte identical");
        var copyNames = await Task.WhenAll(valid.SaveUniqueAsync(folder, "1"), valid.SaveUniqueAsync(folder, "1"));
        Check(copyNames.Distinct().Count() == 2 && copyNames.Contains(Path.Combine(folder, "1 (2).png")) && copyNames.Contains(Path.Combine(folder, "1 (3).png")), "concurrent saves preserve existing image and auto-number copies");
        using (var empty = new HttpClient(new CatalogStub()))
        {
            var art = new CoverService(empty, folder);
            var url = "https://i0.hdslb.com/test-cover.jpg";
            Check(await art.TryReadPreviewAsync(url, default) == null, "offline thumbnail cache miss without network");
            await File.WriteAllBytesAsync(art.CachePath(url), valid.Bytes);
            Check((await art.TryReadPreviewAsync(url, default))?.SequenceEqual(valid.Bytes) == true, "cached cover available offline");
        }
        using (var store = new LocalStore(folder))
        {
            var keys = PlaybackKeys.Assign(PlaybackKeys.Defaults, 0, 'M');
            Check(keys[0] == 'M' && PlaybackKeys.Resolve(keys, 'M') == 37 && PlaybackKeys.Resolve(keys, 37) == 'M', "shortcut collision swaps actions");
            keys = PlaybackKeys.Assign(keys, 0, 'K');
            Check(PlaybackKeys.Resolve(keys, 'M') == 0 && PlaybackKeys.Resolve(keys, 'K') == 37, "unassigned old shortcut stays inactive");
            Check(!PlaybackKeys.Valid([37]) && !PlaybackKeys.Valid(new int[12]) && !PlaybackKeys.Allowed('Q') && !PlaybackKeys.Allowed(32), "reserved and malformed shortcuts");
            Check(PlaybackPolicy.NearEnd(48, 60) && !PlaybackPolicy.NearEnd(47, 60) && !PlaybackPolicy.NearEnd(2, 10) && !PlaybackPolicy.NearEnd(5, double.NaN), "bounded next preparation window");
            store.Save(hidden with { DescriptionWords = drafts.Value.DescriptionWords });
            var savedRules = store.LoadPreferences();
            Check(savedRules.DescriptionWords.Length == 2 && savedRules.TrustedAuthors.Contains(16) && savedRules.HiddenVideos.Single() == video.Key, "personal filter rules persist locally");
            store.Save(config with { ShortcutKeys = [0], SeekSeconds = 900 });
            Check(store.LoadPreferences().ShortcutKeys.SequenceEqual(PlaybackKeys.Defaults) && store.LoadPreferences().SeekSeconds == 5, "broken shortcuts reset safely");
            store.Save(config with { ShortcutKeys = keys, SeekSeconds = 15, PrepareNext = false });
            Check(store.LoadPreferences().ShortcutKeys.SequenceEqual(keys) && store.LoadPreferences().SeekSeconds == 15 && !store.LoadPreferences().PrepareNext, "shortcut and prefetch preferences persist");
            Check(!config.RememberQueue && config.ShowContinue, "queue storage requires opt-in");
            var localVideo = Item.Local(source) with { Duration = 20 };
            var missing = Item.Local(Path.Combine(folder, "gone.mp4"));
            var detailed = video with { Description = "private", Cover = "https://example.test/cover?token=test", Parts = [new(1, 1, "abc", 90)] };
            store.SaveQueue([localVideo, detailed.AtPage(2), video, video, missing, video with { Kind = MediaKind.Live }, video with { Id = "invalid" }]);
            var restored = store.LoadQueue();
            Check(restored.Select(i => i.PartKey).SequenceEqual([localVideo.PartKey, video.AtPage(2).PartKey, video.PartKey]), "queue preserves order, drops missing files, invalid items and duplicates");
            Check(restored[1] is { Description: "", Cover: "", Parts.Length: 0, AuthorId: 0 }, "queue excludes account fields and media URLs");
            store.Save(config with { RememberQueue = true });
            store.Add(PageId.Later, video);
            store.SavePosition(video, 43);
            store.SaveBrowse("test", [video, video with { Id = "X" }]);
            store.Add(PageId.History, video);
            store.Add(PageId.History, video.AtPage(2));
            Check(store.Library(PageId.History).Count == 1 && store.Library(PageId.History)[0].Page == 2, "history updated in place");
        }
        using (var store = new LocalStore(folder))
        {
            Check(store.LoadPreferences().Words.Length == 2 && store.ReadBrowse("test").Count == 2 && store.Contains(PageId.Later, video), "SQLite restart");
            Check(store.LoadPreferences().RememberQueue && store.LoadQueue().Count == 3, "queue survives process restart");
            store.SaveQueue([]);
            Check(store.LoadQueue().Count == 0, "clearing queue deletes the snapshot");
            Check(store.ResumeItems().Count == 0, "earlier part progress cannot leak into newer history");
            var latest = video.AtPage(2) with { Duration = 90 };
            store.Add(PageId.History, latest);
            store.SavePosition(latest, 27);
            store.SetRecovery(latest);
            Check(store.TakeRecovery() is { Seconds: 27, Media.Page: 2 } && store.TakeRecovery() == null, "interrupted playback offers the right part once");
            store.SetRecovery(latest);
            store.SetRecovery(null);
            Check(store.TakeRecovery() == null, "graceful close forgets marker");
            var file = Item.Local(source) with { Duration = 20 };
            store.Add(PageId.History, file);
            store.SavePosition(file, 9);
            Check(store.ResumeItems().Select(i => i.Seconds).SequenceEqual([9, 27]) && store.ResumeItems()[1].Media.Page == 2, "local progress sorted by history and matched by exact part");
            store.Finish(file);
            Check(store.ResumeItems().Single().Media.PartKey == latest.PartKey, "completed items excluded");
            store.SavePosition(latest, 88);
            Check(store.ResumeItems().Count == 0, "skip positions too close to end");
            store.SavePosition(latest, 0);
            Check(store.Position(video) == 43 && store.Position(video.AtPage(2)) == 0, "position separated by episode");
            store.Clear(PageId.History);
            for (int i = 0; i < 15; i++)
            {
                var other = video with { Id = "av" + (100 + i), Duration = 300 };
                store.Add(PageId.History, other);
                store.SavePosition(other, 20 + i);
            }
            var recent = store.ResumeItems();
            Check(recent.Count == 12 && recent[0].Seconds == 34 && recent[^1].Seconds == 23, "resume list only includes twelve most recent incomplete records");
            store.Clear(PageId.History);
            Check(store.ResumeItems().Count == 0 && store.Position(video) == 0 && store.Contains(PageId.Later, video), "history deletion scope");
            store.SaveBrowse("home-2", [video, video with { Id = "BV1yy411c7mD", Title = "新相机" }]);
            store.Add(PageId.Live, new Item { Kind = MediaKind.Live, Id = "55", Title = "相机频道" });
            Check(store.SearchKnown(MediaKind.Video, " 相机 ").Count == 2, "local fallback combines category snapshots and library without duplicates");
            Check(store.SearchKnown(MediaKind.Live, "相机").Single().Id == "55", "live fallback separated from videos");
            store.ClearBrowse();
            Check(store.SearchKnown(MediaKind.Video, "相机").Count == 1, "clearing snapshots preserves saved items");
            await CacheTest(store, Path.GetFullPath(source));
        }
        using (var store = new LocalStore(folder))
        {
            using var client = Catalog.CreateHttp();
            await using var q = new CacheQueue(store, client, () => config);
            var job = q.Snapshot.First(x => x.Media.Id == "after");
            Check(File.Exists(await q.OpenAsync(job, default)), "offline playback after SQLite restart");
            File.Delete(q.PathOf(job));
            await Throws<IOException>(() => q.OpenAsync(job, default), "missing file reported");
            Check(q.Snapshot.First(x => x.Id == job.Id).State == JobState.Missing, "missing status persisted");
        }
        await CatalogTest();
        await CatalogPriorityTest();
        Check(await coverDeadline >= TimeSpan.FromMilliseconds(4900),
            "a second playback extends the thumbnail hold to five seconds from the new click");
        const string shots = """{"img_x_len":2,"img_y_len":2,"image":["//i0.hdslb.com/1.jpg","//i0.hdslb.com/2.jpg"],"index":[0,0,5,10,11,25]}""";
        using var sampleShots = JsonDocument.Parse(shots);
        var grid = VideoShots.Parse(sampleShots.RootElement)!;
        Check(grid.Frame(4.99).Column == 0 && grid.Frame(5).Column == 1, "snapshot interval and double zero");
        Check(grid.Frame(12) == ("https://i0.hdslb.com/1.jpg",1,1,2) && grid.Frame(25) == ("https://i0.hdslb.com/2.jpg",0,0,2), "snapshot sheet boundary and irregular intervals");
        using var badShots = JsonDocument.Parse(shots.Replace("i0.hdslb.com", "invalid.test"));
        Check(VideoShots.Parse(badShots.RootElement) == null, "untrusted snapshot sheets rejected");
        await ChannelTest();
        await AccountTest();
        await PersonalLibraryTest();
        await SectionsTest();
        if (args.Contains("--sections"))
        {
            using var http = Catalog.CreateHttp();
            var catalog = new Catalog(http);
            foreach (var tab in new[] { 0, 1 })
            {
                var result = await catalog.PopularAsync(tab, 1, default);
                Check(result.Items.Count > 0 && result.Items.All(x => Address.Bv(x.Id)), $"public popular tab {tab} · {result.Items.Count} entries");
            }
        }
        if (args.Contains("--rooms"))
        {
            using var http = Catalog.CreateHttp();
            var catalog = new Catalog(http);
            foreach (var topic in Catalog.LiveTopics)
            {
                var result = await catalog.RoomsAsync(topic, "", 1, default);
                Check(result.Items.Count > 0 && result.Items.All(i => i.IsLive && i.PublicUrl != null), $"live tab {topic.Label} · {result.Items.Count} rooms");
            }
        }
        if (args.Contains("--topics"))
        {
            using var http = Catalog.CreateHttp();
            var catalog = new Catalog(http);
            foreach (var topic in Catalog.VideoTopics)
            {
                var result = await catalog.VideosAsync(topic, "", 1, default);
                Check(result.Items.Count > 0 && result.Items.All(i => i.Title.Length > 0 && i.PublicUrl != null) &&
                    result.Items.Any(i => i.Cover != "" && i.Author != "" && i.Duration > 0), $"video tab {topic.Label} · {result.Items.Count} cards");
            }
        }
        if (args.Contains("--online"))
            await Online();
        Console.WriteLine($"{total} checks passed");
    }
    static async Task PersonalLibraryTest()
    {
        static LibraryPage Read(PageId page, string text, LibraryCursor? cursor = null) =>
            AccountLibrary.Parse(page, Encoding.UTF8.GetBytes(text), cursor);
        var later = Read(PageId.Later, """
            {"code":0,"data":{"count":3,"list":[
                {"bvid":"BV1xx411c7mD","title":"稍后视频","owner":{"name":"甲","mid":42},"pic":"//i1.hdslb.com/abc.jpg","duration":96,"progress":30,"cid":2,"pages":[{"page":1,"cid":1,"duration":59},{"page":2,"cid":2,"duration":37}]},
                {"bvid":"BV1xx411c7mD","title":"重复"},
                {"bvid":"../bad","title":"异常"}]}}
            """);
        Check(later.Entries.Single() is { Media: { Title: "稍后视频", Page: 2, Author: "甲", Cover: "https://i1.hdslb.com/abc.jpg" }, Seconds: 30 } && later.Next == null,
            "signed watch later uses the saved part, duration, owner and progress");
        const string history = """
            {"code":0,"data":{"cursor":{"max":88,"view_at":1717286331,"business":"archive","ps":30},"list":[
                {"title":"历史视频","cover":"//i2.hdslb.com/a.jpg","author_name":"乙","author_mid":66,"progress":63,"view_at":1717286331,"duration":90,"history":{"business":"archive","bvid":"BV1yy411c7mD","page":3}},
                {"title":"已看完","cover":"https://invalid.example/p","duration":50,"progress":-1,"history":{"business":"archive","bvid":"BV1zz411c7mD","page":1}},
                {"title":"专栏","history":{"business":"article","oid":44}},{"title":"坏链接","history":{"business":"archive","bvid":"X"}}]}}
            """;
        var records = Read(PageId.History, history);
        Check(records.Entries.Count == 2 && records.Entries[0] is { Media: { Page: 3, Author: "乙", AuthorId: 66 }, Seconds: 63, Viewed: 1717286331 }
            && records.Entries[1] is { Media.Cover: "", Seconds: 0 }, "account history keeps viewed part and safe progress, skips other content types");
        Check(records.Next is { Max: 88, ViewAt: 1717286331, Business: "archive" } && Read(PageId.History, history, records.Next).Next == null,
            "history pagination stops on a repeated cursor");
        Check(AccountLibrary.Url(PageId.History, records.Next).Contains("max=88&view_at=1717286331&business=archive") &&
            AccountLibrary.Url(PageId.Later).StartsWith("https://api.bilibili.com/x/v2/history/toview/web"), "library paths and cursor are scoped to the requested account page");
        Check(Read(PageId.History, """{"code":0,"data":{"list":[]}}""").Entries.Count == 0, "genuine empty history stays empty");
        try
        {
            Read(PageId.Later, """{"code":-101}""");
            throw new Exception("expired session returned a collection");
        }
        catch (CatalogError error)
        {
            Check(error.SessionExpired && !error.RateLimited, "expired account response is distinct from an empty or blocked list");
        }
        await Throws<CatalogError>(() => Task.FromResult(Read(PageId.History, """{"code":-352}""")), "rate limit cannot silently replace account history");
        await Throws<CatalogError>(() => Task.FromResult(Read(PageId.Later, """{"code":0,"data":{}}""")), "unknown personal response is not an empty collection");
        Check(Address.Watch(records.Entries[0].Media, 63) == "https://www.bilibili.com/video/BV1yy411c7mD/?p=3&t=63", "official playback retains the account part and playback position");
        Check(!Address.VideoPage("https://www.bilibili.com.evil.invalid/video/BV1xx411c7mD/") && !Address.VideoPage(AccountStatus.LoginPage) &&
            !Address.VideoPage("https://www.bilibili.com/video/BV1xx411c7mD/wrong") && Address.VideoPage("https://www.bilibili.com/video/BV1yy411c7mD/?p=2"), "player actions only target official video documents");
    }
    static async Task AccountTest()
    {
        static AccountStatus Parse(string value) => AccountStatus.Parse(Encoding.UTF8.GetBytes(value));
        var confirmed = Parse("""{"code":0,"data":{"isLogin":true,"mid":12345,"uname":"<b>测试账号</b>","face":"//i2.hdslb.com/user.jpg","other":"unrelated-field"}}""");
        Check(confirmed is { State: LoginState.Verified, User: { Id: 12345, Name: "测试账号", Face: "https://i2.hdslb.com/user.jpg" } }, "only validated public account fields are used");
        Check(!JsonSerializer.Serialize(confirmed).Contains("unrelated-field"), "additional server fields are discarded");
        Check(Parse("""{"code":-101,"data":{"isLogin":false}}""").State == LoginState.Guest, "explicit logged-out response");
        Check(Parse("""{"code":-101,"data":{"isLogin":true,"mid":1}}""").State == LoginState.Unavailable, "contradictory response does not purge the local session");
        Check(Parse("""{"code":0,"data":{"isLogin":true,"mid":345,"uname":"\u202e","face":"https://example.org/icon"}}""").User == new Viewer(345, "UID 345", ""), "unsafe avatar domain and direction overrides discarded");
        Check(AccountStatus.Parse(new byte[262145]).State == LoginState.Unavailable, "oversized status is rejected");
        Check(Parse("""{"code":0,"data":{"isLogin":true,"mid":0}}""").State == LoginState.Unavailable, "invalid account identifiers cannot confirm sign-in");
        Check(Parse("""{"code":-352,"data":{"isLogin":false}}""").State == LoginState.Unavailable, "throttle is not a logout");
        Check(Parse("unavailable").State == LoginState.Unavailable && Parse("""{"code":0,"data":{}}""").State == LoginState.Unavailable, "invalid network responses stay unconfirmed");
        Check(AccountStatus.IsPassport(AccountStatus.LoginPage) && AccountStatus.IsReturn("https://www.bilibili.com/?from=login"), "passport URL and trusted completion host");
        Check(!AccountStatus.IsPassport("https://passport.bilibili.com.example.org/") && !AccountStatus.IsPassport("http://passport.bilibili.com/login") &&
            !AccountStatus.IsPassport("https://passport.bilibili.com:8080/login") && !AccountStatus.IsPassport("https://user@passport.bilibili.com/"), "untrusted login origins rejected");
        var path = Path.Combine(folder, "Accounts");
        var ledger = new AccountLedger(path);
        Check(!ledger.Active && !Directory.Exists(path), "guest startup does not create an account directory");
        string profile = ledger.Begin();
        Check(!ledger.Active && new AccountLedger(path).NeedsCleanup, "new and interrupted sign-in stay unauthenticated");
        await Throws<InvalidOperationException>(() => Task.Run(() => new AccountLedger(path).Commit(profile, confirmed)), "an interrupted sign-in cannot be committed after restart");
        await Throws<InvalidOperationException>(() => Task.Run(() => ledger.Commit(profile, AccountStatus.Guest)), "guest response cannot activate a draft");
        await Throws<InvalidOperationException>(() => Task.Run(() => ledger.Commit("other", confirmed)), "stale login completion rejected");
        ledger.Commit(profile, confirmed);
        var reloaded = new AccountLedger(path);
        Check(reloaded.Active && reloaded.Profile == profile, "selected WebView2 profile restored after restart");
        Check(File.ReadAllText(Path.Combine(path, "session")) == "active|" + profile[4..], "ledger stores only profile identifier and state");
        reloaded.Retire(profile);
        await Throws<InvalidOperationException>(() => Task.Run(() => reloaded.Commit(profile, confirmed)), "a late completion cannot undo logout");
        var interrupted = new AccountLedger(path);
        Check(interrupted.NeedsCleanup && !interrupted.Active, "interrupted sign-out never restores a session");
        interrupted.Erased(profile);
        Check(!File.Exists(Path.Combine(path, "session")) && new AccountLedger(path).Profile == null, "logout marker removed");
        var fresh = new AccountLedger(path);
        Check(fresh.Begin() != profile, "sign-in after logout uses a different isolated profile");
        File.WriteAllText(Path.Combine(path, "session"), "active|../invalid");
        Check(!new AccountLedger(path).Active, "malformed profile marker fails closed");
    }
    static async Task Online()
    {
        using var http = Catalog.CreateHttp();
        var catalog = new Catalog(http);
        var popular = await catalog.VideosAsync(Catalog.VideoTopics[0], "", 1, default);
        Check(popular.Items.Count > 0 && popular.Items.All(v => v.PublicUrl != null && v.Cover != ""), "Bilibili public popular feed");
        var cover = new CoverService(http, folder);
        var item = popular.Items[0];
        var file = await cover.OriginalAsync(item.Cover, default);
        Check(file.Bytes.Length > 1024, "real cover image");
        var thumb = await cover.PreviewAsync(item.Cover, default);
        Check(thumb?.Length > 512 && File.Exists(cover.CachePath(item.Cover)), "thumbnail persisted");
        var info = await catalog.DetailAsync(new Target(MediaKind.Video, item.Id), item, default);
        Check(info.Parts.Length > 0 && info.Id == item.Id, "real title, cover, owner and episode metadata");
        var rooms = await catalog.RoomsAsync(Catalog.LiveTopics[0], "", 1, default);
        Check(rooms.Items.Count > 0 && rooms.Items[0].IsLive, "public live rooms");
        var target = rooms.Items[0];
        var detail = await catalog.DetailAsync(new Target(MediaKind.Live, target.Id), target, default);
        Check(detail.Id == target.Id && detail.OnAir.HasValue, "live room state");
        try
        {
            var results = await catalog.VideosAsync(Catalog.VideoTopics[0], "风景", 1, default);
            Check(results.Items.Count > 0 && results.Items.All(x => !x.Title.Contains("<em")), "video search and plain text titles");
            var next = await catalog.VideosAsync(Catalog.VideoTopics[0], "风景", 2, default);
            Check(next.Items.Any(x => results.Items.All(i => i.Id != x.Id)), "second public keyword page");
            var liveSearch = await catalog.RoomsAsync(Catalog.LiveTopics[0], "游戏", 1, default);
            Check(liveSearch.Items.Count > 0 && liveSearch.Items.All(x => x.IsLive), "public live search has real rooms");
        }
        catch (CatalogError error) when (error.RateLimited)
        {
            Console.WriteLine("SKIP   video keyword search: guest session currently rate-limited.");
        }
    }

    sealed class PreviewStub(byte[] bytes) : HttpMessageHandler
    {
        public int Count;
        public readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Count);
            await Ready.Task.WaitAsync(token);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }
    }
    sealed class CatalogStub : HttpMessageHandler
    {
        internal int Calls;
        internal string Reply = "";
        internal HttpStatusCode Status = HttpStatusCode.OK;
        internal string? Target;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            Calls++;
            Target = req.RequestUri?.AbsoluteUri;
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Reply, Encoding.UTF8, "application/json") });
        }
    }
    sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Time = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Time;
    }
    static async Task CatalogTest()
    {
        var stub = new CatalogStub();
        using var http = new HttpClient(stub);
        var clock = new ManualTime();
        var catalog = new Catalog(http, clock);
        stub.Reply = """<script>window.__pinia=(function(a){return {searchTypeResponse:{searchTypeResponse:{page:1,numPages:3,result:[{"bvid":"BV1xx411c7mD","title":"<em class=\"keyword\">相机</em> &amp; 书","author":"A","duration":"2:09","rights":{"no_share":1},"is_ad":true},{"bvid":"bad","title":"bad"}]}}}}(0))</script>""";
        var videos = await catalog.VideosAsync(Catalog.VideoTopics[0], "相机 & 书", 1, default);
        Check(stub.Target?.Contains("keyword=" + Uri.EscapeDataString("相机 & 书")) == true, "query parameters escaped");
        Check(videos.More && videos.Items.Count == 1 && videos.Items[0] is { Title: "相机 & 书", Duration: 129, Promotion: true, EmbedAllowed: false }, "keyword highlights, rights, duration and promotion parsing");
        await Throws<InvalidOperationException>(() => Task.FromResult(Address.Embed(videos.Items[0], false, false)), "no embed when sharing disabled");
        stub.Reply = """<script>window.__pinia=(function(a){return {searchTypeResponse:{searchTypeResponse:{page:1,pageinfo:{live_room:{numPages:1}},result:{live_room:[{roomid:3021,title:"<em>游戏</em>直播",uname:"小风",live_status:1,online:638}]}}}}}(0))</script>""";
        var rooms = await catalog.RoomsAsync(Catalog.LiveTopics[0], "游戏", 1, default);
        Check(!rooms.More && rooms.Items.Single() is { Id: "3021", Title: "游戏直播", Author: "小风", OnAir: true }, "live search room metadata");
        stub.Status = HttpStatusCode.PreconditionFailed;
        for (int i = 0; i < 2; i++)
        {
            bool limited = false;
            try
            {
                await catalog.VideosAsync(Catalog.VideoTopics[0], "测试", 1, default);
            }
            catch (CatalogError e) { limited = e.RateLimited; }
            Check(limited, i == 0 ? "guest search limited" : "blocked request throttled locally");
        }
        Check(stub.Calls == 3, "cooldown does not issue repeated requests");
        clock.Time = clock.Time.AddSeconds(61);
        await Throws<CatalogError>(() => catalog.VideosAsync(Catalog.VideoTopics[0], "测试", 1, default), "request allowed after first cooldown");
        clock.Time = clock.Time.AddSeconds(61);
        await Throws<CatalogError>(() => catalog.VideosAsync(Catalog.VideoTopics[0], "测试", 1, default), "second cooldown covers two minutes");
        Check(stub.Calls == 4, "suppressed attempts do not count as new server rejections");
        stub.Status = HttpStatusCode.OK;
        stub.Reply = """{"code":0,"data":{"list":[{"bvid":"BV1xx411c7mD","title":"正常推荐"}],"no_more":true}}""";
        var feed = await catalog.VideosAsync(Catalog.VideoTopics[0], "", 1, default);
        Check(!feed.More && feed.Items.Count == 1, "search throttle does not affect home");
    }

    static async Task ChannelTest()
    {
        var stub = new CatalogStub();
        using var http = new HttpClient(stub);
        var catalog = new Catalog(http);
        var fixture = """
            <script>window.__initialState=(function(a,b,c,d,e){return {global:{headCardList:[
            {bvid:a,title:{text:b},author:{mid:"567",name:"乐队 · 12-01"},cover:c,stats:[{text:"1.2万"},{text:d}]},
            {bvid:a,title:{text:b},author:{mid:0},stats:[]},{bvid:e,title:{text:"bad"}}]}}}("BV1xx411c7mD","音乐 &amp; 旅行","\u002F\u002Fi0.hdslb.com/bfs/archive/example.jpg","1:03:04","https://invalid/"))</script>
            """;
        stub.Reply = "<html>暂时不可用</html>";
        await Throws<CatalogError>(() => catalog.VideosAsync(Catalog.VideoTopics[1], "", 1, default), "empty section response is not a successful empty snapshot");
        stub.Reply = fixture;
        var games = await catalog.VideosAsync(Catalog.VideoTopics[2], "", 1, default);
        Check(!games.More && games.Items.Count == 1 && games.Items[0] is
        {
            Id: "BV1xx411c7mD", Title: "音乐 & 旅行",
            Author: "乐队", AuthorId: 567, Section: "游戏", Duration: 3784, Views: 12000, Cover: "https://i0.hdslb.com/bfs/archive/example.jpg"
        },
            "public channel cards keep publisher, original cover and duration, ignoring duplicates and external links");
        stub.Reply = """
            <script>window.__pinia=(function(a,b,c){return {searchTypeResponse:{searchTypeResponse:{numPages:2,page:1,result:[
            {bvid:"BV1yy411c7mD",title:a,duration:"2:03",author:b,mid:10,pic:c}]}}}}("<em>摄影</em>与 void 0","Jane",void 0))</script>
            """;
        var photo = await catalog.VideosAsync(Catalog.VideoTopics[7], "", 1, default);
        Check(photo.More && photo.Items.Single() is { Title: "摄影与 void 0", Duration: 123, Author: "Jane", Cover: "" },
            "photography uses public video search cards without evaluating scripts");
        stub.Reply = fixture.Replace("title:{text:b}", "title:{text:test()}");
        await Throws<CatalogError>(() => catalog.VideosAsync(Catalog.VideoTopics[3], "", 1, default), "non-data channel expressions are rejected");
        stub.Reply = """{"code":-352}""";
        await Throws<CatalogError>(() => catalog.RoomsAsync(Catalog.LiveTopics[1], "", 1, default), "live room area can be throttled");
        stub.Reply = """{"code":0,"data":{"count":1,"list":[{"roomid":123,"title":"手游"}]}}""";
        var area = await catalog.RoomsAsync(Catalog.LiveTopics[2], "", 1, default);
        Check(area.Items.Single().Id == "123", "one live area does not poison another");
        await Throws<CatalogError>(() => catalog.RoomsAsync(Catalog.LiveTopics[1], "", 2, default), "cooldown still covers pagination in the affected area");
    }
    static async Task MaintenanceTests()
    {
        var original = new Preferences { Words = ["关键词"], RecentTerms = ["private-example"], Monitor = "display-example", BlackPaper = true };
        var bytes = PreferenceBackup.Encode(original);
        Check(!Encoding.UTF8.GetString(bytes).Contains("-example"), "backup omits search and display identifiers");
        var local = new Preferences { StoreHistory = false, RecentTerms = ["keep"], MiniWidth = 501 };
        var restored = PreferenceBackup.Decode(bytes, local);
        Check(restored.BlackPaper && restored.Words.Single() == "关键词" && restored.RecentTerms.Single() == "keep" &&
            !restored.StoreHistory && restored.MiniWidth == 501, "backup restores filters and theme preserving device data");
        await Throws<InvalidDataException>(() => Task.FromResult(PreferenceBackup.Decode(PreferenceBackup.Encode(original with { HoldRate = 7 }), local)), "invalid options rejected");
        await Throws<InvalidDataException>(() => Task.FromResult(ReleaseInfo.Parse("{}"u8.ToArray())), "invalid update rejected");
        static byte[] Package(string extra)
        {
            using var pack = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(pack, System.IO.Compression.ZipArchiveMode.Create, true))
                foreach (var name in new[] { "bili/bili.exe", "bili/bili.dll", extra })
                {
                    using var item = zip.CreateEntry(name).Open();
                    item.Write("sample"u8);
                }
            return pack.ToArray();
        }
        var package = Package("bili/Assets/content.txt");
        static ReleaseInfo Info(byte[] data) => new("2.0.1", Convert.ToHexString(SHA256.HashData(data)), "test");
        static HttpClient Client(byte[] data) => new(new FileServer(data) { Interrupt = false });
        var url = new Uri("https://example.org/release.json");
        using var docs = Client(JsonSerializer.SerializeToUtf8Bytes(Info(package)));
        var release = await ReleaseInfo.Read(docs, url, default);
        using var client = Client(package);
        var path = await release.Install(client, url, folder, default);
        Check(File.ReadAllText(Path.Combine(path, "Assets", "content.txt")) == "sample", "verified update extracts into separate folder");
        await Throws<InvalidDataException>(() => (release with { Sha256 = new string('0',64) }).Install(client, url, folder, default), "mismatched digest blocks installation");
        var unsafeTree = Package("bili/../../outside.txt");
        using var other = Client(unsafeTree);
        await Throws<InvalidDataException>(() => Info(unsafeTree).Install(other, url, folder, default), "reject paths outside update directory");
    }

    sealed class FileServer(byte[] contents) : HttpMessageHandler
    {
        internal bool Interrupt = true;
        internal bool IgnoreRange;
        internal string Tag = "v1";
        internal List<long?> Begins = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            var start = req.Headers.Range?.Ranges.Single().From;
            Begins.Add(start);
            int offset = (int)(IgnoreRange ? 0 : start ?? 0);
            var len = contents.Length - offset;
            var stream = new MemoryStream(contents, offset, Interrupt ? len / 2 : len, false);
            var response = new HttpResponseMessage(offset > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new StreamContent(stream) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
            response.Content.Headers.ContentLength = len;
            response.Headers.ETag = new EntityTagHeaderValue("\"" + Tag + "\"");
            if (offset != 0)
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, contents.Length - 1, contents.Length);
            return Task.FromResult(response);
        }
    }
    static async Task CacheTest(LocalStore store, string path)
    {
        var bytes = File.ReadAllBytes(path);
        var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var handler = new FileServer(bytes);
        using var http = new HttpClient(handler);
        var pref = new Preferences();
        var q = new CacheQueue(store, http, () => pref);
        Check(CacheQueue.HasMp4Video(path), "MP4 track validation");
        var one = Path.Combine(folder, "Batch A.mp4");
        var two = Path.Combine(folder, "Batch B.mp4");
        var bogus = Path.Combine(folder, "blank.mp4");
        File.Copy(path, one);
        File.Copy(path, two);
        File.WriteAllText(bogus, new string('x', 100));
        var plan = q.PreviewImport([one, one, two, bogus, Path.Combine(folder, "not-found.mp4"), "https://example.invalid/video.mp4"]);
        Check(plan.Files.Count == 2 && plan.Skipped.Count == 4 && plan.Bytes == bytes.Length * 2L && plan.CanImport, "batch preflight rejects duplicates, invalid MP4, missing and remote inputs");
        Check(q.Snapshot.Count == 0, "preview is read-only");
        await Throws<InvalidOperationException>(() => Task.FromResult(q.Import(plan, false)), "batch requires explicit authorization");
        Check(!CacheLibrary.Fits(100, 10, 95, long.MaxValue) && !CacheLibrary.Fits(100, 70, 30, 30) &&
            CacheLibrary.Fits(100, 70, 30, long.MaxValue), "batch limits account for existing usage and free disk reserve");
        File.SetLastWriteTimeUtc(one, File.GetLastWriteTimeUtc(one).AddSeconds(-10));
        Check(q.Import(plan, true) == 0 && q.Snapshot.Count == 0, "changed source invalidates entire batch before writing");
        plan = q.PreviewImport([one, two]);
        pref = pref with { LimitMiBs = 1 };
        Check(q.Import(plan, true) == 2, "batch creates two distinct jobs");
        var firstId = CacheQueue.Identity(Item.Local(one), "原文件");
        var secondId = CacheQueue.Identity(Item.Local(two), "原文件");
        await Wait(q, firstId, x => x.State == JobState.Downloading);
        await q.PauseManyAsync([firstId, secondId]);
        Check(q.Snapshot.All(x => x.State == JobState.Paused), "pause captures active and pending jobs");
        Check(!q.PreviewImport([one, two]).CanImport && q.Import(plan, true) == 0, "repeat import cannot reset paused jobs");
        Check(q.ResumeMany([secondId]) == 1, "resume only selected job");
        await Wait(q, secondId, x => x.Complete);
        Check(CacheLibrary.Select(q.Snapshot, CacheStatus.Paused, "ｂａｔｃｈ", CacheOrder.Newest).Single().Id == firstId, "case and width insensitive search within paused filter");
        Check(CacheLibrary.Select(q.Snapshot, CacheStatus.Ready, "", CacheOrder.Largest).Single().Id == secondId, "ready filter excludes paused jobs");
        var fake = q.Snapshot[0] with { State = JobState.Completed, Expires = 1, Total = 99999999 };
        Check(CacheLibrary.Select([fake], CacheStatus.Attention, "", CacheOrder.Title).Count == 1 &&
            CacheLibrary.Select([fake], CacheStatus.Ready, "", CacheOrder.Title).Count == 0, "expired copies excluded from ready group");
        Check(CacheLibrary.Select(q.Snapshot, CacheStatus.All, "", CacheOrder.Title).First().Id == firstId &&
            CacheLibrary.Select([..q.Snapshot, fake], CacheStatus.All, "", CacheOrder.Largest).First() == fake, "cache title and size ordering");
        File.Delete(one);
        Check(q.ResumeMany([firstId, secondId]) == 0, "unavailable local source stays paused");
        await q.DeleteAsync(firstId);
        await q.DeleteAsync(secondId);
        Check(File.Exists(two) && q.Snapshot.Count == 0, "batch cache cleanup preserves originals");
        pref = pref with { LimitMiBs = 0 };
        await Throws<InvalidOperationException>(() => Task.FromResult(q.Add(video, path, false)), "authorization required");
        await Throws<InvalidOperationException>(() => Task.FromResult(q.Add(video with { Kind = MediaKind.Live }, path, true)), "live recordings excluded");
        await Throws<InvalidOperationException>(() => Task.FromResult(q.Add(video, path, true, expires: 1)), "expired grant");
        await Throws<InvalidDataException>(() => Task.FromResult(q.Add(video, video.PublicUrl!, true)), "web page is not a file source");
        var j = q.Add(video, path, true);
        var j2 = q.Add(video, path, true);
        var j3 = q.Add(video.AtPage(2), path, true);
        var j4 = q.Add(video, path, true, "540p");
        Check(j.Id == j2.Id && j.Id != j3.Id && j.Id != j4.Id, "cache keys and deduplication");
        j = await Wait(q, j.Id, x => x.Complete);
        Check(j.Digest == digest && j.Total == bytes.Length, "file copied and hashed");
        Check(File.Exists(await q.OpenAsync(j, default)), "verified local copy");
        q.Prepare(j);
        await Throws<IOException>(() => Task.Run(() =>
        {
            using var write = File.Open(q.PathOf(j), FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        }), "cache preverification excludes writers");
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel();
            await Throws<OperationCanceledException>(() => q.OpenAsync(j, cancel.Token), "cancelled claim releases preparation");
        }
        q.Prepare(j);
        Check(await q.OpenAsync(j, default) == q.PathOf(j), "preverified cache is consumed once");
        var broken = File.ReadAllBytes(q.PathOf(j));
        broken[^1] ^= 1;
        File.WriteAllBytes(q.PathOf(j), broken);
        q.Prepare(j);
        await Throws<InvalidDataException>(() => q.OpenAsync(j, default), "same-length corrupted media rejected after speculative hash");
        await q.DeleteAsync(j.Id);
        Check(!File.Exists(q.PathOf(j)) && File.Exists(path), "removal confined to cache folder");
        var mismatch = q.Add(video with
        {
            Id = "bad-hash"
        }, path, true, digest: new string('0', 64));
        await Wait(q, mismatch.Id, x => x.State == JobState.Failed);
        Check(!File.Exists(q.PathOf(mismatch)), "bad digest is not promoted");
        Check(!File.Exists(Path.ChangeExtension(q.PathOf(mismatch), ".part")), "failed integrity check discards unusable partial file");
        const string url = "https://authorized.example/media.mp4?ticket=private-sample";
        foreach (string mode in new[] { "partial", "changed", "ignore" })
        {
            handler.Interrupt = true;
            handler.Tag = "v1";
            handler.IgnoreRange = false;
            handler.Begins.Clear();
            var download = q.Add(video with
            {
                Id = mode
            }, url, true);
            var failed = await Wait(q, download.Id, x => x.State == JobState.Failed);
            Check(!File.Exists(q.PathOf(failed)) && failed.Validator != null, "interrupted stream: " + mode);
            handler.Interrupt = false;
            if (mode == "changed")
                handler.Tag = "v2";
            if (mode == "ignore")
                handler.IgnoreRange = true;
            q.Resume(download.Id);
            var done = await Wait(q, download.Id, x => x.Complete);
            Check(done.Digest == digest && handler.Begins[1] == bytes.Length / 2, "range request and final digest: " + mode);
            if (mode == "changed")
                Check(handler.Begins.Count == 3 && handler.Begins.Last() == null, "changed ETag triggers full transfer");
            Check(!JsonSerializer.Serialize(store.Jobs()).Contains("private-sample"), "temporary URL absent from persistent queue");
        }
        pref = pref with
        {
            LimitMiBs = 1
        };
        var slow = q.Add(video with
        {
            Id = "after"
        }, path, true);
        await Wait(q, slow.Id, x => x.State == JobState.Downloading && x.Received > 0);
        await q.PauseAsync(slow.Id);
        Check(q.Snapshot.First(x => x.Id == slow.Id).State == JobState.Paused, "pause and preserve partial file");
        await q.DisposeAsync();
        await using var retry = new CacheQueue(store, http, () => new());
        retry.Resume(slow.Id);
        var result = await Wait(retry, slow.Id, x => x.Complete);
        Check(result.Digest == digest && File.Exists(retry.PathOf(result)), "resume after process restart");
    }
}
