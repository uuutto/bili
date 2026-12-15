using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Bili.Desktop;

public partial class App : Application
{
    private Shell? shell;
    private Window? versionNotice;
    private Mutex? single;
    internal static readonly string RootPath =
#if BILI_QA
        Environment.GetEnvironmentVariable("BILI_QA") is string qa ? Path.Combine(qa, "Data") :
#endif
        File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag")) ? Path.Combine(AppContext.BaseDirectory, "Data") :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "bili");

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => Log(e.Exception);
    }
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    protected override void OnLaunched(LaunchActivatedEventArgs args) => StartShell();
    private void StartShell()
    {
        try
        {
            Directory.CreateDirectory(RootPath);
            single = new Mutex(true, @"Local\bili-" + Address.Hash(RootPath)[..24], out bool first);
            if (!first)
            {
                single.Dispose();
                single = null;
                var self = Environment.ProcessId;
                bool matched = false;
                foreach (var other in Process.GetProcessesByName("bili"))
                {
                    try
                    {
                        if (other.Id == self || other.MainModule?.FileName != Environment.ProcessPath || other.MainWindowHandle == IntPtr.Zero)
                            continue;
                        if (IsIconic(other.MainWindowHandle))
                            ShowWindow(other.MainWindowHandle, 9);
                        SetForegroundWindow(other.MainWindowHandle);
                        matched = true;
                        break;
                    }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                    finally { other.Dispose(); }
                }
                if (matched)
                    Exit();
                else
                    ShowVersionNotice();
                return;
            }
            shell = new Shell(RootPath);
#if BILI_QA
            if (Environment.GetEnvironmentVariable("BILI_QA") != null &&
                Environment.GetEnvironmentVariable("BILI_TEST_CASE") == "native-hd")
            {
                shell.AppWindow.Move(new PointInt32(-14000, -14000));
                shell.AppWindow.Show(false);
            }
            else
#endif
                shell.Activate();
            shell.Start(Environment.GetCommandLineArgs().Skip(1).FirstOrDefault());
            versionNotice?.Close();
            versionNotice = null;
        }
        catch (Exception error)
        {
            Log(error);
#if BILI_QA
            if (Environment.GetEnvironmentVariable("BILI_QA") != null)
            {
                Exit();
                return;
            }
#endif
            var errorWindow = new Window { Title = "bili", Content = new TextBlock { Text = "启动未完成，请检查本机用户目录是否可写。\n" + Reason(error), Margin = new Thickness(36), TextWrapping = TextWrapping.Wrap } };
            errorWindow.Activate();
        }
    }

    // Never stop a previous version or have two versions write the same database.
    private void ShowVersionNotice()
    {
        if (versionNotice != null)
        {
            versionNotice.Activate();
            return;
        }
        Use(new Preferences(), new Windows.UI.ViewManagement.UISettings());
        var window = new Window { Title = "打开 bili" };
        versionNotice = window;
        var title = Stack(12, true, MarkLogo(31), Text("另一个 bili 正在运行", 19, Body, true));
        var note = Text("请先关闭原来的 bili 主窗口，再点「重试」。本机历史、缓存和设置会沿用。", 14, Subtle, false, 0);
        var retry = Primary("RefreshCw", "重试", () =>
        {
            StartShell();
            if (versionNotice != null)
                note.Text = "上一个窗口仍在使用本机资料。退出后即可重试。";
        });
        var buttons = Stack(8, true, Plain(null, "取消", window.Close), retry);
        buttons.HorizontalAlignment = Horizontal.Right;
        window.Content = PanelOf(Stack(18, false, title, note, buttons), Paper, 0, new Thickness(26));
        window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "bili.ico"));
        double scale = Shell.GetDpiForWindow(WindowNative.GetWindowHandle(window)) / 96d;
        window.AppWindow.Resize(new SizeInt32((int)(440 * scale), (int)(265 * scale)));
        window.Activate();
    }

    public static void Log(Exception ex)
    {
        try
        {
#if BILI_QA
            if (Environment.GetEnvironmentVariable("BILI_QA") is string qa)
                File.AppendAllText(Path.Combine(qa, "error.log"), ex + Environment.NewLine);
#endif
            string path = Path.Combine(RootPath, "errors.log");
            if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024)
                File.Delete(path);
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} {ex.GetType().Name} {ex.HResult:X8} {ex.TargetSite?.Name}\n");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
