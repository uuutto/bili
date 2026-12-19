<h1 align="center">bili</h1>

<p align="center">
  适用于 Windows x64 的非官方哔哩哔哩客户端<br>
  原生点播 · 置顶小窗 · 极简直播
</p>

<p align="center">
  <strong><a href="https://github.com/uuutto/bili/releases/download/v2.0.0/bili-2.0.0-win-x64.msi">安装版 MSI · 55 MiB</a></strong>　|　
  <strong><a href="https://github.com/uuutto/bili/releases/download/v2.0.0/bili-2.0.0-win-x64.zip">免安装版 ZIP · 69 MiB</a></strong>　|　
  <a href="https://github.com/uuutto/bili/releases/tag/v2.0.0">v2.0.0 发布说明与校验值</a>
</p>

<p align="center">
  <img src="https://raw.githubusercontent.com/uuutto/bili/main/docs/images/discover.png" width="760" alt="bili 2.0.0 浅色主题的发现页，左侧为可收起的导航栏，顶部可搜索视频、切换分区和管理过滤规则">
</p>

## 第一次使用

已在 **Windows 11 x64** 验证。发行包自带 .NET 10 和 Windows App SDK。登录、直播和官方网页播放需要 [WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/)。

| 你想怎么用 | 下载后怎么做 |
| --- | --- |
| 日常使用，保留开始菜单入口 | 运行 **MSI**，安装到当前用户，再从开始菜单打开 bili。 |
| 先试用，或与旧版分目录存放 | 将 **ZIP** 完整解压到新目录，运行 `bili\bili.exe`。保留同目录的文件和子目录。 |

两个包都未签名。请从本仓库的 [Releases](https://github.com/uuutto/bili/releases) 下载，按[安装指南](https://github.com/uuutto/bili/blob/main/docs/FAQ.md#校验下载文件)核对 SHA-256。**安装版和免安装版默认共用本机资料库**，想分开存放可开启[便携模式](https://github.com/uuutto/bili/blob/main/docs/FAQ.md#便携模式)。

按 **Ctrl + K** 搜索关键词，或粘贴 BV 号、视频链接直接播放。想先离线试用，可以打开「离线缓存」里的《晨湖》无声短片。

## 常用功能

| 场景 | 操作 |
| --- | --- |
| 看视频 | 新安装默认优先原生点播，最高支持普通 1080P，取决于片源和账号权限。按 `D` 切换弹幕，点击「评论区」才加载评论。 |
| 边工作边看 | 按 `P` 打开独立置顶小窗，拖动边缘调大小。按 `F` 进入专注模式，双击画面切换全屏。 |
| 看直播 | 登录后到「直播 → 我的关注」找主播。按 `J` 收起房间信息、导航和推荐。 |
| 接着看 | 登录后查看账号动态、收藏夹、稍后再看和历史。原生播放页的「本机稍后再看」仅保存在这台电脑。 |
| 整理首页 | 用关键词、UP 主或单条规则过滤公开列表里的推广。按 `Ctrl + B` 收放侧栏，点调色盘切换深浅主题和强调色。 |
| 保存内容 | 右键卡片保存封面。离线缓存支持自有或获准使用的 MP4 文件和直链，无法直接下载任意 B 站视频或录制直播。 |

## 文档与反馈

- [使用指南](https://github.com/uuutto/bili/blob/main/docs/GUIDE.md) · [快捷键](https://github.com/uuutto/bili/blob/main/docs/GUIDE.md#快捷键) · [性能设置](https://github.com/uuutto/bili/blob/main/docs/GUIDE.md#性能模式)
- [升级与备份](https://github.com/uuutto/bili/blob/main/docs/FAQ.md#升级与回滚) · [常见问题](https://github.com/uuutto/bili/blob/main/docs/FAQ.md#常见问题) · [数据与隐私](https://github.com/uuutto/bili/blob/main/docs/FAQ.md#数据与隐私)
- [从源码构建与测试](https://github.com/uuutto/bili/blob/main/docs/RELEASE.md) · [第三方组件](https://github.com/uuutto/bili/blob/main/docs/THIRD-PARTY.md) · [反馈问题](https://github.com/uuutto/bili/issues)

bili 与哔哩哔哩无隶属关系。在线内容、封面和商标归各自权利人所有。
