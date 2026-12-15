using System.Text;
using System.Text.Json;
using Bili.Core;

internal static partial class Test
{
    static async Task NativeSocialChecks()
    {
        var xml = Encoding.UTF8.GetBytes("""
            <i><d p="3.2,5,25,255">top</d><d p="1.25,1,25,16777215">a &amp; b</d>
            <d p="2,7,25,0">script</d><d p="NaN,1,25,0">bad</d><d p="9,4,25,0">bottom</d></i>
            """);
        var lines = Bullet.Read(xml);
        Check(lines.Length == 3 && lines[0] == new Bullet(1.25,1,16777215,"a & b"), "plain text, sorted and special effects excluded");
        Check(lines[1].Mode == 5 && lines[2].Mode == 4, "fixed top and bottom retained");
        Check(Bullet.LowerBound(lines,3.2)==1 && Bullet.LowerBound(lines,10)==3, "seek finds first upcoming bullet");
        await Throws<CatalogError>(() => Task.FromResult(Bullet.Read("<!DOCTYPE i><i/>"u8.ToArray())), "reject DTD");
        var r = VideoSocial.Relation("""{"code":0,"data":{"like":true,"coin":1,"favorite":true}}"""u8.ToArray());
        Check(r.Mask == 7 && r.Coins == 1, "account reaction mask");
        await Throws<CatalogError>(() => Task.FromResult(VideoSocial.Relation("""{"code":-101}"""u8.ToArray())), "expired session is not a negative reaction");
        var folders = VideoSocial.Folders("""{"code":0,"data":{"list":[{"id":123,"title":"one","fav_state":1},{"id":456,"title":"two","fav_state":0}]}}"""u8.ToArray());
        Check(folders.Length == 2 && folders[0].Selected && !folders[1].Selected, "folder membership preserved");
        var fav = VideoPost.Favorite(31, folders, [456]);
        Check(fav.Form.Contains("add_media_ids=456") && fav.Form.Contains("del_media_ids=123") && fav.Form.Contains("rid=31"), "only selected folder differences sent");
        Check(VideoPost.Like(31,false).Form.Contains("like=2"),"unlike is explicit");
        Check(VideoPost.Coin(31,1).Form.Contains("multiply=1") && !VideoPost.Coin(31,1).Form.Contains("select_like=1"), "no incidental like");
        await Throws<ArgumentOutOfRangeException>(() => Task.FromResult(VideoPost.Coin(31,3)), "no oversized coin amounts");
        var progress = VideoPost.History(31,29,76,139);
        Check(progress.Form.Contains("cid=29&") && progress.Form.Contains("played_time=76") && !progress.Form.Contains("csrf"), "part progress contains no credentials");
        Check(VideoPost.History(31,29,-1,139).Form.Contains("played_time=-1"),"completion report");
        Check(VideoPost.Comment(31,29,500,"a&b").Form.Contains("msg=a%26b"), "comment cannot add form fields");
        await Throws<CatalogError>(() => Task.FromResult(VideoSocial.Success("""{"code":-400}"""u8.ToArray())), "server rejection is visible");
    }
}
