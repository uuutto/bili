// Runs only project smoke tests on a new non-input Win32 desktop.
using System;
using System.Text;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.ComponentModel;
using Forms = System.Windows.Forms;
internal static class Isolate
{
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private struct Startup
    {
        public int size;
        public string reserved, desktop, title;
        public int x, y, cx, cy, xChars, yChars, fill, flags;
        public short show, cb;
        public IntPtr data, input, output, error;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Child { public IntPtr process, thread; public int pid, tid; }
    [DllImport("user32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
    private static extern IntPtr CreateDesktop(string name, IntPtr dev, IntPtr config, int flags, uint access, IntPtr security);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
    private static extern bool CreateProcess(string program, StringBuilder cmd, IntPtr p, IntPtr t, bool inherit, uint flags, IntPtr env, string cwd, ref Startup si, out Child pi);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint timeout);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr handle, out int result);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string name);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint id);
    [DllImport("kernel32.dll")] private static extern uint GetProcessId(IntPtr process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr hwnd);
    [DllImport("kernel32.dll")] private static extern uint SetErrorMode(uint mode);
    private static string DesktopName;
    private static IntPtr Launch(string path, string args)
    {
        var si = new Startup { size = Marshal.SizeOf(typeof(Startup)), desktop = DesktopName };
        var line = new StringBuilder("\"" + path + "\" " + args);
        Child pi;
        if (!CreateProcess(path, line, IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero, Environment.CurrentDirectory, ref si, out pi))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        CloseHandle(pi.thread); return pi.process;
    }
    private static int Finish(IntPtr child, uint timeout)
    {
        int exit;
        if (WaitForSingleObject(child,timeout) != 0 || !GetExitCodeProcess(child,out exit)) exit = 124;
        CloseHandle(child); return exit;
    }
    private static string MutexName(string directory)
    {
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(directory));
            return @"Local\bili-" + BitConverter.ToString(hash,0,12).Replace("-","").ToLowerInvariant();
        }
    }
    private static int Run(string[] args)
    {
        SetErrorMode(3);
        if (args.Length==2 && args[0]=="peer")
        {
            using (var peer = new Forms.Form {Text=args[1], WindowState=Forms.FormWindowState.Maximized, TopMost=false})
            using (var timeout = new Forms.Timer { Interval=370000 })
            using (var poll = new Forms.Timer { Interval=600 })
            {
                peer.Controls.Add(new Forms.TextBox { Text="bili desktop integration test", Multiline=true, Dock=Forms.DockStyle.Fill });
                timeout.Tick+=delegate{peer.Close();}; timeout.Start();
                int ticks=0;
                poll.Tick+=delegate{
                    if(File.Exists("stop-peer")){peer.Close();return;}
                    if(Environment.GetEnvironmentVariable("BILI_TEST_CASE")!="release")return;
                    bool upgrade=!File.Exists("release-pid");
                    string pidFile=upgrade?"upgrade-pid":"release-pid";
                    if(!File.Exists(pidFile))return;
                    uint target;
                    if(!uint.TryParse(File.ReadAllText(pidFile),out target))return;
                    var h=FindWindow(null,upgrade?"打开 bili":"bili");
                    uint pid;
                    if(h==IntPtr.Zero||GetWindowThreadProcessId(h,out pid)==0||pid!=target||!IsWindowVisible(h)||IsHungAppWindow(h))return;
                    if(upgrade)
                    {
                        File.WriteAllText("upgrade-notice","ok");
                        PostMessage(h,0x10,IntPtr.Zero,IntPtr.Zero);
                        return;
                    }
                    if(++ticks==10)
                    {
                        File.AppendAllText("result.log","PASS release main window visible and responding on isolated desktop.\n");
                        PostMessage(h,0x10,IntPtr.Zero,IntPtr.Zero);
                    }
                }; poll.Start();
                Forms.Application.Run(peer);
            }
            return 0;
        }
        if (args.Length!=2) return 64;
        DesktopName = "biliQA" + Guid.NewGuid().ToString("N");
        IntPtr desktop = CreateDesktop(DesktopName, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try {
            Environment.SetEnvironmentVariable("BILI_QA", Environment.CurrentDirectory);
            Environment.SetEnvironmentVariable("BILI_TEST_DESKTOP", DesktopName);
            Environment.SetEnvironmentVariable("BILI_TEST_CASE", args[1]);
            var peer=Launch(Process.GetCurrentProcess().MainModule.FileName, "peer "+DesktopName);
            try {
                var exe=Path.GetFullPath(args[0]);
                bool release=args[1]=="release";
                if(release)
                {
                    // Only on a clean, disposable portable copy. Simulate a second
                    // version holding this copy's lock, then let go and start again.
                    var directory=Path.Combine(Path.GetDirectoryName(exe),"Data");
                    if(!File.Exists(Path.Combine(Path.GetDirectoryName(exe),"portable.flag"))||Directory.Exists(directory))return 3;
                    bool acquired;
                    using(var guard=new System.Threading.Mutex(false,MutexName(directory),out acquired))
                    {
                        if(!acquired)return 4;
                        var blocked=Launch(exe,"");
                        File.WriteAllText("upgrade-pid",GetProcessId(blocked).ToString());
                        if(Finish(blocked,20000)!=0||!File.Exists("upgrade-notice")||File.Exists(Path.Combine(directory,"bili.db")))return 5;
                    }
                    File.WriteAllText("result.log","PASS release shows version conflict notice without opening the database.\n");
                }
                if(args[1]=="restart" || args[1]=="watch-resume")
                {
                    foreach(string stage in new[]{"prepare","restore"})
                    {
                        Environment.SetEnvironmentVariable("BILI_RESTART_STEP",stage);
                        if(Finish(Launch(exe,"--desktop-test"),90000u)!=0||!File.Exists("passed-"+stage))return 6;
                    }
                    Environment.SetEnvironmentVariable("BILI_RESTART_STEP","recover");
                }
                var app=Launch(exe,release?"":"--desktop-test");
                if(release)File.WriteAllText("release-pid",GetProcessId(app).ToString());
                int status=Finish(app,release?45000u:360000u);
                if(status==0&&release)
                {
                    var data=Path.Combine(Path.GetDirectoryName(exe),"Data");
                    if(!File.Exists("result.log")||!File.Exists(Path.Combine(data,"bili.db"))||File.Exists(Path.Combine(data,"errors.log")))return 2;
                    File.AppendAllText("result.log","PASS release created database and shut down cleanly.\n");
                    File.WriteAllText("passed","ok");
                }
                return status;
            } finally {
                File.WriteAllText("stop-peer","");
                Finish(peer,2500);
            }
        }
        finally { CloseDesktop(desktop); }
    }
    [STAThread] public static int Main(string[] args)
    {
        try { return Run(args); }
        catch (Exception ex) { File.WriteAllText("error.log",ex.ToString()); return 1; }
    }
}
