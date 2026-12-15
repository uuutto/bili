using Bili.Core;
using System.Text;

internal static partial class Test
{
    static async Task DiscussionChecks()
    {
        var hot = new DiscussionQuery(73);
        Check(hot.Url == "https://api.bilibili.com/x/v2/reply?type=1&oid=73&sort=2&pn=1&ps=20", "discussion is scoped to the video");
        Check((hot with { Latest = true, Page = 2 }).Url.Contains("sort=0&pn=2"), "latest comments are paged explicitly");
        Check((hot with { Root = 91 }).Url.Contains("/reply/reply?type=1&oid=73&root=91"), "thread uses its own root");
        var data = Encoding.UTF8.GetBytes("""
            {"code":0,"data":{"page":{"num":1,"size":2,"count":5,"acount":9},"upper":{"mid":25},
             "top":{"upper":{"rpid":91,"mid":25,"member":{"uname":"UP","level_info":{"current_level":6}},"content":{"message":"pin"}}},
             "replies":[{"rpid":91,"content":{"message":"duplicate"}},{"rpid":92,"oid":73,"rcount":4,
                "member":{"uname":"B"},"content":{"message":"text [OK]"},"action":1,"like":8}]}}
            """);
        var result = hot.Parse(data);
        Check(result.Entries.Length == 2 && result.Entries[0] is { Pinned:true, Owner:true, Level:6 }, "pin deduplicated with UP badge");
        Check(result.Total == 9 && result.More && result.Entries[1] is { Replies:4, Liked:true, Likes:8, Message:"text [OK]" }, "comment status and paging");
        Check(!hot.Parse("""{"code":0,"data":{"page":{"count":5},"replies":null}}"""u8.ToArray()).More, "no infinite pagination on empty response");
        await Throws<CatalogError>(() => Task.FromResult(hot.Parse("""{"code":-352}"""u8.ToArray())), "blocked discussion is not empty");
        Check(VideoPost.Reply(73,91,92,"a&b").Form.Contains("root=91&parent=92&message=a%26b"),"reply targets both thread and parent");
        Check(VideoPost.LikeReply(73,92,false).Form.EndsWith("action=0"),"explicit comment unlike");
    }
}
