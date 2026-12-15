using Bili.Core;
using System.Text;

internal static partial class Test
{
    static async Task SectionsTest()
    {
        var stub = new CatalogStub();
        using var http = new HttpClient(stub);
        var catalog = new Catalog(http);
        stub.Reply = """
        {"code":0,"data":{"list":[{"bvid":"BV1xx411c7mD","title":"第一名","stat":{"view":42}},{"title":"不可用"},{"bvid":"BV1yy411c7mD","title":"第三名","stat":{"view":999}},{"bvid":"BV1xx411c7mD","title":"重复"}]}}
        """;
        var rank = Catalog.ParseRanking(Encoding.UTF8.GetBytes(stub.Reply));
        Check(!rank.More &&
            rank.Items.Count == 2 && rank.Items[0].Rank == 1 && rank.Items[1].Rank == 3, "ranking retains the site order and skips gaps without renumbering");
        var popular = await catalog.PopularAsync(0, 2, default);
        Check(stub.Target!.Contains("/popular?pn=2&ps=24") && popular.More && popular.Items.All(x => x.Rank == 0), "popular loads the correct server page independently of the chart");
        var classic = await catalog.PopularAsync(1, 1, default);
        Check(stub.Target!.EndsWith("/popular/precious") && !classic.More && classic.Items.Count == 2, "Bilibili classics have a distinct source and no fictitious pagination");
        stub.Reply = """{"code":0,"data":{}}""";
        await Throws<CatalogError>(() => Task.FromResult(Catalog.ParseRanking(Encoding.UTF8.GetBytes(stub.Reply))), "broken rank data cannot silently replace a cached chart");
        await Throws<CatalogError>(() => Task.FromResult(Catalog.ParseRanking("{broken"u8.ToArray())), "malformed web response cannot appear as a chart");
        await Throws<CatalogError>(() => Task.FromResult(Catalog.ParseRanking("""{"code":-352}"""u8.ToArray())), "restricted rankings are reported without substitute data");
        static LibraryPage Items(PageId id, string body, LibraryCursor? cursor = null) =>
            AccountLibrary.Parse(id, Encoding.UTF8.GetBytes(body), cursor);
        const string timeline = """
        {"code":0,"data":{"has_more":true,"offset":"7234567890123456789","items":[
          {"id_str":"120","type":"DYNAMIC_TYPE_AV","modules":{"module_author":{"mid":88,"name":"某 UP","pub_ts":1727680000},
           "module_dynamic":{"desc":{"text":"投稿说明"},"major":{"archive":{"bvid":"BV1xx411c7mD","title":"关注的视频","cover":"//i0.hdslb.com/abcd.jpg","duration_text":"02:30"}}}}},
          {"id_str":"121","type":"DYNAMIC_TYPE_DRAW","modules":{"module_author":{"mid":22,"name":"乙"},
           "module_dynamic":{"desc":{"text":"相册动态"},"major":{"draw":{"items":[{"src":"https://i0.hdslb.com/album.png"}]}}}}},
          {"id_str":"122","type":"DYNAMIC_TYPE_WORD","modules":{"module_author":{"mid":35,"name":"丙"},"module_dynamic":{"desc":{"text":"只有文字"}}}},
          {"id_str":"123","type":"DYNAMIC_TYPE_FORWARD","modules":{"module_author":{"name":"丁"},"module_dynamic":{"desc":{"text":"转发了动态"}}},
           "orig":{"modules":{"module_dynamic":{"major":{"archive":{"bvid":"BV1yy411c7mD","title":"原始视频","duration_text":"1:01"}}}}}},
          {"id_str":"120","type":"DYNAMIC_TYPE_WORD","modules":{"module_dynamic":{"desc":{"text":"重复"}}}},
          {"id_str":"../broken","type":"DYNAMIC_TYPE_WORD","modules":{"module_dynamic":{"desc":{"text":"非法"}}}}]}}
        """;
        var activity = Items(PageId.Dynamics, timeline);
        Check(activity.Entries.Count == 4 && activity.Entries[0] is { DynamicId: "120", Media: { Kind: MediaKind.Video, Duration: 150, Title: "关注的视频", Author: "某 UP", Created: 1727680000 } },
            "account dynamics keep the original post identity, video and creator");
        Check(activity.Entries[1].Media is { Kind: MediaKind.Post, Cover: "https://i0.hdslb.com/album.png", PublicUrl: "https://t.bilibili.com/121" }
            && activity.Entries[2].Media.Title == "只有文字" && activity.Entries[3].Media.Id == "BV1yy411c7mD", "illustrated, text and shared posts are retained");
        Check(activity.Next != null && AccountLibrary.Url(PageId.Dynamics, activity.Next).Contains("offset=7234567890123456789")
            && Items(PageId.Dynamics, timeline, activity.Next).Next == null, "opaque pagination survives and a repeated offset stops paging");
        Check(AccountLibrary.Url(PageId.Dynamics, AccountLibrary.Start(PageId.Dynamics, true)).Contains("type=video"), "video-only dynamics are filtered by the account feed");
        Check(Items(PageId.Dynamics, """{"code":0,"data":{"items":[],"has_more":false}}""").Entries.Count == 0, "genuine empty dynamics");
        await Throws<CatalogError>(() => Task.FromResult(Items(PageId.Dynamics, """{"code":-101}""")), "guest timeline cannot appear as a signed-in list");
        const string follows = """
        {"code":0,"data":{"totalPage":2,"pageSize":10,"list":[
         {"uid":55,"roomid":123,"uname":"直播作者","title":"进行中","live_status":1,"room_cover":"//i1.hdslb.com/one.jpg","area_name_v2":"游戏"},
         {"uid":56,"roomid":124,"uname":"未开播作者","live_status":0,"face":"https://i2.hdslb.com/two.jpg"},
         {"uid":55,"roomid":123,"uname":"重复","live_status":1},{"roomid":0,"uname":"不可播放"}]}}
        """;
        var following = Items(PageId.Live, follows);
        Check(following.Entries.Count == 2 && following.Entries[0].Media is { Id: "123", OnAir: true, AuthorId: 55, Section: "游戏", Cover: "https://i1.hdslb.com/one.jpg" }
            && following.Entries[1].Media is { OnAir: false, Cover: "https://i2.hdslb.com/two.jpg" }, "signed follows distinguish live and offline rooms with official covers");
        Check(following.Next != null && AccountLibrary.Url(PageId.Live, following.Next).Contains("user/following?page=2&page_size=10") &&
             Items(PageId.Live, follows, following.Next).Next == null, "account live follows use the reported page count");
        var onAir = AccountLibrary.Start(PageId.Live, true);
        var now = Items(PageId.Live, """{"code":0,"data":{"rooms":[{"room_id":155,"uid":99,"uname":"开播","title":"直播标题"}]}}""", onAir);
        Check(AccountLibrary.Url(PageId.Live, onAir).Contains("GetWebList") && now.Entries.Single().Media is { OnAir: true, Id: "155" } && now.Next == null, "live-only list supports the rooms response");
        Check(Items(PageId.Live, """{"code":0,"data":{"rooms":null,"live_count":0}}""", onAir).Entries.Count == 0, "no active room returns an empty account list");
        await Throws<CatalogError>(() => Task.FromResult(Items(PageId.Live, """{"code":-352}""")), "blocked account follows never turn into a local list");
        await Throws<CatalogError>(() => Task.FromResult(Items(PageId.Live, """{"code":0,"data":{}}""")), "unknown account following schema is not an empty list");
    }
}
