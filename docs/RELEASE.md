# 从源码构建 bili

[返回首页](../README.md) · [桌面测试](#桌面测试) · [生成发布包](#生成发布包) · [发布清单](#发布清单) · [第三方组件](THIRD-PARTY.md)

只想运行客户端，请从 [Releases](https://github.com/uuutto/bili/releases/latest) 下载发行包。以下步骤面向开发者，命令均在 **Windows x64、PowerShell 7、仓库根目录** 下运行。

## 准备环境

- 使用 [global.json](../global.json) 指定的 .NET 10 SDK，当前基准版本为 `10.0.405`。构建脚本优先使用 `.build/dotnet/dotnet.exe`，否则从 PATH 查找 `dotnet.exe`。
- 首次还原需要访问 NuGet。脚本使用锁定的依赖版本，缓存放在 `.build` 下。
- 仅运行网页播放器测试时需要 Node.js，示例使用 Node.js 24。生成 MSI 另需 WiX 4.0.6。

```powershell
git clone https://github.com/uuutto/bili.git
Set-Location bili
./tools/Build.ps1
```

[Build.ps1](../tools/Build.ps1) 会还原依赖、运行核心测试并发布自包含的 Windows x64 程序。末行 `Executable` 给出可执行文件的完整路径。默认输出到 `artifacts/<时间戳>/bili/`。指定 `-Destination` 时必须使用全新目录。

## 代码导航

| 入口 | 适合从这里查看 |
| --- | --- |
| [Bili.App](../src/Bili.App) | WinUI 3 窗口、列表、登录、直播与桌面小窗。应用从 [App.xaml.cs](../src/Bili.App/App.xaml.cs) 启动。 |
| [NativeOnline.cs](../src/Bili.App/NativeOnline.cs) · [DashVideo.cs](../src/Bili.Core/DashVideo.cs) | 原生点播的播放源选择、分轨读取和切换到官方播放器的条件。 |
| [WebSurface.cs](../src/Bili.App/WebSurface.cs) · [网页控制脚本](../src/Bili.App/Assets/Player/controls.js) | WebView2 播放与网页控制。 |
| [Bili.Core](../src/Bili.Core) | 目录请求、过滤规则、播放队列、SQLite 本机存储、离线缓存和更新包校验。 |
| [核心测试](../tests/Bili.Tests) · [播放器测试](../tests/Player) · [桌面测试宿主](../tests/DesktopProbe) | 分别检查业务逻辑、网页控制脚本和 Windows 窗口行为。 |

## 桌面测试

普通构建已经执行核心测试。需要真实网络用例时加 `-Online`。下列命令分别运行网页脚本测试，并生成带专用测试入口的桌面构建。桌面测试需要交互式 Windows 会话，部分场景需要网络和 WebView2。

```powershell
node --test tests/Player/controls.test.cjs tests/Player/live.test.cjs

$qa = Join-Path $PWD ("artifacts/qa-" + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
./tools/Build.ps1 -UiTest -Destination $qa
$binary = Join-Path $qa 'bili/bili.exe'
./tools/Test-Desktop.ps1 -Binary $binary -Scenario local
./tools/Test-Desktop.ps1 -Binary $binary -Scenario native-fallback
```

可将 `-Scenario` 替换为下表中的值。完整列表见 [Test-Desktop.ps1](../tools/Test-Desktop.ps1)。结果默认放在 `.build/checks/`，请勿上传包含用户资料的日志、截图或测试目录。

| 场景 | 检查内容 |
| --- | --- |
| `local` | 随附样片、离线缓存及小窗操作 |
| `native-fallback` | 原生点播默认值、保存的选择与官方播放回退 |
| `native-online` | 在线分段播放、画质与小窗切换 |
| `account` | 使用隔离测试标记和官方网页播放器，检查访客与登录会话隔离、退出清理和失效处理 |
| `endurance` | 重复打开视频、切换小窗并检查资源释放 |

`native-hd` 会使用本机已有的登录会话读取高清播放授权，仅在明确需要测试该账号时单独运行。它使用独立测试数据库。设置环境变量 `BILI_HD_BENCHMARK=1` 可测首帧、播放时钟、主进程 CPU 和内存，再设 `BILI_HD_SOAK=1` 可追加五段各 30 秒的连续播放检查。

## 生成发布包

请在同一个 PowerShell 会话中依次运行下面两段命令。`-UiTest` 和 `-Archive` 互斥。发布前请核对 [Directory.Build.props](../Directory.Build.props) 中的版本号。

### ZIP 与校验文件

从 Git 工作区构建时，SDK 默认可能在产品版本后追加提交号，例如 `2.0.0+…`。MSI 构建脚本要求产品版本与项目版本完全一致。下面的设置仅在构建期间关闭该后缀，完成后恢复原值。

```powershell
$release = Join-Path $PWD ("artifacts/release-" + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
$previous = $env:IncludeSourceRevisionInInformationalVersion
try {
    $env:IncludeSourceRevisionInInformationalVersion = 'false'
    ./tools/Build.ps1 -Archive -Destination $release
} finally {
    $env:IncludeSourceRevisionInInformationalVersion = $previous
}
$zip = Get-ChildItem -LiteralPath $release -File -Filter 'bili-*-win-x64.zip'
./tools/Test-Archive.ps1 -Archive $zip.FullName
```

[Test-Archive.ps1](../tools/Test-Archive.ps1) 需要同一构建目录里的 `bili` 文件夹、ZIP 和校验文件。它会核对摘要、更新清单和解压内容，再在隔离副本中检查启动、版本冲突提示与关闭流程。若需在客户端更新提示中展示说明，可给构建脚本传 `-ReleaseNotes`，最多 1500 个字符。

### 每用户 MSI

如果本机只在项目里安装了 SDK，可将下方的 `dotnet` 替换为 `./.build/dotnet/dotnet.exe`。已有 WiX 4.0.6 时跳过安装步骤。

```powershell
if (!(Test-Path -LiteralPath './.build/wix/wix.exe')) {
    dotnet tool install wix --version 4.0.6 --tool-path .build/wix
}
./tools/Build-Installer.ps1 -Release $release -Wix "$PWD/.build/wix/wix.exe"
```

[Build-Installer.ps1](../tools/Build-Installer.ps1) 读取 `$release/bili`，生成面向当前用户的 MSI 和校验文件。如遇 `Version mismatch`，检查 `(Get-Item "$release/bili/bili.exe").VersionInfo.ProductVersion`，按上面的 ZIP 步骤使用新目录重新构建。

## 发布清单

1. 核对源码版本、README 下载地址和发布说明。检查构建输出中没有测试入口、个人数据库或登录资料。
2. 对照 ZIP 核对 MSI 解包内容。安装、启动、升级和卸载需要在测试环境另行验证，解包校验无法覆盖这些操作。
3. 为对应提交创建版本标签和 GitHub Release。以 2.0.0 为例，只需上传下列五个文件，源代码归档由 GitHub 提供。

   ```text
   bili-2.0.0-win-x64.msi
   bili-2.0.0-win-x64.msi.sha256
   bili-2.0.0-win-x64.zip
   bili-2.0.0-win-x64.zip.sha256
   release.json
   ```

4. 核对远端文件大小和 SHA-256，再发布正式版。用未登录状态检查下载链接及 [latest 更新清单](https://github.com/uuutto/bili/releases/latest/download/release.json)。清单里的 `Version` 必须与 ZIP 文件名对应，`Sha256` 对应 ZIP 的摘要。
5. 在发布说明里写清签名状态、已验证的系统以及已知限制。升级和备份步骤见[用户指南](FAQ.md#升级与回滚)。
