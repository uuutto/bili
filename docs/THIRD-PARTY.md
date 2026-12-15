# bili 使用的组件

本项目与哔哩哔哩无隶属关系。在线内容、封面、商标和官方播放器由相应权利人提供。发布包没有预装 B 站视频或抓取的用户内容。

| 组件 | 用途与许可文件 |
| --- | --- |
| [.NET Runtime](https://github.com/dotnet/runtime) 10.0.16 | 自包含运行时。发行目录 `Licenses` 中的 Microsoft.NETCore.App.Runtime.win-x64 许可与第三方声明。 |
| [Windows App SDK](https://github.com/microsoft/WindowsAppSDK) 2.7.2 | WinUI、窗口管理和运行时模块。对应 Microsoft.WindowsAppSDK 系列许可与声明随发行包附上。 |
| [Windows SDK](https://aka.ms/WinSDKLicenseURL) | Windows API 投影。构建使用 Windows SDK BuildTools，SDK 条款见链接。 |
| [WebView2](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) 1.0.4370.26 | 发行包附 Microsoft.Web.WebView2 许可和声明。浏览器运行时由操作系统环境提供。 |
| [Microsoft.Data.Sqlite.Core](https://github.com/dotnet/efcore) 10.0.16 | MIT，许可在 `Microsoft.Data.Sqlite-Core.txt`。 |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) | core 2.1.14，bundle_winsqlite3 与 provider.winsqlite3 2.1.11。Copyright 2014–2024 SourceGear, LLC。Apache License 2.0 见 `SQLitePCLRaw-Apache-2.0.txt`。数据库使用 Windows 提供的 winsqlite3。 |
| [Lucide](https://lucide.dev/license) | 静态图标路径，ISC 及上游 MIT 许可见 `Assets/Lucide-LICENSE.txt`。 |

项目的 `Assets/Morning.mp4` 为随附的原创无声本机播放样片。源代码的依赖精确版本与内容摘要保存在各项目 `packages.lock.json` 中。构建时从对应 NuGet 包复制适用的许可文件。
