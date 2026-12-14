// MMG守护.exe —— 无窗口自启启动器
//
// 存在的原因（v1.0.6）：
//   自启项如果直接写 powershell.exe -WindowStyle Hidden -File mmg-daemon.ps1，
//   在 Windows 11 上必然弹一个控制台窗口。原因是 powershell 是控制台子系统程序，
//   Explorer 拉起它时先创建一个「可见」控制台，随后 powershell 再执行 -WindowStyle Hidden
//   去隐藏 —— 但此时控制台已经被系统委派给 Windows Terminal（默认终端应用程序），
//   拿到的 HWND 已经不是最终显示的那个窗口，隐藏就失效了，于是屏幕上留下一个
//   标题为「Windows PowerShell 5.1」的空白终端窗口。
//
// 本程序是 GUI 子系统（/target:winexe），自身永远不创建控制台；它用
// CreateNoWindow=true（即 CREATE_NO_WINDOW）拉起 powershell 守护脚本，
// 控制台窗口从诞生那一刻就不存在，Windows Terminal 也就没有任何东西可委派。
//
// 失败一律写日志：%USERPROFILE%\.mcp-manager\launcher.log
using System;
using System.Diagnostics;
using System.IO;
using System.Text;

static class MmgDaemonLauncher
{
    const string LogName = "launcher.log";

    static string LogDir()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".mcp-manager");
    }

    static void Log(string message)
    {
        try
        {
            string dir = LogDir();
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, LogName);
            try
            {
                FileInfo fi = new FileInfo(file);
                if (fi.Exists && fi.Length > 512 * 1024)
                    File.Move(file, file + ".1");
            }
            catch { }
            string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + message + Environment.NewLine;
            File.AppendAllText(file, line, new UTF8Encoding(true));
        }
        catch { }
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            string exeDir = Path.GetDirectoryName(typeof(MmgDaemonLauncher).Assembly.Location);
            string script = null;
            string[] passthrough = args;

            // 允许显式指定脚本：MMG守护.exe --script "D:\path\mmg-daemon.ps1" [其它参数...]
            if (args.Length >= 2 && string.Equals(args[0], "--script", StringComparison.OrdinalIgnoreCase))
            {
                script = args[1];
                passthrough = new string[args.Length - 2];
                Array.Copy(args, 2, passthrough, 0, passthrough.Length);
            }

            if (string.IsNullOrEmpty(script))
            {
                // 绿色版：MMG守护.exe 与 MMG控制台.exe 同级，脚本在 deploy\windows 下；
                // 仓库里直接跑时，本 exe 也可能就放在 deploy\windows 里。
                string[] candidates = new string[]
                {
                    Path.Combine(exeDir, @"deploy\windows\mmg-daemon.ps1"),
                    Path.Combine(exeDir, "mmg-daemon.ps1"),
                    Path.Combine(exeDir, @"..\deploy\windows\mmg-daemon.ps1")
                };
                foreach (string c in candidates)
                {
                    if (File.Exists(c)) { script = Path.GetFullPath(c); break; }
                }
            }

            if (string.IsNullOrEmpty(script) || !File.Exists(script))
            {
                Log("找不到 mmg-daemon.ps1（exe 目录=" + exeDir + "），自启放弃。请确认绿色版目录结构完整。");
                return 2;
            }

            string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                                     @"WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(ps)) ps = "powershell.exe";

            string quoted = "\"" + script + "\"";
            StringBuilder sb = new StringBuilder();
            sb.Append("-NoProfile -ExecutionPolicy Bypass -File ");
            sb.Append(quoted);
            foreach (string a in passthrough)
            {
                sb.Append(' ');
                sb.Append(a.IndexOf(' ') >= 0 ? "\"" + a + "\"" : a);
            }

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = ps;
            psi.Arguments = sb.ToString();
            psi.UseShellExecute = false;      // 关键：不走 ShellExecute，才能真正传 CREATE_NO_WINDOW
            psi.CreateNoWindow = true;        // 关键：控制台窗口从创建起就不存在
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            psi.WorkingDirectory = Path.GetDirectoryName(script);

            Process p = Process.Start(psi);
            Log("已拉起守护 pid=" + (p != null ? p.Id.ToString() : "?") + " 脚本=" + script
                + (passthrough.Length > 0 ? " 参数=" + string.Join(" ", passthrough) : ""));
            return 0;
        }
        catch (Exception ex)
        {
            Log("启动守护失败: " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
    }
}