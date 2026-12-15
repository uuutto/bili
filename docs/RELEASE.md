# 发布与回归检查

bili 2.0.0 面向 Windows x64。仓库包含源码、样片、锁定依赖清单和测试，不包含个人数据库、缓存或登录资料。首次使用原生点播时，可在视频标题下方确认播放器和实际分辨率。

## 本地检查

使用 PowerShell 7 和项目指定的 .NET SDK。在项目根目录运行以下命令，准备一个全新的输出目录。

```powershell
./tools/Build.ps1 -UiTest -Destination "$PWD/artifacts/qa"
node --test tests/Player/*.test.cjs
$binary = "$PWD/artifacts/qa/bili/bili.exe"
./tools/Test-Desktop.ps1 -Binary $binary -Scenario local
./tools/Test-Desktop.ps1 -Binary $binary -Scenario endurance
./tools/Test-Desktop.ps1 -Binary $binary -Scenario native-fallback
```

桌面测试要求有交互式 Windows 会话。部分测试会读取公开网络内容。`account` 测试明确切换到官方网页播放器，使用隔离测试账号标记，验证访客和登录会话分开、退出清理和过期处理。`native-online` 检查原生分段播放、画质选择和小窗切换。

`native-hd` 仅供明确希望使用本机已有登录会话测试高清播放的开发者手动运行。该测试在独立数据目录中只读获取播放授权。设置环境变量 `BILI_HD_BENCHMARK=1` 可测量首帧、时钟、主进程 CPU 和内存，另设 `BILI_HD_SOAK=1` 追加五段各 30 秒的播放检查。不要发布测试目录或日志。

## 发布

1. 更新 `Directory.Build.props` 中的版本号及 README 下载地址，使用干净工作区。运行 `./tools/Build.ps1 -Archive -Destination "$PWD/artifacts/release"`。不要把测试构建用于分发。
2. 用 `tools/Test-Archive.ps1 -Archive` 检查生成的 ZIP。按 README 用 WiX 构建 MSI。校验安装包解压后的文件与 ZIP 版本一致。
3. 创建与源码提交对应的版本标签和 GitHub Release。将 ZIP、MSI、各自的 SHA-256 文件和 `release.json` 一起上传。客户端从 latest 发布页按需取回清单，并按版本号选择 ZIP。
4. 发布后检查匿名访问、文件大小和摘要。下载清单与应用来自同一来源，摘要只能检测传输损坏，不是代码签名。
