// Optional. Generated paths are checked in so building the app requires no node toolchain.
// Regenerate with lucide installed and retain the accompanying LICENSE.
const icon = require("lucide");
const fs=require("node:fs"),path=require("node:path");
const names="Compass Rss Flame Trophy Radio Clock3 History Download ShieldCheck SlidersHorizontal PanelLeftClose PanelLeftOpen Search Palette Sun Moon RefreshCw CirclePlay Ellipsis Heart Video Bookmark ImageDown ArrowLeft CircleUserRound ChevronRight ExternalLink Check Plus X PictureInPicture2 SquareArrowOutUpRight FolderOpen Folder Play Pause Volume2 VolumeX Expand Minimize2 Maximize Maximize2 Pin PinOff Trash2 Settings ListFilter HardDrive ArrowDownToLine FileVideo ListVideo Info AlertCircle CircleCheck CheckCheck LogOut ShieldOff Clock RotateCcw RotateCw Monitor Copy FilePlus ListRestart RefreshCcw CloudOff Undo2 Eye EyeOff SearchX Sparkles ChevronDown ChevronLeft CircleStop ShieldAlert UserRound MoreHorizontal ArrowUpRight CirclePause Film ListMusic WifiOff Minus Menu Link2 Laptop MonitorPlay ScreenShare CalendarDays Grid2X2 BookmarkCheck BookOpen Image Camera ListChecks Archive Box".split(' ');
const one=([tag,attrs])=>{
 const {x,y,width,height,cx,cy,r,rx,ry,x1,y1,x2,y2}=Object.fromEntries(Object.entries(attrs).map(([key,value])=>[key,+value]));
 switch(tag){
 case "path":return attrs.d;
 case "circle":return 'M'+(cx-r)+' '+cy+'a'+r+' '+r+' 0 1 0 '+(2*r)+' 0a'+r+' '+r+' 0 1 0 -'+(2*r)+' 0Z';
 case "rect":{let k=rx||ry||0;return k>0?'M'+(x+k)+' '+y+'h'+(width-2*k)+'q'+k+' 0 '+k+' '+k+'v'+(height-2*k)+'q0 '+k+' -'+k+' '+k+'h-'+(width-2*k)+'q-'+k+' 0 -'+k+' -'+k+'v-'+(height-2*k)+'q0 -'+k+' '+k+' -'+k+'Z':'M'+x+' '+y+'h'+width+'v'+height+'h-'+width+'Z'}
 case "line":return 'M'+x1+' '+y1+' L'+x2+' '+y2;
 case "polyline":return "M"+attrs.points;
 case "polygon":return "M"+attrs.points+"Z";
 default: throw Error(tag)
 }};
const lines=names.filter(n=>icon[n]).map(n=>'        ["'+n+'"] = "' + icon[n].map(one).map(d=>d.replace(/^m([\d.]+) ([\d.]+)(?=[-+ ][\d.])/,"M$1 $2l").replace(/^m/,"M")).join(" ")+'",');
console.log('Absent icons:',names.filter(n=>!icon[n]));
fs.writeFileSync(path.join(__dirname,'../src/Bili.App/Glyphs.g.cs'),'// Generated from Lucide. See Assets/Lucide-LICENSE.txt.\nnamespace Bili.Desktop;\ninternal static class Glyphs\n{\n    public static readonly Dictionary<string,string> Data = new()\n    {\n'+lines.join('\n')+'\n    };\n}\n')
