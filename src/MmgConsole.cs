using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

public static class MmgConsole
{
    static string consoleDir;    // 控制台自身所在目录（mmg-console）
    static string projectDir;    // 上游 MMG 仓库目录（由 mmg-console.ini 的 REPO_DIR 指定）
    static string envFile;
    static string stateFile;
    static string stopFlagPath;
    static string mmgPath;
    static string homeDir;
    static string dataDir;
    static string dataDirNote;   // data 目录被校正时的提示语
    static string protectedDirNote; // 控制台位于受保护目录时的提示
    static string consoleLogDir;
    static string gitExe;
    static string uvExe;
    static string currentVersion = "";
    static List<string> envProblems = new List<string>();
    static DateTime envCheckedAt = DateTime.MinValue;
    const string ConsoleVersion = "1.0.16";
    const string UpstreamOrigin = "https://github.com/eraycc/mcp-manager-gateway.git";
    static string host = "127.0.0.1";
    static string port = "8765";
    static string publicUrl = "http://127.0.0.1:8765";
    static Dictionary<string, string> cfg = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    static readonly object logLock = new object();
    static StreamWriter consoleLog;
    static readonly object diagLock = new object();
    static string diagLogPath;        // 控制台自身的全链路诊断日志（按天）
    static bool diagBannerDone;

    public static int Main(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        try
        {
            return RunMain(args);
        }
        catch (Exception ex)
        {
            Diag("FATAL", "主控", "未捕获异常: " + ex.GetType().Name + ": " + ex.Message);
            Diag("FATAL", "主控", "堆栈: " + ex.StackTrace);
            Console.WriteLine();
            Console.WriteLine("  控制台发生未预期的错误：" + ex.Message);
            Console.WriteLine("  详细堆栈已写入诊断日志: " + (diagLogPath ?? "(不可用)"));
            Console.WriteLine("  按回车退出...");
            try { Console.ReadLine(); } catch { }
            return 99;
        }
    }

    static int RunMain(string[] args)
    {
        Init();
        Diag("INFO", "主控", "控制台 v" + ConsoleVersion + " 启动，参数: " + (args.Length == 0 ? "(菜单模式)" : string.Join(" ", args)));
        Diag("INFO", "主控", "程序目录=" + consoleDir + "  仓库目录=" + projectDir + "  数据目录=" + dataDir);
        Diag("INFO", "主控", "mmg=" + mmgPath + "  uv=" + (uvExe ?? "(未找到)") + "  git=" + gitExe);
        Diag("INFO", "主控", "监听配置 " + host + ":" + port + "  服务端版本=" + currentVersion);
        if (dataDirNote != null) Diag("WARN", "配置", dataDirNote);
        if (protectedDirNote != null) Diag("WARN", "配置", protectedDirNote);
        try { if (HasRepo()) ApplyOverlay(); } catch { }
        MigrateAutostartCommand();
        string mode = args.Length > 0 ? args[0].TrimStart('-', '/').ToLowerInvariant() : "";
        if (mode == "version") { Console.WriteLine(ConsoleVersion); return 0; }
        if (mode == "netcheck") { NetCheck(); return 0; }
        if (mode == "log") { ShowDiagLog(); return 0; }
        if (mode == "status") { ShowHeader(); PrintStatus(); Console.WriteLine(); Console.WriteLine("按回车退出..."); Console.ReadLine(); return 0; }
        if (mode == "start") { return StartService() ? 0 : 1; }
        if (mode == "stop") { return StopService() ? 0 : 1; }
        if (mode == "restart") { return RestartService() ? 0 : 1; }
        if (mode == "check") { Console.WriteLine(); ShowHeader(); PrintStatus(); Console.WriteLine(); return CheckUpdates() ? 0 : 1; }
        if (mode == "upgrade") { Console.WriteLine(); ShowHeader(); return Upgrade() ? 0 : 1; }
        if (mode == "install-upstream") { return InstallUpstreamSource(false) ? 0 : 1; }
        if (mode == "autostart")
        {
            string arg = args.Length > 1 ? args[1].TrimStart('-', '/').ToLowerInvariant() : "";
            ShowHeader();
            PrintStatus();
            Console.WriteLine();
            bool ok = true;
            if (arg == "on" || arg == "enable" || arg == "1") ok = EnableAutostart();
            else if (arg == "off" || arg == "disable" || arg == "0") ok = DisableAutostart();
            else
            {
                Console.WriteLine("  当前自启: " + AutostartText());
                Console.WriteLine("  用法: MMG控制台.exe /autostart on|off");
            }
            return ok ? 0 : 1;
        }
        return Menu();
    }

    static void Init()
    {
        consoleDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        projectDir = ResolveProjectDir(consoleDir);
        envFile = Path.Combine(consoleDir, ".env");
        stateFile = Path.Combine(consoleDir, ".mmg-instance.json");
        stopFlagPath = Path.Combine(consoleDir, ".mmg-user-stop");
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        mmgPath = Path.Combine(profile, ".local\\bin\\mmg.exe");
        string altMmg = SearchPath("mmg.exe");
        if (!File.Exists(mmgPath) && altMmg != null) mmgPath = altMmg;
        homeDir = Path.Combine(profile, ".mcp-manager");
        gitExe = FindGit();
        uvExe = FindUv();
        LoadEnv();
        dataDir = cfg.ContainsKey("DATA_DIR") && cfg["DATA_DIR"].Length > 0
            ? cfg["DATA_DIR"].Replace('/', '\\').TrimEnd('\\')
            : Path.Combine(projectDir, "data");
        // 同一个仓库会在不同机器上挂成不同盘符（FIRELIGHT 是 E:，XY-S 是 Z:），
        // 配置里的绝对路径可能指向本机不存在的盘 → 直接用会让 mmg 启动即退出，
        // 控制台日志也写不进去。这里做一次存在性校正。
        string root = null;
        try { root = Path.GetPathRoot(dataDir); } catch { }
        if (!string.IsNullOrEmpty(root) && !Directory.Exists(root))
        {
            dataDirNote = "配置的 DATA_DIR 指向本机不存在的盘 " + root + "，已改用程序目录下的 data";
            dataDir = Path.Combine(projectDir, "data");
        }
        if (dataDirNote == null)
        {
            // SQLite 在 SMB/共享盘上会报 disk I/O error，提前提示
            try
            {
                DriveInfo di = new DriveInfo(root);
                if (di.DriveType == DriveType.Network)
                    dataDirNote = "data 目录在网络盘（" + root + "）上，SQLite 不支持网络盘，服务可能启动失败；建议把 DATA_DIR 指到本机硬盘";
            }
            catch { }
        }
        consoleLogDir = Path.Combine(dataDir, "logs", "console");
        // Program Files 受目录写保护：在此解压会导致 D 键拉源码/写数据被虚拟化或拒绝，提前提示
        string lower = consoleDir.ToLowerInvariant();
        if (lower.IndexOf("\\program files", StringComparison.Ordinal) >= 0 || lower.IndexOf("\\program files (x86)", StringComparison.Ordinal) >= 0)
            protectedDirNote = "当前位于 Program Files 受保护目录，安装/写数据可能被拒；建议解压到 D:\\MMG-Console 或桌面后再运行。";
        // 启动时就把 mmg 找全：ReadCurrentVersion() 早于任何菜单，
        // 只认 ~\.local\bin 与 PATH 会把 venv 安装方式显示成"版本 (未知)"。
        // 不能写成 if (!File.Exists(mmgPath))：升级后 ~\.local\bin\mmg.exe 才出现/更新，
        // 只判断"文件在不在"会一直抱着旧的 venv 1.6.9 路径不放（v1.0.11 的版本显示 bug）。
        MmgOk();
        currentVersion = ReadCurrentVersion();
    }

    // 解耦版（v1.0.7）：控制台独立放在 mmg-console 目录，上游 MMG 仓库的位置写在同目录
    // mmg-console.ini 的 REPO_DIR；兼容旧布局（exe 在仓库根目录、没有 ini）时就用 exe 所在目录。
    static string ResolveProjectDir(string baseDir)
    {
        try
        {
            string ini = Path.Combine(baseDir, "mmg-console.ini");
            if (File.Exists(ini))
            {
                foreach (string raw in File.ReadAllLines(ini, Encoding.UTF8))
                {
                    string line = raw.TrimStart('\uFEFF').Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int idx = line.IndexOf('=');
                    if (idx <= 0) continue;
                    if (!string.Equals(line.Substring(0, idx).Trim(), "REPO_DIR", StringComparison.OrdinalIgnoreCase)) continue;
                    string dir = line.Substring(idx + 1).Trim().Trim('"');
                    if (dir.Length > 0)
                    {
                        // 绿色版用相对路径（如 ..\mcp-manager-gateway），相对控制台目录解析。
                        // 注意：目录此时可能还不存在（按 D 下载源码正是要创建它），不能要求 Exists 才返回，
                        // 否则会错误回退成控制台目录本身，导致 git clone 把源码往 exe 目录里塞。
                        if (!Path.IsPathRooted(dir)) dir = Path.GetFullPath(Path.Combine(baseDir, dir));
                        return dir.TrimEnd('\\');
                    }
                }
            }
        }
        catch { }
        return baseDir;
    }

    static string FindGit()
    {
        string[] fixedPaths = new string[]
        {
            @"C:\Program Files\Git\cmd\git.exe",
            @"C:\Program Files (x86)\Git\cmd\git.exe",
            @"E:\Program Files (x86)\Git\cmd\git.exe",
            @"E:\Program Files\Git\cmd\git.exe"
        };
        foreach (string p in fixedPaths) if (File.Exists(p)) return p;
        string fromPath = SearchPath("git.exe");
        return fromPath != null ? fromPath : "git";
    }

    static string FindUv()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] fixedPaths = new string[]
        {
            @"E:\AI\AiPyPro\resources\app.asar.unpacked\resources\bin\uv.exe",
            Path.Combine(profile, ".local\\bin\\uv.exe"),
            Path.Combine(profile, ".cargo\\bin\\uv.exe")
        };
        foreach (string p in fixedPaths) if (File.Exists(p)) return p;
        string fromPath = SearchPath("uv.exe");
        return fromPath != null ? fromPath : "uv";
    }

    static string SearchPath(string fileName)
    {
        try
        {
            string[] dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';');
            foreach (string d in dirs)
            {
                if (d.Trim().Length == 0) continue;
                string candidate = Path.Combine(d.Trim(), fileName);
                if (File.Exists(candidate)) return candidate;
            }
        }
        catch { }
        return null;
    }

    static Dictionary<string, string> mmgVersionCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // 某个 mmg.exe 报告的版本号（带进程内缓存，重装后由 ReinstallTool 清空）
    static string ProbeMmgVersion(string exe)
    {
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return null;
        string cached;
        if (mmgVersionCache.TryGetValue(exe, out cached)) return cached;
        int code = -1;
        string outp = Run(exe, new string[] { "--version" }, null, out code, 20000);
        if (code == 0 && outp != null)
        {
            Match m = Regex.Match(outp, @"(\d+\.\d+\.\d+)");
            if (m.Success) { mmgVersionCache[exe] = m.Groups[1].Value; return m.Groups[1].Value; }
        }
        return null;
    }

    static string ReadCurrentVersion()
    {
        MmgOk();
        string probed = ProbeMmgVersion(mmgPath);
        if (probed != null) return probed;
        try
        {
            string pyproject = Path.Combine(projectDir, "pyproject.toml");
            if (File.Exists(pyproject))
            {
                foreach (string line in File.ReadAllLines(pyproject, Encoding.UTF8))
                {
                    Match m = Regex.Match(line.Trim(), "^version\\s*=\\s*[\"'](\\d+\\.\\d+\\.\\d+)");
                    if (m.Success) return m.Groups[1].Value;
                }
            }
        }
        catch { }
        return "(未知)";
    }

    static bool IsQuoted(string value)
    {
        if (value == null || value.Length < 2) return false;
        char first = value[0];
        char last = value[value.Length - 1];
        return (first == '"' && last == '"') || (first == '\'' && last == '\'');
    }

    static void LoadEnv()
    {
        if (!File.Exists(envFile)) return;
        foreach (string raw in File.ReadAllLines(envFile, Encoding.UTF8))
        {
            string line = raw.TrimStart('\uFEFF').Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            int idx = line.IndexOf('=');
            if (idx <= 0) continue;
            string key = line.Substring(0, idx).Trim();
            string val = line.Substring(idx + 1).Trim();
            if (IsQuoted(val)) val = val.Substring(1, val.Length - 2);
            cfg[key] = val;
        }
        if (cfg.ContainsKey("HOST") && cfg["HOST"].Length > 0) host = cfg["HOST"];
        if (cfg.ContainsKey("PORT") && cfg["PORT"].Length > 0) port = cfg["PORT"];
        if (cfg.ContainsKey("PUBLIC_URL") && cfg["PUBLIC_URL"].Length > 0) publicUrl = cfg["PUBLIC_URL"];
        else publicUrl = "http://" + host + ":" + port;
    }

    static int Menu()
    {
        while (true)
        {
            ShowHeader();
            PrintStatus();
            Console.WriteLine();
            ColorLine("  [1] 启动 / 重启服务", MenuColor);
            ColorLine("  [2] 停止服务", MenuColor);
            ColorLine("  [3] 检查新版本（含更新说明，可直接升级）", MenuColor);
            ColorLine("  [4] 升级到最新版本", MenuColor);
            ColorLine("  [5] 自启设置（开 / 关）", MenuColor);
            ColorLine("  [6] 环境检测与准备（uv / Python 3.13 / mmg）", MenuColor);
            ColorLine("  [7] 查看诊断日志（排查问题用）", MenuColor);
            ColorLine("  [R] 刷新状态", MenuColor);
            ColorLine("  [0] 退出", MenuColor);
            Console.WriteLine();
            ColorWrite("  请选择: ", MenuColor);
            string input = Console.ReadLine();
            if (input == null) { Diag("INFO", "菜单", "输入流结束，退出"); return 0; }
            input = input.Trim();
            if (input.Length > 0) Diag("INFO", "菜单", "用户选择 [" + input + "]");
            if (input == "0" || input.Equals("q", StringComparison.OrdinalIgnoreCase)) { DiagSep("控制台退出"); return 0; }
            if (input == "1") StartOrRestartService();
            else if (input == "2") StopService();
            else if (input == "3") { Console.WriteLine(); CheckUpdates(); }
            else if (input == "4") Upgrade();
            else if (input == "5") { Console.WriteLine(); AutostartMenu(); }
            else if (input == "6") { Console.WriteLine(); EnvMenu(); }
            else if (input == "7") ShowDiagLog();
            else if (input.Equals("d", StringComparison.OrdinalIgnoreCase)) InstallUpstreamSource(true);
            else if (input.Equals("r", StringComparison.OrdinalIgnoreCase) || input.Length == 0) continue;
            else { Console.WriteLine(); Console.WriteLine("  只能输入 1、2、3、4、5、6、7、D、R 或 0。"); Thread.Sleep(800); }
        }
    }

    static void ShowHeader()
    {
        Console.WriteLine();
        Console.WriteLine("==================================================");
        Console.WriteLine("   MCP Manager Gateway 控制台  v" + ConsoleVersion + "  绿色版");
        Console.WriteLine("   地址: " + publicUrl);
        Console.WriteLine("   数据: " + dataDir);
        Console.WriteLine("==================================================");
    }

    static void PrintStatus()
    {
        int[] pids = ListenerPids();
        bool running = pids.Length > 0 || IsPortOpen();
        if (running)
        {
            bool healthy = HealthOk();
            string health = healthy ? "健康" : "端口通但 /healthz 未通过";
            ColorLine("   状态: 运行中  (监听 PID " + Join(pids) + ", " + health + ")",
                      healthy ? OkColor : WarnColor);
            try { Console.Title = "MCP Manager Gateway 控制台 - 运行中"; } catch { }
        }
        else
        {
            ColorLine("   状态: 已停止", StoppedColor);
            try { Console.Title = "MCP Manager Gateway 控制台 - 已停止"; } catch { }
        }
        Console.WriteLine("   版本: " + currentVersion);
        int daemon = ReadDaemonPid();
        if (daemon > 0) Console.WriteLine("   守护: PID " + daemon + (ProcessExists(daemon) ? "（存活）" : "（已失效，残留记录）"));
        // 自启要看两层：Run 键（是否注册）+ StartupApproved（是否被系统/安全软件禁用）。
        // 只看 Run 键会把"注册了但被禁用"误报成"已开启"，用户以为会自启，登录后其实一动不动。
        switch (AutostartState())
        {
            case 2:
                ColorLine("   自启: 已开启（登录时自动启动）", OkColor);
                break;
            case 1:
                string since = AutostartDisabledAt();
                ColorLine("   自启: 已注册但被系统/安全软件禁用，登录不会启动" +
                          (since != null ? "（禁用时间 " + since + "）" : "") + "  按 [5] 重新启用", StoppedColor);
                break;
            default:
                ColorLine("   自启: 未开启", WarnColor);
                break;
        }
        if (EnvProblems(false).Count == 0)
            ColorLine("   环境: 就绪（uv + Python 3.13 + mmg）", OkColor);
        else
            ColorLine("   环境: 未就绪 —— 缺 " + EnvProblemText() + "  （按 [6] 检测并一键安装）", StoppedColor);
        if (!HasRepo()) ColorLine("   上游源码: 未安装 —— 按 D 下载/安装 mcp-manager-gateway 源码（首次使用）", WarnColor);
        else ColorLine("   上游源码: 已安装（" + projectDir + "）", OkColor);
        if (dataDirNote != null) ColorLine("   提示: " + dataDirNote, WarnColor);
        if (protectedDirNote != null) ColorLine("   提示: " + protectedDirNote, WarnColor);
        MmgOk();
        if (mmgBrokenNote != null) ColorLine("   提示: " + mmgBrokenNote, WarnColor);
    }

    // ---------- 配色 ----------

    const ConsoleColor MenuColor = ConsoleColor.Yellow;     // 菜单项
    const ConsoleColor OkColor = ConsoleColor.Green;        // 运行中且健康
    const ConsoleColor StoppedColor = ConsoleColor.Red;      // 已停止
    const ConsoleColor WarnColor = ConsoleColor.Yellow;      // 运行但不健康

    // 输出重定向（管道/日志）时设置前景色会抛异常，这里统一兜底成纯文本
    static void ColorWrite(string text, ConsoleColor color)
    {
        try
        {
            ConsoleColor old = Console.ForegroundColor;
            Console.ForegroundColor = color;
            Console.Write(text);
            Console.ForegroundColor = old;
        }
        catch { Console.Write(text); }
    }

    static void ColorLine(string text, ConsoleColor color)
    {
        try
        {
            ConsoleColor old = Console.ForegroundColor;
            Console.ForegroundColor = color;
            Console.WriteLine(text);
            Console.ForegroundColor = old;
        }
        catch { Console.WriteLine(text); }
    }

    static string Join(int[] arr)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < arr.Length; i++) { if (i > 0) sb.Append(", "); sb.Append(arr[i]); }
        return sb.Length == 0 ? "?" : sb.ToString();
    }

    static bool AutostartEnabled()
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Run"))
            {
                if (key == null) return false;
                object v = key.GetValue("mmg-gateway");
                return v != null && v.ToString().Length > 0;
            }
        }
        catch { return false; }
    }

    const string AutostartKeyPath = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
    const string AutostartApprovedPath = "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\StartupApproved\\Run";
    const string AutostartValueName = "mmg-gateway";

    // 自启三态：0=未注册  1=已注册但被禁用  2=正常启用
    static int AutostartState()
    {
        bool registered = false;
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutostartKeyPath))
            {
                if (key != null)
                {
                    object v = key.GetValue(AutostartValueName);
                    registered = v != null && v.ToString().Length > 0;
                }
            }
        }
        catch { }
        if (!registered) return 0;

        // 任务管理器/360 的"禁用启动项"不改 Run 键，而是在 StartupApproved 里写首字节 03
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutostartApprovedPath))
            {
                if (key == null) return 2;
                byte[] b = key.GetValue(AutostartValueName) as byte[];
                if (b == null || b.Length < 1) return 2;
                return b[0] == 0x03 ? 1 : 2;
            }
        }
        catch { return 2; }
    }

    // 被禁用时 StartupApproved 里存有禁用时刻（第 4 字节起的 8 字节 FILETIME），解码出来便于对账
    static string AutostartDisabledAt()
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutostartApprovedPath))
            {
                if (key == null) return null;
                byte[] b = key.GetValue(AutostartValueName) as byte[];
                if (b == null || b.Length < 12 || b[0] != 0x03) return null;
                long ft = BitConverter.ToInt64(b, 4);
                if (ft <= 0) return null;
                return DateTime.FromFileTime(ft).ToString("yyyy-MM-dd HH:mm");
            }
        }
        catch { return null; }
    }

    // 把"已禁用"标记改回启用（首字节 02）
    static void ClearAutostartDisabled()
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(AutostartApprovedPath))
            {
                if (key == null) return;
                byte[] enabled = new byte[12];
                enabled[0] = 0x02;
                key.SetValue(AutostartValueName, enabled, RegistryValueKind.Binary);
            }
        }
        catch { }
    }

    static string AutostartText()
    {
        switch (AutostartState())
        {
            case 2: return "已开启（登录时自动启动）";
            case 1:
                string since = AutostartDisabledAt();
                return "已注册但被系统/安全软件禁用" + (since != null ? "（禁用时间 " + since + "）" : "");
            default: return "未开启";
        }
    }

    // 自启项指向守护脚本：登录后由 mmg-daemon.ps1 拉起 mmg serve 并看护
    static string DaemonScript()
    {
        return FindConsoleFile("mmg-daemon.ps1");
    }

    // 无窗口启动器（GUI 子系统）。自启必须走它，否则 Win11 会把控制台委派给 Windows 终端，
    // -WindowStyle Hidden 失效，登录后弹一个空白的「Windows PowerShell 5.1」窗口。
    static string DaemonLauncher()
    {
        return FindConsoleFile("MMG守护.exe");
    }

    // 控制台自己的文件：解耦布局在控制台目录（mmg-console），绿色版在 deploy\windows；都没有时回退到控制台目录。
    static string FindConsoleFile(string name)
    {
        string a = Path.Combine(consoleDir, name);
        if (File.Exists(a)) return a;
        string b = Path.Combine(consoleDir, "deploy\\windows\\" + name);
        if (File.Exists(b)) return b;
        return a;
    }

    static string AutostartCommand()
    {
        string launcher = DaemonLauncher();
        if (File.Exists(launcher)) return "\"" + launcher + "\"";
        // 极少数情况（只拷了 exe 没拷启动器）退回旧写法，并明确告知会弹窗
        string script = DaemonScript();
        string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                                 "WindowsPowerShell\\v1.0\\powershell.exe");
        if (!File.Exists(ps)) ps = "powershell.exe";
        return "\"" + ps + "\" -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\"";
    }

    // 旧版本把 powershell 命令直接写进 Run 键，登录后必弹控制台窗口。
    // 启动时若发现是旧写法而启动器已就位，就地换成新写法（不动 StartupApproved 的启用状态）。
    static void MigrateAutostartCommand()
    {
        try
        {
            if (AutostartState() == 0) return;
            string launcher = DaemonLauncher();
            if (!File.Exists(launcher)) return;
            string current = null;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutostartKeyPath))
            {
                if (key != null) current = key.GetValue(AutostartValueName) as string;
            }
            if (string.IsNullOrEmpty(current)) return;
            if (string.Equals(current.Trim(), AutostartCommand(), StringComparison.OrdinalIgnoreCase)) return;
            if (current.IndexOf("MMG守护.exe", StringComparison.OrdinalIgnoreCase) < 0
                && current.IndexOf("mmg-daemon.ps1", StringComparison.OrdinalIgnoreCase) < 0
                && current.IndexOf("powershell", StringComparison.OrdinalIgnoreCase) < 0) return;
            string cmd = AutostartCommand();
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(AutostartKeyPath))
            {
                if (key == null) return;
                key.SetValue(AutostartValueName, cmd, RegistryValueKind.String);
            }
            ClearAutostartDisabled();
            Diag("INFO", "自启", "已把旧的自启项（powershell 直启，登录会弹窗）迁移为无窗口启动器: " + cmd);
        }
        catch (Exception ex)
        {
            Diag("WARN", "自启", "迁移自启项失败: " + ex.Message);
        }
    }

    static void AutostartMenu()
    {
        while (true)
        {
            int state = AutostartState();
            Console.Write("  当前自启: ");
            if (state == 2) ColorLine(AutostartText(), OkColor);
            else if (state == 1) ColorLine(AutostartText(), StoppedColor);
            else ColorLine(AutostartText(), WarnColor);
            Console.WriteLine();
            Console.WriteLine("  [1] 开启自启");
            Console.WriteLine("  [2] 关闭自启");
            Console.WriteLine("  [0] 返回");
            Console.WriteLine();
            Console.Write("  请选择: ");
            string input = (Console.ReadLine() ?? "").Trim();
            if (input == "1") { EnableAutostart(); Console.WriteLine(); Console.WriteLine("  按回车继续..."); Console.ReadLine(); return; }
            if (input == "2") { DisableAutostart(); Console.WriteLine(); Console.WriteLine("  按回车继续..."); Console.ReadLine(); return; }
            if (input == "0" || input.Length == 0) return;
            Console.WriteLine("  只能输入 1、2 或 0。");
            Thread.Sleep(800);
            Console.WriteLine();
        }
    }

    static bool EnableAutostart()
    {
        string script = DaemonScript();
        if (!File.Exists(script))
        {
            Console.WriteLine("  找不到守护脚本，无法设置自启: " + script);
            return false;
        }
        if (!File.Exists(DaemonLauncher()))
        {
            Console.WriteLine("  缺少无窗口启动器: " + DaemonLauncher());
            Console.WriteLine("  没有它也能自启，但登录后会弹一个 PowerShell 窗口。请重新解压完整的绿色版，");
            Console.WriteLine("  或把 MMG守护.exe 放到控制台同目录后重试。");

            Diag("WARN", "自启", "缺少 MMG守护.exe，自启将退回 powershell 直启（登录会弹窗）");
        }
        string cmd = AutostartCommand();
        try
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(AutostartKeyPath))
            {
                if (key == null) { Console.WriteLine("  无法打开注册表 Run 键。"); return false; }
                key.SetValue(AutostartValueName, cmd, RegistryValueKind.String);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("  写入注册表失败: " + ex.Message);
            return false;
        }

        // 关键：光写 Run 键不够。若该项曾被杀毒/优化软件禁用，StartupApproved 里留着 03，
        // 登录时系统仍会跳过它 —— 必须同时把这个标记改回启用。
        ClearAutostartDisabled();

        int state = AutostartState();
        if (state == 0)
        {
            Console.WriteLine("  写入后回读失败：多半是 360 等安全软件拦截了开机启动项。");
            Console.WriteLine("  请把本程序加入 360 信任后再试。");
            Diag("ERROR", "自启", "写入 Run 键后回读为空，疑似被安全软件拦截");
            return false;
        }
        if (state == 1)
        {
            Console.WriteLine("  自启项已注册，但仍被系统/安全软件标记为禁用（StartupApproved 里为 03）。");
            Console.WriteLine("  请到 任务管理器 → 启动应用，或 360 → 开机加速 里把 mmg-gateway 设为允许。");
            Diag("ERROR", "自启", "StartupApproved 仍为禁用，清标记失败（可能被安全软件保护）");
            return false;
        }
        Console.WriteLine("  已开启自启（HKCU\\...\\Run\\" + AutostartValueName + "，并已清掉系统禁用标记）");
        Console.WriteLine("    " + cmd);
        Diag("INFO", "自启", "已开启并清除 StartupApproved 禁用标记: " + cmd);
        Console.WriteLine();
        Console.WriteLine("  说明：下次登录 Windows 时由守护脚本拉起服务，崩溃后自动重拉。");
        Console.WriteLine("  当前服务若是控制台手动启动的，两者不会冲突（守护发现端口已占用会等待）。");
        return true;
    }

    static bool DisableAutostart()
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutostartKeyPath, true))
            {
                if (key != null) key.DeleteValue(AutostartValueName, false);
            }
            // 一并清掉 StartupApproved 里的残留标记，否则下次开启时要多绕一道
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutostartApprovedPath, true))
            {
                if (key != null) key.DeleteValue(AutostartValueName, false);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("  删除注册表项失败: " + ex.Message);
            return false;
        }
        if (AutostartState() != 0)
        {
            Console.WriteLine("  删除后回读仍存在，可能被安全软件保护，请手动在注册表删除。");
            Diag("ERROR", "自启", "删除后回读仍存在");
            return false;
        }
        Console.WriteLine("  已关闭自启（下次登录不再自动启动）。");
        Diag("INFO", "自启", "已关闭");
        Console.WriteLine("  注意：正在运行的守护进程不会因此停止，需要停服请用 [2]。");
        return true;
    }

    // ---------- 运行环境检测与准备 ----------

    // 有 .git 说明是从源码仓库跑的（升级走 git tag）；否则是绿色版（升级走 PyPI）
    static bool HasRepo()
    {
        return Directory.Exists(Path.Combine(projectDir, ".git"));
    }

    static bool GitAvailable()
    {
        return gitExe != null && File.Exists(gitExe);
    }

    static string upstreamApiBody;

    static string UpstreamApiBody()
    {
        if (upstreamApiBody == null)
            upstreamApiBody = HttpGetText("https://api.github.com/repos/eraycc/mcp-manager-gateway/releases/latest");
        return upstreamApiBody;
    }

    static string LatestUpstreamVersion()
    {
        string body = UpstreamApiBody();
        if (body != null)
        {
            Match am = Regex.Match(body, "\"tag_name\"\\s*:\\s*\"v?(\\d+\\.\\d+\\.\\d+)");
            if (am.Success) return am.Groups[1].Value;
        }

        BuildProxyCandidates();
        foreach (string[] cand in proxyCandidates)
        {
            List<string> args = new List<string>();
            args.Add("-c"); args.Add("http.lowSpeedLimit=1000");
            args.Add("-c"); args.Add("http.lowSpeedTime=15");
            if (cand[1].Length == 0) { args.Add("-c"); args.Add("http.proxy="); }
            else { args.Add("-c"); args.Add("http.proxy=" + cand[1]); }
            args.Add("ls-remote"); args.Add("--tags"); args.Add(UpstreamOrigin);
            int code = -1;
            string output = Run(gitExe, args.ToArray(), null, out code, 60000);
            if (output == null || code != 0) continue;
            string best = null;
            foreach (string line in output.Split('\n'))
            {
                if (line.IndexOf("refs/tags/", StringComparison.Ordinal) < 0) continue;
                if (line.IndexOf("^{}", StringComparison.Ordinal) >= 0) continue;
                Match m = Regex.Match(line, "refs/tags/v(\\d+\\.\\d+\\.\\d+)");
                if (!m.Success) continue;
                string v = m.Groups[1].Value;
                if (best == null || CompareVersion(v, best) > 0) best = v;
            }
            if (best != null) return best;
        }
        return LatestFromPyPI();
    }

    // 首次使用：把上游最新版源码下载/克隆到 projectDir，之后即可按 git 标签快进升级。
    static bool InstallUpstreamSource(bool ask)
    {
        if (HasRepo())
        {
            Console.WriteLine("  上游源码已存在: " + projectDir);
            return true;
        }
        if (Directory.Exists(projectDir) && File.Exists(Path.Combine(projectDir, "pyproject.toml")))
        {
            Console.WriteLine("  目录已存在但不是 git 仓库，为避免覆盖请先人工备份/清空: " + projectDir);
            Diag("ERROR", "上游源码", "目标目录已有非 git 源码，拒绝覆盖: " + projectDir);
            return false;
        }

        Console.WriteLine("  正在查询上游最新版本 ...");
        string latest = LatestUpstreamVersion();
        if (latest == null)
        {
            Console.WriteLine("  取不到上游版本号（GitHub API / git ls-remote / PyPI 均失败）。");
            Diag("ERROR", "上游源码", "未取到最新版本");
            return false;
        }
        Console.WriteLine("  最新上游版本: v" + latest);
        Console.WriteLine("  安装目录: " + projectDir);
        if (ask)
        {
            Console.Write("  确认下载并安装该版本源码？(y/N): ");
            string ans = (Console.ReadLine() ?? "").Trim().ToLowerInvariant();
            if (ans != "y" && ans != "yes") { Console.WriteLine("  已取消。"); return true; }
        }

        try { Directory.CreateDirectory(projectDir); }
        catch (Exception ex) { Console.WriteLine("  无法创建目录: " + ex.Message); Diag("ERROR", "上游源码", "建目录失败: " + ex.Message); return false; }

        bool ready = false;
        if (GitAvailable()) ready = GitCloneUpstream(latest);
        else Console.WriteLine("  未检测到 git.exe，改走压缩包下载（后续 git 快进升级仍建议安装 Git）。");
        if (!ready) ready = DownloadTarballUpstream(latest);

        if (!ready || !File.Exists(Path.Combine(projectDir, "pyproject.toml")))
        {
            Console.WriteLine("  上游源码准备失败，请检查网络/目录权限后重试。");
            Diag("ERROR", "上游源码", "源码目录缺少 pyproject.toml 或下载失败");
            return false;
        }

        Diag("INFO", "上游源码", "源码已就绪: " + projectDir);
        if (!ReinstallTool())
        {
            Console.WriteLine("  源码已下载，但服务端 editable 安装失败；可在 [6] 环境检测后重试。");
            return false;
        }
        ApplyOverlay();
        currentVersion = ReadCurrentVersion();
        MmgOk();
        ColorLine("  上游源码 v" + latest + " 已安装到 " + projectDir, OkColor);
        return true;
    }

    static bool GitCloneUpstream(string latest)
    {
        BuildProxyCandidates();
        // 先克隆到 %TEMP% 临时目录：projectDir 此时可能已被 data 日志占用而“非空”，
        // 直接克隆会被 git 拒绝；且临时目录与目标常跨卷，迁入时走跨卷安全复制。
        string cloneTmp = Path.Combine(Path.GetTempPath(), "mmg-clone-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        foreach (string[] cand in proxyCandidates)
        {
            List<string> args = new List<string>();
            args.Add("-c"); args.Add("http.lowSpeedLimit=1000");
            args.Add("-c"); args.Add("http.lowSpeedTime=15");
            if (cand[1].Length == 0) { args.Add("-c"); args.Add("http.proxy="); }
            else { args.Add("-c"); args.Add("http.proxy=" + cand[1]); }
            args.Add("clone"); args.Add("--branch"); args.Add("v" + latest); args.Add("--single-branch");
            args.Add(UpstreamOrigin); args.Add(cloneTmp);
            int code = -1;
            string outp = Run(gitExe, args.ToArray(), null, out code, 600000);
            if (code == 0 && Directory.Exists(Path.Combine(cloneTmp, ".git")))
            {
                ResetProjectDir();
                Directory.CreateDirectory(projectDir);
                foreach (string entry in Directory.GetFileSystemEntries(cloneTmp))
                    MoveEntrySafe(entry, Path.Combine(projectDir, Path.GetFileName(entry)));
                Run(gitExe, new string[] { "checkout", "-B", "master", "v" + latest }, projectDir, out code, 60000);
                Run(gitExe, new string[] { "remote", "set-head", "origin", "-a" }, projectDir, out code, 30000);
                try { if (Directory.Exists(cloneTmp)) Directory.Delete(cloneTmp, true); } catch { }
                return true;
            }
            string gerr = Truncate(Tail(outp, 6), 300);
            Diag("WARN", "上游源码", "git clone 尝试失败: " + gerr);
            Console.WriteLine("  × git clone 失败: " + gerr);
            Console.WriteLine("  建议: " + ClassifyDownloadAdvice(gerr));
            try { if (Directory.Exists(cloneTmp)) Directory.Delete(cloneTmp, true); } catch { }
            CleanEmptyProjectDir();
        }
        return false;
    }

    static List<string> UpstreamArchiveUrls(string latest)
    {
        List<string> urls = new List<string>();

        // 1) GitHub Release 资产：只取源码 sdist（.tar.gz），显式排除 wheel（.whl）
        string body = UpstreamApiBody();
        if (body != null)
        {
            body = body.Replace("\\/", "/");
            foreach (Match m in Regex.Matches(body, "\"browser_download_url\"\\s*:\\s*\"([^\"]+\\.tar\\.gz)\""))
                AddDistinctUrl(urls, m.Groups[1].Value);
        }

        // 2) 可预测的 GitHub Release sdist 文件名（包名用下划线，tag 用 vX.Y.Z）
        AddDistinctUrl(urls, "https://github.com/eraycc/mcp-manager-gateway/releases/download/v" + latest +
            "/mcp_manager_gateway-" + latest + ".tar.gz");

        // 3) GitHub tag 源码快照（完整仓库，含 .github 等工程文件）
        AddDistinctUrl(urls, "https://codeload.github.com/eraycc/mcp-manager-gateway/tar.gz/refs/tags/v" + latest);
        AddDistinctUrl(urls, "https://api.github.com/repos/eraycc/mcp-manager-gateway/tarball/v" + latest);

        // 4) PyPI sdist 兜底；URL 文件名后缀为 .tar.gz，不会选到 bdist_wheel
        string pypi = HttpGetText("https://pypi.org/pypi/mcp-manager-gateway/json");
        if (pypi != null)
        {
            pypi = pypi.Replace("\\/", "/");
            foreach (Match m in Regex.Matches(pypi, "\"url\"\\s*:\\s*\"(https://files\\.pythonhosted\\.org/[^\"]+\\.tar\\.gz)\""))
                if (m.Groups[1].Value.IndexOf("-" + latest + ".tar.gz", StringComparison.OrdinalIgnoreCase) >= 0)
                    AddDistinctUrl(urls, m.Groups[1].Value);
        }
        return urls;
    }

    static void AddDistinctUrl(List<string> urls, string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        url = url.Trim();
        foreach (string existing in urls)
            if (existing.Equals(url, StringComparison.OrdinalIgnoreCase)) return;
        urls.Add(url);
    }

    // Run 用 AppendLine 拼串，返回里是 CRLF；逐行 Trim 后再比较。
    // 早期写成 Regex.IsMatch(outp, "/pyproject\\.toml$", Multiline)，行尾的 \r 让 $ 永远匹配不上，
    // 结果所有候选（含正确的 sdist）都被误判成 wheel，导致"全部源码包地址均失败"。
    static bool ArchiveHasSource(string archive)
    {
        int code = -1;
        string outp = Run("tar.exe", new string[] { "-tzf", archive }, null, out code, 120000);
        if (code != 0 || outp == null)
        {
            Diag("WARN", "上游源码", "tar -tzf 失败（退出码 " + code + "）");
            return false;
        }
        int lines = 0;
        foreach (string raw in outp.Replace("\r", "").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            lines++;
            if (line.EndsWith("/pyproject.toml", StringComparison.OrdinalIgnoreCase)) return true;
            if (line.Equals("pyproject.toml", StringComparison.OrdinalIgnoreCase)) return true;
        }
        Diag("WARN", "上游源码", "压缩包内无 pyproject.toml（列出 " + lines + " 行）");
        return false;
    }

    static string ShortUrl(string url)
    {
        if (url.Length <= 110) return url;
        return url.Substring(0, 107) + "...";
    }

    // 只清源码相关条目，保留 data（PyPI 模式装过的机器里可能已有数据库与日志）
    static void ResetProjectDir()
    {
        try
        {
            if (!Directory.Exists(projectDir)) { Directory.CreateDirectory(projectDir); return; }
            foreach (string entry in Directory.GetFileSystemEntries(projectDir))
            {
                if (Path.GetFileName(entry).Equals("data", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    DeleteTree(entry);
                }
                catch (Exception ex) { Diag("WARN", "上游源码", "清理旧条目失败 " + entry + ": " + ex.Message); }
            }
        }
        catch (Exception ex) { Diag("WARN", "上游源码", "重置源码目录失败: " + ex.Message); }
    }

    static bool DownloadTarballUpstream(string latest)
    {
        List<string> urls = UpstreamArchiveUrls(latest);
        if (urls.Count == 0)
        {
            Console.WriteLine("  未解析到任何可用的上游源码包地址（GitHub Release / tag 快照 / PyPI sdist 均失败）。");
            Diag("ERROR", "上游源码", "源码包地址列表为空");
            return false;
        }

        string lastErr = null;
        for (int i = 0; i < urls.Count; i++)
        {
            string url = urls[i];
            Console.WriteLine("  尝试源码包 (" + (i + 1) + "/" + urls.Count + "): " + ShortUrl(url));
            string tar = Path.Combine(Path.GetTempPath(), "mmg-upstream-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tar.gz");
            string extract = Path.Combine(Path.GetTempPath(), "mmg-upstream-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string err;

            if (!DownloadFile(url, tar, out err))
            {
                lastErr = err;
                Console.WriteLine("  × 下载失败: " + Truncate(err, 180));
                Console.WriteLine("  建议: " + ClassifyDownloadAdvice(err));
                Diag("WARN", "上游源码", "源码包下载失败: " + ShortUrl(url) + " — " + err);
                continue;
            }
            if (!ArchiveHasSource(tar))
            {
                Console.WriteLine("  × 压缩包内未找到 pyproject.toml，疑似 wheel 或错误资产，已跳过。");
                Diag("WARN", "上游源码", "源码校验失败（无 pyproject.toml）: " + ShortUrl(url));
                try { if (File.Exists(tar)) File.Delete(tar); } catch { }
                continue;
            }

            try
            {
                Directory.CreateDirectory(extract);
                int code = -1;
                string outp = Run("tar.exe", new string[] { "-xf", tar, "-C", extract }, null, out code, 600000);
                if (code != 0)
                {
                    Console.WriteLine("  解压失败: " + Truncate(Tail(outp, 6), 300));
                    Diag("WARN", "上游源码", "tar 解压失败: " + ShortUrl(url) + " — " + Tail(outp, 12));
                    continue;
                }

                ResetProjectDir();
                string[] dirs = Directory.GetDirectories(extract);
                string srcDir = dirs.Length == 1 ? dirs[0] : extract;
                foreach (string entry in Directory.GetFileSystemEntries(srcDir))
                {
                    string dest = Path.Combine(projectDir, Path.GetFileName(entry));
                    MoveEntrySafe(entry, dest);
                }

                if (GitAvailable())
                {
                    Run(gitExe, new string[] { "init" }, projectDir, out code, 60000);
                    Run(gitExe, new string[] { "remote", "add", "origin", UpstreamOrigin }, projectDir, out code, 30000);
                    Run(gitExe, new string[] { "fetch", "--tags", "--prune", "origin" }, projectDir, out code, 180000);
                    Run(gitExe, new string[] { "fetch", "origin", "master" }, projectDir, out code, 180000);
                    Run(gitExe, new string[] { "checkout", "-B", "master", "v" + latest }, projectDir, out code, 60000);
                }

                if (File.Exists(Path.Combine(projectDir, "pyproject.toml")))
                {
                    Diag("INFO", "上游源码", "源码包已就绪: " + ShortUrl(url));
                    return true;
                }
                Console.WriteLine("  解压迁移后仍缺少 pyproject.toml，继续下一个地址。");
                CleanEmptyProjectDir();
            }
            catch (Exception ex)
            {
                Diag("WARN", "上游源码", "解压/迁移失败: " + ShortUrl(url) + " — " + ex.Message);
                Console.WriteLine("  解压/迁移失败: " + ex.Message);
                CleanEmptyProjectDir();
            }
            finally
            {
                try { if (Directory.Exists(extract)) Directory.Delete(extract, true); } catch { }
                try { if (File.Exists(tar)) File.Delete(tar); } catch { }
            }
        }
        Console.WriteLine("  所有源码包地址均失败。");
        Console.WriteLine("  排查建议：");
        Console.WriteLine("   1) 网络：GitHub 直连常被重置，请先开启系统代理（或本机 7890/7897/7893 端口）再重试；");
        Console.WriteLine("   2) 目录：不要放在 Program Files 等受保护目录，建议解压到 D:\\MMG-Console 或桌面后以普通身份运行；");
        Console.WriteLine("   3) 拦截：检查防火墙/杀毒是否放行本控制台出站；");
        Console.WriteLine("   4) 详情：用菜单 [7] 查看诊断日志，对照最近一条 ERROR 记录。");
        if (lastErr != null) Console.WriteLine("  最后一次错误: " + Truncate(lastErr, 200));
        Diag("ERROR", "上游源码", "候选源码包全部失败; 最后错误: " + lastErr);
        return false;
    }
    static void CleanEmptyProjectDir()
    {
        try
        {
            if (!Directory.Exists(projectDir)) return;
            if (Directory.GetFileSystemEntries(projectDir).Length > 0) return;
            Directory.Delete(projectDir, false);
        }
        catch { }
    }

    // 临时解压目录/克隆目录多在 C 盘 %TEMP%，目标源码目录可能在其他盘；
    // Directory.Move / File.Move 跨卷会抛“源路径和目标路径必须具有相同的根”，
    // 这里改成先递归复制、再删除源，保证跨盘也能迁移。
    static void DirectoryCopyTree(string src, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (string f in Directory.GetFiles(src))
            File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), true);
        foreach (string d in Directory.GetDirectories(src))
            DirectoryCopyTree(d, Path.Combine(dest, Path.GetFileName(d)));
    }

    static void ClearReadOnly(DirectoryInfo di)
    {
        foreach (FileInfo f in di.EnumerateFiles())
            if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly;
        foreach (DirectoryInfo d in di.EnumerateDirectories()) ClearReadOnly(d);
    }

    // 删除临时源：git 克隆出的 pack/.idx 常带只读属性，直接递归删会抛 UnauthorizedAccess；
    // 先清只读再删。复制已经完成，源即使删不掉也不阻断流程，残留留给系统临时目录清理。
    static void DeleteTree(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                ClearReadOnly(new DirectoryInfo(path));
                Directory.Delete(path, true);
            }
            else if (File.Exists(path))
            {
                FileAttributes a = File.GetAttributes(path);
                if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, a & ~FileAttributes.ReadOnly);
                File.Delete(path);
            }
        }
        catch { }
    }

    static void MoveEntrySafe(string src, string dest)
    {
        if (Directory.Exists(src))
        {
            DirectoryCopyTree(src, dest);
            DeleteTree(src);
        }
        else
        {
            File.Copy(src, dest, true);
            DeleteTree(src);
        }
    }

    static bool IsRealFile(string p)
    {
        return !string.IsNullOrEmpty(p) && File.Exists(p);
    }

    static bool UvOk() { return IsRealFile(uvExe); }

    static string VenvDir() { return Path.Combine(homeDir, "venv"); }
    static string VenvMmgPath() { return Path.Combine(VenvDir(), "Scripts\\mmg.exe"); }
    static string VenvPythonPath() { return Path.Combine(VenvDir(), "Scripts\\python.exe"); }

    // uv 管理的 3.13 → 系统 3.13（uv 联网被拦时靠它走 pip 路线）
    static string Python313Path()
    {
        string fromUv = UvPython313Path();
        if (fromUv != null) return fromUv;
        return SystemPython313();
    }

    static string UvPython313Path()
    {
        if (!UvOk()) return null;
        int code = -1;
        string outp = Run(uvExe, new string[] { "python", "find", "3.13" }, null, out code, 30000);
        if (code != 0 || outp == null) return null;
        foreach (string line in outp.Split('\n'))
        {
            string s = line.Trim();
            // 排除沙箱/其他 AI 工具自带的解释器，防止误判成"系统已有 3.13"
            if (s.Length > 0 && File.Exists(s)
                && s.IndexOf("3.13", StringComparison.Ordinal) >= 0
                && s.IndexOf("sandbox_runtime", StringComparison.OrdinalIgnoreCase) < 0) return s;
        }
        return null;
    }

    static string SystemPython313()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string[] cands = new string[]
        {
            Path.Combine(local, "Python\\pythoncore-3.13-64\\python.exe"),      // python.org 新安装器
            Path.Combine(local, "Programs\\Python\\Python313\\python.exe"),      // 经典安装器
            Path.Combine(pf, "Python313\\python.exe"),
            Path.Combine(local, "Programs\\Python\\Python313-32\\python.exe")
        };
        foreach (string c in cands) if (File.Exists(c)) return c;
        int code = -1;
        string outp = Run("py.exe", new string[] { "-3.13", "-c", "import sys;print(sys.executable)" }, null, out code, 20000);
        if (code == 0 && outp != null)
        {
            foreach (string line in outp.Split('\n'))
            {
                string s = line.Trim().Trim('"');
                if (s.Length > 3 && File.Exists(s) && s.IndexOf("sandbox_runtime", StringComparison.OrdinalIgnoreCase) < 0) return s;
            }
        }
        return null;
    }

    static string UvBinMmgPath()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local\\bin\\mmg.exe");
    }

    // 每次调用都重新挑选，而不是"有旧路径就直接用"：
    // 升级时 uv tool install --editable 会把新版装到 ~\.local\bin\mmg.exe，
    // 而机器上若残留旧的 venv 安装（~\.mcp-manager\venv\Scripts\mmg.exe，例如 1.6.9），
    // 之前固定在旧路径上就会一直显示旧版本、甚至直接拉起旧版服务。
    // 候选逐个跑 --version 探测：取版本号最高且能正常运行的那个（结果缓存，重装后清空）。
    // 若 ~\.local\bin\mmg.exe 存在但探测失败（editable 指向的源码目录被删除/移动），
    // 记入 mmgBrokenNote 提醒用户按 D 重装源码修复。
    static string mmgBrokenNote;
    static bool MmgOk()
    {
        mmgBrokenNote = null;
        List<string> cands = new List<string>();
        string uvBin = UvBinMmgPath();
        bool uvExists = File.Exists(uvBin);
        if (uvExists) cands.Add(uvBin);
        string venv = VenvMmgPath();
        if (File.Exists(venv) && !cands.Contains(venv)) cands.Add(venv);
        if (cands.Count == 0)
        {
            string alt = SearchPath("mmg.exe");
            if (alt != null) { mmgPath = alt; return true; }
            return false;
        }
        string best = null;
        string bestVer = null;
        foreach (string c in cands)
        {
            string v = ProbeMmgVersion(c);
            if (v == null)
            {
                if (uvExists && c.Equals(uvBin, StringComparison.OrdinalIgnoreCase))
                    mmgBrokenNote = "uv 安装的 " + uvBin + " 运行异常（editable 指向的源码目录可能已删除/移动），按 D 重新下载源码可修复";
                continue;
            }
            if (best == null || CompareVersion(v, bestVer) > 0)
            {
                best = c;
                bestVer = v;
            }
        }
        if (best == null)
        {
            // 全部候选都跑不起来：保留第一个路径方便报错时展示，但返回 false 让上层走"环境未就绪"提示
            mmgPath = cands[0];
            return false;
        }
        mmgPath = best;
        return true;
    }

    // 缓存 30 秒，避免每次刷新菜单都去问 uv（启动一次子进程约 100ms）
    static List<string> EnvProblems(bool refresh)
    {
        if (!refresh && (DateTime.Now - envCheckedAt).TotalSeconds < 30) return new List<string>(envProblems);
        envCheckedAt = DateTime.Now;
        envProblems = new List<string>();
        if (!UvOk()) envProblems.Add("uv");
        else if (Python313Path() == null) envProblems.Add("Python 3.13");
        if (!MmgOk()) envProblems.Add("mmg 工具");
        Diag(envProblems.Count == 0 ? "INFO" : "WARN", "环境",
             "检测结果: uv=" + (UvOk() ? uvExe : "缺") +
             "  Python3.13=" + (Python313Path() ?? "缺") +
             "  mmg=" + (MmgOk() ? mmgPath : "缺") +
             (envProblems.Count == 0 ? "  → 就绪" : "  → 缺 " + string.Join("、", envProblems.ToArray())));
        return new List<string>(envProblems);
    }

    static string EnvProblemText()
    {
        return string.Join("、", EnvProblems(false).ToArray());
    }

    static void PrintEnvDetail()
    {
        EnvProblems(true);
        Console.WriteLine("  运行环境检测：");
        if (UvOk())
            ColorLine("   [√] uv            " + uvExe, OkColor);
        else
        {
            ColorLine("   [×] uv            未安装（Python 包管理/虚拟环境都要靠它）", StoppedColor);
            ColorLine("       官方安装脚本: https://astral.sh/uv/install.ps1", WarnColor);
        }
        if (!UvOk())
            ColorLine("   [?] Python 3.13   未检测（要先装 uv 才能装它）", StoppedColor);
        else
        {
            string py = Python313Path();
            if (py != null) ColorLine("   [√] Python 3.13   " + py, OkColor);
            else ColorLine("   [×] Python 3.13   未安装（uv python install 3.13 会自动下载，不碰系统 Python）", StoppedColor);
        }
        if (MmgOk())
            ColorLine("   [√] mmg 工具      " + mmgPath + "    版本 " + currentVersion, OkColor);
        else
            ColorLine("   [×] mmg 工具      未安装（uv tool install mcp-manager-gateway --python 3.13）", StoppedColor);
        Console.WriteLine("   安装模式: " + (HasRepo() ? "源码仓库（升级走 git 标签）" : "绿色版（升级走 PyPI）"));
        Console.WriteLine("   程序目录: " + consoleDir);
        if (HasRepo()) Console.WriteLine("   仓库目录: " + projectDir);
        else Console.WriteLine("   上游源码: 未安装；按 D 下载最新版源码（下载后可走 git 标签快进升级）");
        if (MmgOk()) Console.WriteLine("   实际使用: " + mmgPath);
    }

    static void PrintEnvManualSteps()
    {
        Console.WriteLine();
        Console.WriteLine("  手动准备三步（PowerShell 中执行，三步都完成即可）：");
        Console.WriteLine("    1) 安装 uv");
        Console.WriteLine("       powershell -ExecutionPolicy Bypass -c \"irm https://astral.sh/uv/install.ps1 | iex\"");
        Console.WriteLine("    2) 安装 Python 3.13（由 uv 管理，不污染系统 Python）");
        Console.WriteLine("       uv python install 3.13");
        Console.WriteLine("    3) 安装网关本体");
        Console.WriteLine("       uv tool install mcp-manager-gateway --python 3.13");
        Console.WriteLine("       国内网络慢就加镜像: --index-url https://pypi.tuna.tsinghua.edu.cn/simple");
        Console.WriteLine("    3b) 若上面报 os error 10013 / tunnel error（uv.exe 联网被拦），改用 pip：");
        Console.WriteLine("       python -m venv %USERPROFILE%\\.mcp-manager\\venv");
        Console.WriteLine("       %USERPROFILE%\\.mcp-manager\\venv\\Scripts\\python -m pip install mcp-manager-gateway");
        Console.WriteLine("       装完 mmg.exe 在 %USERPROFILE%\\.mcp-manager\\venv\\Scripts\\，控制台会自动找到");
        Console.WriteLine("    完成后重新打开控制台（或注销重登）让 PATH 生效。");
    }

    static void EnvMenu()
    {
        PrintEnvDetail();
        if (EnvProblems(true).Count == 0)
        {
            ColorLine("  环境就绪，可以直接按 [1] 启动服务。", OkColor);
            return;
        }
        PrintEnvManualSteps();
        Console.WriteLine();
        Console.Write("  是否由控制台自动完成上述三步？需联网下载 uv / Python 3.13 / 依赖包，约 200~400MB。(y/N): ");
        string ans = (Console.ReadLine() ?? "").Trim().ToLowerInvariant();
        if (ans != "y" && ans != "yes") { Console.WriteLine("  已取消，未做任何改动。"); return; }
        AutoProvision();
        EnvProblems(true);   // 刷新缓存，回到菜单时状态行才是最新的
    }

    static string LocateUv()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] candidates = new string[]
        {
            Path.Combine(profile, ".local\\bin\\uv.exe"),
            Path.Combine(profile, ".cargo\\bin\\uv.exe"),
            @"E:\AI\AiPyPro\resources\app.asar.unpacked\resources\bin\uv.exe"
        };
        foreach (string p in candidates) if (File.Exists(p)) return p;
        string fromPath = SearchPath("uv.exe");
        return fromPath != null ? fromPath : "uv";
    }

    // 三级降级下载：.NET 流式下载（带进度条）→ curl.exe → PowerShell
    // （某些环境会拦截进程级 socket，换工具往往就通了）
    static DateTime progressLastTick = DateTime.MinValue;
    static long progressLastGot = 0;

    static string FormatBytes(long n)
    {
        if (n < 1024) return n + " B";
        if (n < 1024 * 1024) return (n / 1024.0).ToString("0.#") + " KB";
        if (n < 1024 * 1024 * 1024) return (n / 1024.0 / 1024.0).ToString("0.#") + " MB";
        return (n / 1024.0 / 1024.0 / 1024.0).ToString("0.#") + " GB";
    }

    static void RenderProgress(long got, long total, DateTime start)
    {
        if (Console.IsOutputRedirected) return;
        double sec = (DateTime.Now - start).TotalSeconds;
        double spd = sec > 0.5 ? got / sec : 0;
        StringBuilder sb = new StringBuilder();
        sb.Append("  下载 ");
        if (total > 0)
        {
            int bar = 20;
            int filled = (int)(bar * got / total);
            if (filled < 0) filled = 0; if (filled > bar) filled = bar;
            sb.Append('[');
            sb.Append(new string('█', filled));
            sb.Append(new string('░', bar - filled));
            sb.Append(']');
            sb.Append(' ').Append((100.0 * got / total).ToString("0")).Append("%  ");
            sb.Append(FormatBytes(got)).Append(" / ").Append(FormatBytes(total));
        }
        else
        {
            sb.Append("中… 已下 ").Append(FormatBytes(got));
        }
        sb.Append("  ").Append(FormatBytes((long)spd)).Append("/s");
        Console.Write("\r" + sb.ToString().PadRight(88));
    }

    static bool IsSocketDeniedMsg(string m)
    {
        if (m == null) return false;
        if (m.IndexOf("10013", StringComparison.Ordinal) >= 0) return true;
        if (m.IndexOf("访问权限不允许", StringComparison.Ordinal) >= 0) return true;
        if (m.IndexOf("access permissions", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    static string WebExceptionReason(WebException wex)
    {
        HttpWebResponse resp = wex.Response as HttpWebResponse;
        if (resp != null)
        {
            int code = (int)resp.StatusCode;
            try { resp.Close(); } catch { }
            if (code == 404) return "HTTP 404 地址不存在（该版本资产未发布）";
            if (code == 403) return "HTTP 403 被拒绝（可能需要登录或被限流）";
            if (code == 429) return "HTTP 429 请求过于频繁，已被限流，稍后重试";
            return "HTTP " + code + " " + wex.Status;
        }
        return RootMessage(wex);
    }

    // 把底层错误归成一句用户可执行的处理建议
    static string ClassifyDownloadAdvice(string err)
    {
        string m = err ?? "";
        if (IsSocketDeniedMsg(m))
            return "本机安全软件/系统策略拦截了出站连接：请在防火墙/杀毒中放行本控制台，或配置代理后重试。";
        if (m.IndexOf("404", StringComparison.Ordinal) >= 0)
            return "该地址的资产不存在，已自动切换下一地址；若全部 404，说明上游还没发布这个版本。";
        if (m.IndexOf("403", StringComparison.Ordinal) >= 0)
            return "被服务器拒绝访问（限流/需登录）：稍后重试，或开启代理后重试。";
        if (m.IndexOf("429", StringComparison.Ordinal) >= 0)
            return "触发限流：请等待 1~2 分钟后再试。";
        if (m.IndexOf("重置", StringComparison.Ordinal) >= 0 || m.IndexOf("强制关闭", StringComparison.Ordinal) >= 0
            || m.IndexOf("reset", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("refused", StringComparison.OrdinalIgnoreCase) >= 0
            || m.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("超时", StringComparison.Ordinal) >= 0)
            return "到 GitHub 的网络不通：请开启系统代理（或本机代理端口 7890/7897/7893）后重试；直连受限时属正常现象。";
        if (m.IndexOf("already exists", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("not an empty directory", StringComparison.OrdinalIgnoreCase) >= 0)
            return "目标源码目录已存在且非空：备份后删除控制台目录下的 mcp-manager-gateway 子目录，再重试。";
        if (m.IndexOf("拒绝访问", StringComparison.Ordinal) >= 0 || m.IndexOf("UnauthorizedAccess", StringComparison.Ordinal) >= 0
            || m.IndexOf("权限", StringComparison.Ordinal) >= 0)
            return "目录写入被拒：请勿把控制台放在 Program Files 等受保护目录，建议解压到 D:\\MMG-Console 或桌面后重试。";
        return "网络/下载异常：请检查代理与网络，或把控制台移出受保护目录后重试；详见诊断日志。";
    }

    static bool DownloadWithProgress(string url, string proxy, string dest, out string err)
    {
        err = null;
        try
        {
            if (File.Exists(dest)) File.Delete(dest);
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.UserAgent = "MmgConsole";
            req.AllowAutoRedirect = true;
            req.Timeout = 30000;
            req.ReadWriteTimeout = 120000;
            req.Proxy = proxy.Length == 0 ? null : new WebProxy(proxy);
            progressLastTick = DateTime.MinValue; progressLastGot = 0;
            DateTime start = DateTime.Now;
            long got = 0;
            long total = -1;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            {
                total = resp.ContentLength;
                using (Stream rs = resp.GetResponseStream())
                using (FileStream fs = new FileStream(dest, FileMode.Create, FileAccess.Write))
                {
                    byte[] buf = new byte[16384];
                    int n;
                    while ((n = rs.Read(buf, 0, buf.Length)) > 0)
                    {
                        fs.Write(buf, 0, n);
                        got += n;
                        long step = total > 0 ? Math.Max(4096, total / 25) : 4096;
                        if (got - progressLastGot >= step)
                        {
                            if (progressLastTick == DateTime.MinValue || (DateTime.Now - progressLastTick).TotalMilliseconds >= 150)
                            {
                                RenderProgress(got, total, start);
                                progressLastTick = DateTime.Now;
                                progressLastGot = got;
                            }
                        }
                    }
                    fs.Flush();
                }
                RenderProgress(got, total, start);
                Console.WriteLine();
            }
            if (File.Exists(dest) && new FileInfo(dest).Length > 1024) return true;
            err = "下载完成但文件过小（" + (File.Exists(dest) ? new FileInfo(dest).Length.ToString() : "0") + " 字节），可能是错误页面";
            return false;
        }
        catch (WebException wex)
        {
            Console.WriteLine();
            err = WebExceptionReason(wex);
            return false;
        }
        catch (Exception ex)
        {
            Console.WriteLine();
            err = RootMessage(ex);
            return false;
        }
    }

    static bool DownloadFile(string url, string dest, out string err)
    {
        err = null;
        BuildProxyCandidates();
        foreach (string[] cand in proxyCandidates)
        {
            string sub;
            if (DownloadWithProgress(url, cand[1], dest, out sub))
            {
                netRoute = cand[0];
                Diag("INFO", "下载", "本程序 " + cand[0] + " 成功，" + new FileInfo(dest).Length + " 字节 → " + dest);
                return true;
            }
            err = cand[0] + ": " + sub;
            Diag("ERROR", "下载", "本程序 " + cand[0] + " 失败: " + sub);
            if (IsSocketDeniedMsg(sub)) { Diag("WARN", "下载", "命中 10013，改用 curl 代发"); break; }
        }

        // curl 代发（外部进程，不画进度条）
        foreach (string[] cand in proxyCandidates)
        {
            Console.WriteLine("  改用外部进程下载（" + cand[0] + "）…");
            List<string> args = new List<string>();
            args.Add("-L"); args.Add("--fail"); args.Add("--show-error");
            args.Add("--retry"); args.Add("2");
            if (cand[1].Length == 0) { args.Add("--noproxy"); args.Add("*"); }
            else { args.Add("--proxy"); args.Add(cand[1]); }
            args.Add("-o"); args.Add(dest); args.Add(url);
            try
            {
                int code = -1;
                string outp = Run("curl.exe", args.ToArray(), null, out code, 600000);
                if (code == 0 && File.Exists(dest) && new FileInfo(dest).Length > 1024)
                {
                    netRoute = "curl 代发（" + cand[0] + "）";
                    Diag("INFO", "下载", "curl 代发 " + cand[0] + " 成功，" + new FileInfo(dest).Length + " 字节");
                    return true;
                }
                string cerr = Truncate(Tail(outp, 2), 180);
                err = (err == null ? "" : err + " / ") + "curl " + cand[0] + ": " + cerr;
                Diag("ERROR", "下载", "curl 代发 " + cand[0] + " 失败: " + Truncate(Tail(outp, 3), 300));
            }
            catch (Exception ex) { err = (err == null ? "" : err + " / ") + "curl " + cand[0] + ": " + ex.Message; }
        }

        try
        {
            Console.WriteLine("  改用 PowerShell 下载…");
            int code = -1;
            string outp = Run("powershell.exe", new string[]
            {
                "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
                "$ProgressPreference='SilentlyContinue'; Invoke-WebRequest -Uri '" + url + "' -OutFile '" + dest + "' -UseBasicParsing"
            }, null, out code, 300000);
            if (code == 0 && File.Exists(dest) && new FileInfo(dest).Length > 1024) { netRoute = "powershell 代发"; return true; }
            err = (err == null ? "" : err + " / ") + "PowerShell 下载: " + Truncate(Tail(outp, 3), 200);
        }
        catch (Exception ex) { err = (err == null ? "" : err + " / ") + "PowerShell 下载: " + ex.Message; }

        return false;
    }

    static bool ExtractUvZip(string zip, string targetDir, out string err)
    {
        err = null;
        try { if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir); } catch { }
        int code = -1;
        string outp = Run("tar.exe", new string[] { "-xf", zip, "-C", targetDir }, null, out code, 600000);
        if (code == 0 && File.Exists(Path.Combine(targetDir, "uv.exe"))) return true;
        err = "tar: " + Truncate(Tail(outp, 4), 300);
        code = -1;
        string outp2 = Run("powershell.exe", new string[]
        {
            "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
            "Expand-Archive -LiteralPath '" + zip + "' -DestinationPath '" + targetDir + "' -Force"
        }, null, out code, 600000);
        if (code == 0 && File.Exists(Path.Combine(targetDir, "uv.exe"))) return true;
        err = (err == null ? "" : err + " / ") + "Expand-Archive: " + Truncate(Tail(outp2, 4), 300);
        return false;
    }

    // uv 会读系统代理（IE 里那条），本地代理没开时会报 tunnel error / 目标计算机积极拒绝；
    // 失败一次就清空代理变量再试
    static int RunUv(string[] args, int timeoutMs, out string output)
    {
        int code = -1;
        output = Run(uvExe, args, null, out code, timeoutMs);
        if (code == 0) return 0;
        string[] keys = new string[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY", "http_proxy", "https_proxy", "all_proxy", "no_proxy" };
        Dictionary<string, string> saved = new Dictionary<string, string>();
        foreach (string k in keys) saved[k] = Environment.GetEnvironmentVariable(k);
        try
        {
            foreach (string k in keys)
                Environment.SetEnvironmentVariable(k, k.ToUpperInvariant().StartsWith("NO_") ? "*" : "");
            Console.WriteLine("  首次尝试失败，清空代理环境变量后重试一次 ...");
            int code2 = -1;
            string out2 = Run(uvExe, args, null, out code2, timeoutMs);
            output = output + "\n" + out2;
            return code2;
        }
        finally
        {
            foreach (string k in keys) Environment.SetEnvironmentVariable(k, saved[k]);
        }
    }

    static bool AutoProvision()
    {
        Console.WriteLine();
        DiagSep("一键准备运行环境");
        Console.WriteLine("  [1/3] 准备 uv ...");
        if (!UvOk())
        {
            string lastErr = null;
            string target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local\\bin");
            string zip = Path.Combine(Path.GetTempPath(), "uv-win-" + DateTime.Now.ToString("HHmmss") + ".zip");
            Console.WriteLine("  正在下载 uv 压缩包（约 16MB）...");
            // 直接下发布包解压，不走官方 install.ps1：那个脚本依赖 PowerShell 的 Security 模块，
            // 精简系统/受限策略下会加载失败
            if (!DownloadFile("https://github.com/astral-sh/uv/releases/latest/download/uv-x86_64-pc-windows-msvc.zip", zip, out lastErr))
            {
                Console.WriteLine("  下载失败：" + lastErr);
                Diag("ERROR", "准备", "uv 下载失败: " + lastErr);
                Console.WriteLine("  可手动下载上面这个 zip，解压出的 uv.exe 放到: " + target);
                PrintEnvManualSteps();
                return false;
            }
            Console.WriteLine("  解压到 " + target + " ...");
            if (!ExtractUvZip(zip, target, out lastErr))
            {
                Console.WriteLine("  解压失败：" + lastErr);
                PrintEnvManualSteps();
                return false;
            }
            try { File.Delete(zip); } catch { }
            uvExe = LocateUv();
            if (!UvOk())
            {
                Console.WriteLine("  压缩包已解压，但仍找不到 uv.exe，请关掉本窗口重开后再试 [6]。");
                return false;
            }
            ColorLine("  uv 已就绪: " + uvExe, OkColor);
        }
        else
        {
            Console.WriteLine("  已安装，跳过: " + uvExe);
        }

        Console.WriteLine();
        Console.WriteLine("  [2/3] 准备 Python 3.13 ...");
        string py = Python313Path();
        if (py == null)
        {
            string outp2;
            int rc2 = RunUv(new string[] { "python", "install", "3.13" }, 900000, out outp2);
            if (rc2 != 0)
            {
                Console.WriteLine("  Python 3.13 安装失败（退出码 " + rc2 + "）：" + Truncate(Tail(outp2, 8), 600));
                Diag("ERROR", "准备", "uv python install 3.13 失败 rc=" + rc2 + "\n" + Tail(outp2, 12));
                PrintEnvManualSteps();
                return false;
            }
            py = Python313Path();
            if (py == null) { Console.WriteLine("  安装命令成功，但 uv python find 3.13 仍找不到解释器，请重开控制台再试。"); return false; }
            ColorLine("  Python 3.13 已就绪: " + py, OkColor);
        }
        else
        {
            Console.WriteLine("  已安装，跳过: " + py);
        }

        Console.WriteLine();
        Console.WriteLine("  [3/3] 安装网关本体 ...");
        bool installed = InstallGatewayWithRetry(null);
        if (!installed)
        {
            Console.WriteLine();
            Console.WriteLine("  uv 这条路走不通（常见原因：杀软/系统策略拦了 uv.exe 的联网，报 os error 10013 或 tunnel error）。");
            Console.WriteLine("  改用系统 Python + 独立 venv 走 pip ...");
            Diag("WARN", "准备", "uv 安装网关失败，降级到 venv + pip");
            installed = InstallViaVenv(null);
        }
        if (!installed)
        {
            Console.WriteLine("  网关安装失败。请检查网络后重试 [6]，或按下述命令手动执行。");
            Diag("ERROR", "准备", "两条路线均失败，环境未就绪");
            PrintEnvManualSteps();
            return false;
        }
        if (!HasRepo()) { Console.WriteLine(); InstallUpstreamSource(true); }
        mmgVersionCache.Clear();
        MmgOk();
        Diag("INFO", "准备", "网关安装成功: " + mmgPath);

        EnvProblems(true);
        currentVersion = ReadCurrentVersion();
        Console.WriteLine();
        PrintEnvDetail();
        ColorLine("  环境准备完成。若下面还有 ×，请关掉窗口重新打开再按 [6] 复查。", OkColor);
        return EnvProblems(true).Count == 0;
    }

    static bool InstallGateway(string version, bool useMirror)
    {
        List<string> args = new List<string>();
        args.Add("tool");
        args.Add("install");
        if (version == null || version.Length == 0)
        {
            // 绿色版带了源码仓库：直接装本地源码（editable），版本与包内上游一致，后续升级走 git
            if (HasRepo()) { args.Add("--editable"); args.Add(projectDir); }
            else args.Add("mcp-manager-gateway");
        }
        else args.Add("mcp-manager-gateway==" + version);
        args.Add("--python");
        args.Add("3.13");
        args.Add("--force");
        if (useMirror)
        {
            args.Add("--index-url");
            args.Add("https://pypi.tuna.tsinghua.edu.cn/simple");
        }
        Console.WriteLine("  执行: uv " + string.Join(" ", args.ToArray()));
        string outp;
        int code = RunUv(args.ToArray(), 1800000, out outp);
        if (code == 0)
        {
            Console.WriteLine("  " + Tail(outp, 3).Replace("\n", "\n  ").Trim());
            return true;
        }
        Console.WriteLine("  本轮失败（退出码 " + code + "）：" + Truncate(Tail(outp, 8), 800));
        return false;
    }

    static bool InstallGatewayWithRetry(string version)
    {
        for (int i = 1; i <= 3; i++)
        {
            bool mirror = i >= 2;   // 第 2 次起换清华镜像，国内网络下成功率高得多
            Console.WriteLine("  第 " + i + "/3 次尝试" + (mirror ? "（清华镜像）" : "（PyPI 官方源）") + " ...");
            if (InstallGateway(version, mirror)) return true;
            if (i < 3) { Console.WriteLine("  等待 5 秒后重试 ..."); Thread.Sleep(5000); }
        }
        return false;
    }

    // uv 被系统策略/杀软拦网（os error 10013、tunnel error）时的备用路线：
    // 用系统 Python 3.13 建一个独立 venv，再用 pip 装。venv 固定在 %USERPROFILE%\.mcp-manager\venv，删目录即卸载。
    static bool InstallViaVenv(string version)
    {
        string py = Python313Path();
        if (py == null)
        {
            Console.WriteLine("  没找到可用的 Python 3.13，pip 路线也走不了。");
            return false;
        }
        string venv = VenvDir();
        string vpy = VenvPythonPath();
        if (!File.Exists(vpy))
        {
            Console.WriteLine("  用 " + py + " 创建独立环境: " + venv);
            int rc0 = -1;
            string o0 = Run(py, new string[] { "-m", "venv", venv }, null, out rc0, 600000);
            if (rc0 != 0 || !File.Exists(vpy))
            {
                Console.WriteLine("  创建虚拟环境失败（退出码 " + rc0 + "）：" + Truncate(Tail(o0, 6), 600));
                return false;
            }
        }
        string spec = version == null || version.Length == 0
            ? (HasRepo() ? projectDir : "mcp-manager-gateway")
            : "mcp-manager-gateway==" + version;
        for (int i = 1; i <= 3; i++)
        {
            List<string> args = new List<string>();
            args.Add("-m"); args.Add("pip"); args.Add("install"); args.Add("--upgrade"); args.Add(spec);
            args.Add("--disable-pip-version-check");
            if (i >= 2) { args.Add("--index-url"); args.Add("https://pypi.tuna.tsinghua.edu.cn/simple"); }
            Console.WriteLine("  pip 安装（第 " + i + "/3 次" + (i >= 2 ? "，清华镜像" : "，PyPI 官方源") + "）...");
            int rc = -1;
            string outp = Run(vpy, args.ToArray(), null, out rc, 1800000);
            if (rc == 0 && File.Exists(VenvMmgPath()))
            {
                Console.WriteLine("  " + Tail(outp, 2).Replace("\n", "\n  ").Trim());
                mmgPath = VenvMmgPath();
                return true;
            }
            Console.WriteLine("  本轮失败（退出码 " + rc + "）：" + Truncate(Tail(outp, 6), 600));
            Diag("ERROR", "准备", "pip 第 " + i + " 轮失败 rc=" + rc + "\n" + Tail(outp, 12));
            if (i < 3) { Console.WriteLine("  等待 5 秒后重试 ..."); Thread.Sleep(5000); }
        }
        return false;
    }

    // ---------- 版本检查 ----------

    static string CheckLatestTag()
    {
        Console.WriteLine("  正在查询最新版本 ...");
        // 绿色版没有 git 仓库，PyPI 才是它的真实发布源
        if (!HasRepo())
        {
            string fromPyPI = LatestFromPyPI();
            if (fromPyPI != null) return fromPyPI;
            string fromApiPortable = LatestFromApi();
            if (fromApiPortable != null) return fromApiPortable;
            return null;   // 没有仓库就别去跑 git ls-remote，白等一轮超时
        }
        string fromGit = LatestFromGit();
        if (fromGit != null) return fromGit;
        string fromPyPI2 = LatestFromPyPI();
        if (fromPyPI2 != null) return fromPyPI2;
        string fromApi = LatestFromApi();
        if (fromApi != null) return fromApi;
        return null;
    }

    static string LatestFromGit()
    {
        // git 自己也走一遍代理链：直连不通就用选中的代理
        BuildProxyCandidates();
        foreach (string[] cand in proxyCandidates)
        {
            List<string> args = new List<string>();
            args.Add("-c"); args.Add("http.lowSpeedLimit=1000");
            args.Add("-c"); args.Add("http.lowSpeedTime=15");
            if (cand[1].Length == 0) { args.Add("-c"); args.Add("http.proxy="); }
            else { args.Add("-c"); args.Add("http.proxy=" + cand[1]); }
            args.Add("ls-remote"); args.Add("--tags"); args.Add("origin");
            int code = -1;
            string output = Run(gitExe, args.ToArray(), projectDir, out code, 60000);
            if (output == null || code != 0) continue;
            string best = null;
            foreach (string line in output.Split('\n'))
            {
                if (line.IndexOf("refs/tags/", StringComparison.Ordinal) < 0) continue;
                if (line.IndexOf("^{}", StringComparison.Ordinal) >= 0) continue;
                Match m = Regex.Match(line, "refs/tags/v(\\d+\\.\\d+\\.\\d+)");
                if (!m.Success) continue;
                string v = m.Groups[1].Value;
                if (best == null || CompareVersion(v, best) > 0) best = v;
            }
            if (best != null) { netRoute = "git（" + cand[0] + "）"; return best; }
        }
        return null;
    }

    static string LatestFromPyPI()
    {
        string body = HttpGetText("https://pypi.org/pypi/mcp-manager-gateway/json");
        if (body == null) return null;
        Match m = Regex.Match(body, "\"info\"[\\s\\S]{0,600}?\"version\"\\s*:\\s*\"(\\d+\\.\\d+\\.\\d+)");
        if (m.Success) return m.Groups[1].Value;
        Match m2 = Regex.Match(body, "\"version\"\\s*:\\s*\"(\\d+\\.\\d+\\.\\d+)\"");
        if (m2.Success) return m2.Groups[1].Value;
        return null;
    }

    // 诊断：列出所有候选出口，逐个实测能否取到 GitHub API
    static void NetCheck()
    {
        BuildProxyCandidates();
        ShowHeader();
        Console.WriteLine();
        Console.WriteLine("  网络出口诊断（目标 api.github.com）");
        Console.WriteLine("  候选出口 " + proxyCandidates.Count + " 个：");
        foreach (string[] c in proxyCandidates)
            Console.WriteLine("    - " + c[0] + (c[1].Length > 0 ? "  " + c[1] : ""));
        Console.WriteLine();
        string url = "https://api.github.com/repos/eraycc/mcp-manager-gateway/releases/latest";
        foreach (string[] c in proxyCandidates)
        {
            string self;
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = "MmgConsole"; req.Timeout = 8000; req.ReadWriteTimeout = 8000;
                req.Proxy = c[1].Length == 0 ? null : new WebProxy(c[1]);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                { sr.ReadToEnd(); self = "通"; }
            }
            catch (Exception ex)
            {
                self = IsSocketDenied(ex) ? "被拒(10013)" : "失败";
            }

            List<string> args = new List<string>();
            args.Add("-s"); args.Add("-o"); args.Add("NUL"); args.Add("-w"); args.Add("%{http_code}");
            args.Add("--max-time"); args.Add("12");
            if (c[1].Length == 0) { args.Add("--noproxy"); args.Add("*"); }
            else { args.Add("--proxy"); args.Add(c[1]); }
            args.Add(url);
            int rc = -1;
            string outp = Run("curl.exe", args.ToArray(), null, out rc, 40000);
            string curlState = rc == 0 && outp != null && outp.Trim() == "200" ? "通(200)" : "失败(" + (outp == null ? "?" : outp.Trim()) + ")";
            Console.WriteLine("    " + c[0].PadRight(22) + " 本程序: " + self.PadRight(12) + " curl: " + curlState);
        }
        Console.WriteLine();
        Console.WriteLine("  说明：本程序被拒(10013) 属机器策略，控制台会自动改用 curl 代发，不影响使用。");
        Console.WriteLine();
    }

    static string LatestFromApi()
    {
        // 统一走 HttpGetText：直连 → 代理链 → curl/powershell 代发
        string body = HttpGetText("https://api.github.com/repos/eraycc/mcp-manager-gateway/releases/latest");
        if (body == null) return null;
        Match m = Regex.Match(body, "\"tag_name\"\\s*:\\s*\"v?(\\d+\\.\\d+\\.\\d+)");
        return m.Success ? m.Groups[1].Value : null;
    }

    static int CompareVersion(string a, string b)
    {
        string[] pa = a.Split('.');
        string[] pb = b.Split('.');
        int len = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < len; i++)
        {
            int va = i < pa.Length ? int.Parse(pa[i]) : 0;
            int vb = i < pb.Length ? int.Parse(pb[i]) : 0;
            if (va != vb) return va > vb ? 1 : -1;
        }
        return 0;
    }

    static bool CheckUpdates()
    {
        currentVersion = ReadCurrentVersion();
        Console.WriteLine("  当前版本: " + currentVersion);
        string latest = CheckLatestTag();
        if (latest == null)
        {
            Console.WriteLine("  检查失败：PyPI 与 GitHub 都没取到版本号。");
            if (lastNetError != null) Console.WriteLine("  最后一次错误：" + Truncate(lastNetError, 220));
            Console.WriteLine("  已试过的出口：直连 / 系统与本机代理 / curl 代发 / powershell 代发。");
            Console.WriteLine("  若代理刚开，确认它监听在常见端口（7890/7897/10809 等）或写进系统代理设置，再重试 [3]。");
            return false;
        }
        if (netRouteNote != null) { ColorLine("  说明: " + netRouteNote, WarnColor); netRouteNote = null; }
        if (netRoute != null && netRoute != "直连") Console.WriteLine("  取版本走的出口: " + netRoute);
        Console.WriteLine("  最新版本: " + latest);
        if (currentVersion == "(未知)")
        {
            Console.WriteLine("  无法确定当前版本，建议按 [4] 走一次升级。");
            return false;
        }
        if (CompareVersion(latest, currentVersion) <= 0)
        {
            Console.WriteLine("  已是最新版本，无需升级。");
            return true;
        }

        Console.WriteLine();
        string notes = FetchReleaseNotes(latest, currentVersion);
        PrintReleaseNotes(latest, notes);

        Console.WriteLine();
        Console.Write("  是否现在升级到 v" + latest + "？升级会停服并备份数据。(y/N): ");
        string answer = (Console.ReadLine() ?? "").Trim().ToLowerInvariant();
        if (answer != "y" && answer != "yes")
        {
            Console.WriteLine("  已放弃升级。稍后可执行 [4] 手动升级。");
            return true;
        }
        Console.WriteLine();
        return Upgrade(latest);
    }

    // ---------- 更新说明 ----------

    static string FetchReleaseNotes(string version, string fromVersion)
    {
        string fromApi = ReleaseNotesFromApi(version);
        if (!string.IsNullOrEmpty(fromApi)) return fromApi;
        return ReleaseNotesFromGit(version, fromVersion);
    }

    static string ReleaseNotesFromApi(string version)
    {
        string[] urls = new string[]
        {
            "https://api.github.com/repos/eraycc/mcp-manager-gateway/releases/tags/v" + version,
            "https://api.github.com/repos/eraycc/mcp-manager-gateway/releases/tags/" + version,
        };
        foreach (string url in urls)
        {
            string body = HttpGetText(url);
            if (body == null) continue;
            if (body.IndexOf("\"Not Found\"", StringComparison.Ordinal) >= 0) continue;
            string notes = JsonStringField(body, "body");
            if (notes != null && notes.Trim().Length > 0) return notes.Trim();
        }
        string latestBody = HttpGetText("https://api.github.com/repos/eraycc/mcp-manager-gateway/releases/latest");
        if (latestBody != null)
        {
            string tag = JsonStringField(latestBody, "tag_name");
            if (tag != null && tag.TrimStart('v', 'V') == version)
            {
                string notes = JsonStringField(latestBody, "body");
                if (notes != null && notes.Trim().Length > 0) return notes.Trim();
            }
        }
        return null;
    }

    static string ReleaseNotesFromGit(string version, string fromVersion)
    {
        if (!HasRepo()) return null;   // 绿色版没有 git 仓库，别去跑 git fetch
        int code = -1;
        Run(gitExe, new string[] { "fetch", "--tags", "--prune", "origin" }, projectDir, out code, 120000);

        string content = Run(gitExe, new string[] { "tag", "-l", "--format=%(contents)", "v" + version }, projectDir, out code, 20000);
        if (code == 0 && content != null && content.Trim().Length > 0) return content.Trim();

        if (fromVersion != null && fromVersion != "(未知)")
        {
            string log = Run(gitExe,
                new string[] { "log", "--no-decorate", "--pretty=format:- %s (%h)", "v" + fromVersion + "..v" + version },
                projectDir, out code, 30000);
            if (code == 0 && log != null && log.Trim().Length > 0) return log.Trim();
        }
        return null;
    }

    // ---------- 网络出口选择 ----------
    // 直连优先；不通再依次试 IE 里配的代理、环境变量代理、系统代理、本机常见代理端口。
    // 另外有些机器（安全软件/策略）会拒掉本程序自己的 socket（WSAEACCES 10013），
    // 这时换代理也没用，必须借系统自带的 curl.exe / powershell.exe 代发请求。

    static List<string[]> proxyCandidates;   // 每项：{描述, curl用的proxy参数或空}
    static string netRoute;                  // 上次成功的出口描述，用于提示
    static string lastNetError;

    static void BuildProxyCandidates()
    {
        if (proxyCandidates != null) return;
        List<string[]> list = new List<string[]>();
        list.Add(new string[] { "直连", "" });

        // 环境变量（HTTPS_PROXY / HTTP_PROXY / ALL_PROXY）
        foreach (string key in new string[] { "HTTPS_PROXY", "https_proxy", "HTTP_PROXY", "http_proxy", "ALL_PROXY", "all_proxy" })
        {
            string v = Environment.GetEnvironmentVariable(key);
            if (v == null) continue;
            v = v.Trim();
            if (v.Length == 0) continue;
            if (v.IndexOf("://", StringComparison.Ordinal) < 0) v = "http://" + v;
            AddProxy(list, "环境变量 " + key, v);
        }

        // IE / 系统设置里的代理（即使 ProxyEnable=0 也试，用户可能刚开代理还没写标志位）
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Internet Settings"))
            {
                if (k != null)
                {
                    object ps = k.GetValue("ProxyServer");
                    if (ps != null)
                    {
                        string s = ps.ToString().Trim();
                        // 形如 "1.2.3.4:7890" 或 "http=..;https=.."
                        if (s.IndexOf('=') >= 0)
                        {
                            foreach (string part in s.Split(';'))
                            {
                                int eq = part.IndexOf('=');
                                if (eq <= 0) continue;
                                string scheme = part.Substring(0, eq).Trim();
                                string addr = part.Substring(eq + 1).Trim();
                                if (addr.Length == 0) continue;
                                if (!scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
                                    !scheme.Equals("http", StringComparison.OrdinalIgnoreCase)) continue;
                                AddProxy(list, "系统代理(" + scheme + ")", addr.IndexOf("://", StringComparison.Ordinal) < 0 ? "http://" + addr : addr);
                            }
                        }
                        else if (s.Length > 0)
                        {
                            AddProxy(list, "系统代理", s.IndexOf("://", StringComparison.Ordinal) < 0 ? "http://" + s : s);
                        }
                    }
                }
            }
        }
        catch { }

        // 本机常见代理端口：只把真的在监听的加进来，避免白等超时
        int[] ports = new int[] { 7890, 7891, 7897, 7898, 10809, 10808, 1080, 8889, 8080, 2080, 20171, 33210 };
        foreach (int p in ports)
        {
            if (LocalPortListening(p)) AddProxy(list, "本机代理端口 " + p, "http://127.0.0.1:" + p);
        }

        proxyCandidates = list;
    }

    static void AddProxy(List<string[]> list, string label, string url)
    {
        foreach (string[] it in list) if (it[1] == url) return;   // 去重
        list.Add(new string[] { label, url });
    }

    static bool LocalPortListening(int port)
    {
        try
        {
            using (System.Net.Sockets.TcpClient c = new System.Net.Sockets.TcpClient())
            {
                IAsyncResult ar = c.BeginConnect(IPAddress.Loopback, port, null, null);
                bool ok = ar.AsyncWaitHandle.WaitOne(180);
                if (!ok) return false;
                c.EndConnect(ar);
                return true;
            }
        }
        catch { return false; }
    }

    // 判断是不是"本进程被拒绝发 socket"，这类错误换代理无用，得换进程
    static bool IsSocketDenied(Exception ex)
    {
        for (Exception e = ex; e != null; e = e.InnerException)
        {
            string m = e.Message ?? "";
            if (m.IndexOf("10013", StringComparison.Ordinal) >= 0) return true;
            if (m.IndexOf("访问权限不允许", StringComparison.Ordinal) >= 0) return true;
            if (m.IndexOf("access permissions", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            System.Net.Sockets.SocketException se = e as System.Net.Sockets.SocketException;
            if (se != null && se.ErrorCode == 10013) return true;
        }
        return false;
    }

    static string HttpGetText(string url)
    {
        BuildProxyCandidates();
        lastNetError = null;
        bool denied = false;
        DiagSep("网络请求 " + url);
        Diag("INFO", "网络", "候选出口 " + proxyCandidates.Count + " 个: " + ProxyListText());

        // 第一轮：本进程自己发（直连 → 各代理）
        foreach (string[] cand in proxyCandidates)
        {
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)768 | (SecurityProtocolType)192;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = "MmgConsole";
                req.Accept = "application/vnd.github+json";
                req.Timeout = cand[1].Length == 0 ? 12000 : 8000;
                req.ReadWriteTimeout = 15000;
                req.Proxy = cand[1].Length == 0 ? null : new WebProxy(cand[1]);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string body = sr.ReadToEnd();
                    netRoute = cand[0];
                    Diag("INFO", "网络", "本程序 " + cand[0] + " 成功，" + body.Length + " 字符");
                    return body;
                }
            }
            catch (Exception ex)
            {
                lastNetError = cand[0] + ": " + RootMessage(ex);
                Diag("ERROR", "网络", "本程序 " + cand[0] + " 失败: " + RootMessage(ex));
                if (IsSocketDenied(ex))
                {
                    denied = true;
                    Diag("WARN", "网络", "命中 10013（本进程 socket 被拒），停止换代理，改用外部进程代发");
                    break;
                }
            }
        }

        // 第二轮：借 curl.exe 代发（系统自带，通常不受本进程限制）
        string viaCurl = HttpGetViaCurl(url, denied);
        if (viaCurl != null) return viaCurl;

        // 第三轮：powershell 的 Invoke-WebRequest
        try
        {
            int code = -1;
            string outp = Run("powershell.exe", new string[]
            {
                "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
                "$ProgressPreference='SilentlyContinue'; [Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12; " +
                "(Invoke-WebRequest -Uri '" + url + "' -UseBasicParsing -Headers @{'User-Agent'='MmgConsole'}).Content"
            }, null, out code, 90000);
            if (code == 0 && outp != null && outp.Trim().Length > 0)
            {
                netRoute = "powershell 代发";
                Diag("INFO", "网络", "powershell 代发成功，" + outp.Length + " 字符");
                return outp;
            }
            lastNetError = (lastNetError == null ? "" : lastNetError + " / ") + "powershell: " + Truncate(Tail(outp, 2), 160);
            Diag("ERROR", "网络", "powershell 代发失败: " + Truncate(Tail(outp, 3), 300));
        }
        catch (Exception ex)
        {
            lastNetError = (lastNetError == null ? "" : lastNetError + " / ") + "powershell: " + ex.Message;
            Diag("ERROR", "网络", "powershell 代发异常: " + ex.Message);
        }

        Diag("ERROR", "网络", "全部出口均失败: " + url);
        return null;
    }

    static string ProxyListText()
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < proxyCandidates.Count; i++)
        {
            if (i > 0) sb.Append(" | ");
            sb.Append(proxyCandidates[i][0]);
            if (proxyCandidates[i][1].Length > 0) sb.Append("(").Append(proxyCandidates[i][1]).Append(")");
        }
        return sb.ToString();
    }

    static string HttpGetViaCurl(string url, bool denied)
    {
        foreach (string[] cand in proxyCandidates)
        {
            List<string> args = new List<string>();
            args.Add("-L"); args.Add("--fail"); args.Add("--silent"); args.Add("--show-error");
            args.Add("--max-time"); args.Add(cand[1].Length == 0 ? "20" : "12");
            args.Add("-H"); args.Add("User-Agent: MmgConsole");
            args.Add("-H"); args.Add("Accept: application/vnd.github+json");
            if (cand[1].Length == 0) { args.Add("--noproxy"); args.Add("*"); }
            else { args.Add("--proxy"); args.Add(cand[1]); }
            args.Add(url);
            try
            {
                int code = -1;
                string outp = Run("curl.exe", args.ToArray(), null, out code, 60000);
                if (code == 0 && outp != null && outp.Trim().Length > 0)
                {
                    netRoute = "curl 代发（" + cand[0] + "）";
                    if (denied) netRouteNote = "本程序联网被系统策略拒绝，已改用系统 curl 代发";
                    Diag("INFO", "网络", "curl 代发 " + cand[0] + " 成功，" + outp.Length + " 字符");
                    return outp;
                }
                lastNetError = "curl " + cand[0] + ": " + Truncate(Tail(outp, 2), 160);
                Diag("ERROR", "网络", "curl 代发 " + cand[0] + " 失败: " + Truncate(Tail(outp, 3), 300));
            }
            catch (Exception ex)
            {
                lastNetError = "curl " + cand[0] + ": " + ex.Message;
                Diag("ERROR", "网络", "curl 代发 " + cand[0] + " 异常: " + ex.Message);
            }
        }
        return null;
    }

    static string netRouteNote;

    static string RootMessage(Exception ex)
    {
        Exception e = ex;
        while (e.InnerException != null) e = e.InnerException;
        return e.Message;
    }

    static string JsonStringField(string json, string field)
    {
        if (json == null) return null;
        Match m = Regex.Match(json, "\"" + Regex.Escape(field) + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
        if (!m.Success) return null;
        return UnescapeJson(m.Groups[1].Value);
    }

    static string UnescapeJson(string s)
    {
        if (s == null) return null;
        StringBuilder sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c != '\\' || i + 1 >= s.Length) { sb.Append(c); continue; }
            char n = s[++i];
            switch (n)
            {
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case '"': sb.Append('"'); break;
                case '\\': sb.Append('\\'); break;
                case '/': sb.Append('/'); break;
                case 'u':
                    if (i + 4 < s.Length)
                    {
                        try
                        {
                            sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16));
                            i += 4;
                            break;
                        }
                        catch { }
                    }
                    sb.Append("\\u");
                    break;
                default: sb.Append(n); break;
            }
        }
        return sb.ToString();
    }

    static void PrintReleaseNotes(string version, string notes)
    {
        Console.WriteLine("  ── v" + version + " 更新说明 ────────────────────────");
        if (string.IsNullOrEmpty(notes) || notes.Trim().Length == 0)
        {
            Console.WriteLine("  （未取到文字说明，可到 GitHub Releases 页面查看）");
            Console.WriteLine("  ──────────────────────────────────────────────");
            return;
        }
        string[] lines = notes.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        const int MaxLines = 26;
        int shown = 0;
        bool blankPending = false;
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                if (shown > 0) blankPending = true;
                continue;
            }
            if (shown >= MaxLines)
            {
                Console.WriteLine("  ... 说明较长，其余请见 GitHub Releases");
                break;
            }
            if (blankPending) { Console.WriteLine(); blankPending = false; }
            line = line.Replace("**", "").Replace("`", "");
            if (Regex.IsMatch(line, "^#{1,6}"))
            {
                line = "▸ " + Regex.Replace(line, "^#{1,6}\\s*", "");
            }
            else if (Regex.IsMatch(line, "^[-*+]\\s"))
            {
                line = "   • " + line.Substring(2).Trim();
            }
            else if (Regex.IsMatch(line, "^\\d+[.)]\\s"))
            {
                line = "   " + line;
            }
            else
            {
                line = "  " + line;
            }
            Console.WriteLine(line);
            shown++;
        }
        Console.WriteLine("  ──────────────────────────────────────────────");
    }

    // ---------- 升级 ----------

    static bool Upgrade()
    {
        return Upgrade(null);
    }

    // knownTarget 非空表示用户已在 [3] 中看过更新说明并确认，跳过二次询问
    static bool Upgrade(string knownTarget)
    {
        StreamWriter logWriter = null;
        TextWriter originalOut = Console.Out;
        string logPath = null;
        try
        {
            try
            {
                if (!Directory.Exists(consoleLogDir)) Directory.CreateDirectory(consoleLogDir);
                logPath = Path.Combine(consoleLogDir, "upgrade-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
                logWriter = new StreamWriter(new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false));
                logWriter.AutoFlush = true;
                Console.SetOut(new TeeTextWriter(originalOut, logWriter));
            }
            catch { logWriter = null; logPath = null; }

            Console.WriteLine("[升级过程开始] " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            bool ok = UpgradeCore(knownTarget);
            Console.WriteLine("[升级过程结束] 结果=" + (ok ? "成功" : "中止/失败") + "  日志: " + (logPath ?? "(未记录)"));
            return ok;
        }
        finally
        {
            try { Console.SetOut(originalOut); } catch { }
            if (logWriter != null) { try { logWriter.Flush(); logWriter.Dispose(); } catch { } }
        }
    }

    // 升级前自动处理上游源码里的本地未提交改动（例如手工修 environment.py 的 Windows 环境变量补丁）：
    // 过去直接 merge --ff-only 会因本地改动与上游同文件冲突而中止。现在按
    // 备份补丁 → git stash → 快进 → git stash apply 的流程自动处理；
    // 升级全程确认成功后才 drop 暂存，失败/冲突/回滚时自动把补丁原样放回旧版本工作区。
    static bool upgradePatchStashed = false;
    static string upgradePatchBackup = null;

    static string TrackedDirtySummary()
    {
        try
        {
            int rc = -1;
            string outp = Run(gitExe, new string[] { "status", "--porcelain", "--untracked-files=no" }, projectDir, out rc, 30000);
            if (rc != 0 || string.IsNullOrEmpty(outp)) return null;
            List<string> names = new List<string>();
            foreach (string raw in outp.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.Length < 4) continue;
                string path = line.Substring(3).Trim();
                int arrow = path.IndexOf(" -> ", StringComparison.Ordinal);
                if (arrow >= 0) path = path.Substring(arrow + 4);
                if (path.Length >= 2 && path[0] == '"' && path[path.Length - 1] == '"') path = path.Substring(1, path.Length - 2);
                names.Add(path);
            }
            return names.Count == 0 ? null : string.Join("、", names.ToArray());
        }
        catch { return null; }
    }

    static string BackupLocalPatch(string stamp)
    {
        try
        {
            string dir = Path.Combine(Path.Combine(consoleDir, "_backups"), "local-patches");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            int rc = -1;
            string diff = Run(gitExe, new string[] { "diff", "--binary", "HEAD" }, projectDir, out rc, 60000);
            if (rc != 0) return null;
            string file = Path.Combine(dir, "local-patch-" + stamp + ".patch");
            File.WriteAllText(file, diff ?? "", new UTF8Encoding(false));
            return file;
        }
        catch { return null; }
    }

    static bool StashUpgradeLocalChanges()
    {
        upgradePatchStashed = false;
        upgradePatchBackup = null;
        string dirty = TrackedDirtySummary();
        if (dirty == null) return true;
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        Console.WriteLine("  检测到上游源码的本地未提交改动：" + dirty);
        upgradePatchBackup = BackupLocalPatch(stamp);
        if (upgradePatchBackup != null) Console.WriteLine("  已备份本地改动补丁到: " + upgradePatchBackup);
        int rc = -1;
        string outp = Run(gitExe, new string[] { "stash", "push", "-m", "mmg-console-auto-" + stamp }, projectDir, out rc, 60000);
        if (rc != 0)
        {
            Console.WriteLine("  暂存本地改动失败，升级中止：" + Truncate(outp, 200));
            return false;
        }
        upgradePatchStashed = true;
        Console.WriteLine("  已暂存本地改动，升级后会自动合并回新版本（冲突则回退并保留补丁）。");
        Diag("INFO", "升级", "已自动暂存本地改动: " + dirty);
        return true;
    }

    // 旧版本工作区下把暂存的本地补丁取回（stash pop：成功即清理该条 stash）
    static void RestoreUpgradePatchOnOldTree()
    {
        if (!upgradePatchStashed) return;
        int rc = -1;
        string outp = Run(gitExe, new string[] { "stash", "pop" }, projectDir, out rc, 60000);
        if (rc == 0)
        {
            upgradePatchStashed = false;
            Console.WriteLine("  本地补丁已恢复到工作区。");
        }
        else
        {
            Console.WriteLine("  取回本地补丁失败，补丁仍保留在 git stash 与备份文件中" +
                              (upgradePatchBackup != null ? "：" + upgradePatchBackup : "") + "（" + Truncate(outp, 160) + "）");
            Diag("WARN", "升级", "取回本地补丁失败: " + Truncate(outp, 200));
        }
    }

    static void DropUpgradePatchStash()
    {
        if (!upgradePatchStashed) return;
        int rc = -1;
        Run(gitExe, new string[] { "stash", "drop" }, projectDir, out rc, 60000);
        if (rc == 0)
        {
            Console.WriteLine("  本地补丁已并入新版本工作区（暂存记录已清理，备份文件: " + (upgradePatchBackup ?? "无") + "）");
            Diag("INFO", "升级", "本地补丁自动合并成功，stash 已清理");
        }
        else
        {
            Console.WriteLine("  清理补丁暂存记录失败（不影响运行），可稍后手动 git stash drop；备份文件: " + (upgradePatchBackup ?? "无"));
        }
        upgradePatchStashed = false;
    }

    static bool UpgradeCore(string knownTarget)
    {
        DiagSep("升级流程");
        currentVersion = ReadCurrentVersion();
        string latest;
        bool preConfirmed = !string.IsNullOrEmpty(knownTarget);
        if (preConfirmed)
        {
            latest = knownTarget;
        }
        else
        {
            latest = CheckLatestTag();
            if (latest == null)
            {
                Console.WriteLine("  检查失败：无法访问发布源（绿色版查 PyPI，源码版查 GitHub），升级中止。");
                return false;
            }
        }
        Console.WriteLine("  当前版本: " + currentVersion + "    最新版本: " + latest);
        Diag("INFO", "升级", currentVersion + " → " + latest + "（模式: " + (HasRepo() ? "git 标签" : "PyPI") + "）");
        if (currentVersion != "(未知)" && CompareVersion(latest, currentVersion) <= 0)
        {
            Console.WriteLine("  已是最新版本，无需升级。");
            return true;
        }
        if (preConfirmed)
        {
            Console.WriteLine("  已确认升级到 v" + latest + "，开始执行。");
        }
        else
        {
            Console.WriteLine();
            PrintReleaseNotes(latest, FetchReleaseNotes(latest, currentVersion));
            Console.WriteLine();
            Console.Write("  确认升级到 v" + latest + "？升级会停服并备份数据。(y/N): ");
            string answer = (Console.ReadLine() ?? "").Trim().ToLowerInvariant();
            if (answer != "y" && answer != "yes") { Console.WriteLine("  已取消，未做任何改动。"); return false; }
        }

        int rc0 = -1;
        string oldHead = null;
        bool greenMode = !HasRepo();
        if (!greenMode)
        {
            oldHead = Run(gitExe, new string[] { "rev-parse", "HEAD" }, projectDir, out rc0, 20000);
            if (oldHead == null || rc0 != 0) { Console.WriteLine("  读取当前提交失败，升级中止。"); return false; }
            oldHead = oldHead.Trim();
        }

        string oldVersion = currentVersion;
        StopService();

        string backup = BackupData();
        if (backup == null)
        {
            Console.WriteLine("  备份失败，已中止升级（服务未重启）。请检查磁盘空间与权限。");
            return false;
        }
        Console.WriteLine("  数据已备份到: " + backup);

        if (greenMode)
        {
            // 绿色版：没有源码仓库，直接用 PyPI 上的新版本覆盖安装
            Console.WriteLine();
            Console.WriteLine("  绿色版模式：从 PyPI 安装 v" + latest + " ...");
            if (!ReinstallTool(latest))
            {
                Console.WriteLine("  安装新版本失败，恢复原版本 v" + oldVersion + " ...");
                if (oldVersion != "(未知)") ReinstallTool(oldVersion);
                StartService();
                return false;
            }
            currentVersion = ReadCurrentVersion();
            Console.WriteLine("  工具版本已更新为: " + currentVersion);
            if (!StartService())
            {
                Console.WriteLine("  启动失败，回退到原版本 v" + oldVersion + " ...");
                if (oldVersion != "(未知)") ReinstallTool(oldVersion);
                RestoreData(backup);
                StartService();
                return false;
            }
            Console.WriteLine();
            Console.WriteLine("  升级完成：" + currentVersion + "  备份: " + backup);
            return true;
        }

        Console.WriteLine();
        Console.WriteLine("  撤回本地覆盖层（favicon）...");
        RevertOverlay();
        if (!StashUpgradeLocalChanges())
        {
            ApplyOverlay();
            StartService();
            return false;
        }
        Console.WriteLine("  拉取标签 ...");
        int rc1 = -1;
        string fetchOut = Run(gitExe, new string[] { "fetch", "--tags", "--prune", "origin" }, projectDir, out rc1, 120000);
        if (rc1 != 0)
        {
            Console.WriteLine("  git fetch 失败：" + Truncate(fetchOut, 300));
            RestoreUpgradePatchOnOldTree();
            ApplyOverlay();
            StartService();
            return false;
        }

        Console.WriteLine("  快进到 v" + latest + " ...");
        int rc2 = -1;
        string mergeOut = Run(gitExe, new string[] { "merge", "--ff-only", "v" + latest }, projectDir, out rc2, 60000);
        if (rc2 != 0)
        {
            Console.WriteLine("  快进失败（可能有本地改动或分支分叉）：" + Truncate(mergeOut, 300));
            RestoreUpgradePatchOnOldTree();
            ApplyOverlay();
            Console.WriteLine("  服务按原版本重新启动。");
            StartService();
            return false;
        }

        if (upgradePatchStashed)
        {
            Console.WriteLine("  合并本地补丁到 v" + latest + " ...");
            int rcAp = -1;
            string apOut = Run(gitExe, new string[] { "stash", "apply" }, projectDir, out rcAp, 60000);
            if (rcAp != 0)
            {
                Console.WriteLine("  本地补丁与 v" + latest + " 冲突，无法自动合并：" + Truncate(apOut, 300));
                Console.WriteLine("  升级中止：恢复原版本 v" + oldVersion + " 并取回本地补丁 ...");
                Diag("WARN", "升级", "本地补丁与 v" + latest + " 冲突，回退到 " + oldVersion);
                int rcR = -1;
                Run(gitExe, new string[] { "reset", "--hard", oldHead }, projectDir, out rcR, 60000);
                RestoreUpgradePatchOnOldTree();
                ReinstallTool();
                ApplyOverlay();
                currentVersion = ReadCurrentVersion();
                StartService();
                Console.WriteLine("  已回到 v" + currentVersion + "，本地补丁备份: " + (upgradePatchBackup ?? "(无)"));
                return false;
            }
            Console.WriteLine("  本地补丁已自动合并到新版本（升级确认成功后清理暂存）。");
        }

        if (!ReinstallTool()) { Rollback(oldHead, backup); return false; }
        ApplyOverlay();

        currentVersion = ReadCurrentVersion();
        Console.WriteLine("  工具版本已更新为: " + currentVersion);
        if (!StartService())
        {
            Console.WriteLine("  启动失败，正在回滚 ...");
            Diag("ERROR", "升级", "升级后启动失败，触发回滚");
            Rollback(oldHead, backup);
            return false;
        }
        Console.WriteLine();
        if (upgradePatchStashed) DropUpgradePatchStash();
        Console.WriteLine("  升级完成：" + currentVersion + "  备份: " + backup);
        return true;
    }

    // ---------- 本地覆盖层 overlay（favicon 等非上游定制：升级前撤、升级后套） ----------
    // 上游仓库保持纯净（git 历史里没有我们的提交），源码版升级走 merge --ff-only 永远能快进；
    // 图标文件放在 consoleDir\overlay，本方法负责幂等地拷进仓库 static 并给 index.html 注入 <link>。
    static readonly string[] OverlayIcons = new string[] { "favicon.ico", "favicon-16x16.png", "favicon-32x32.png", "apple-touch-icon.png" };
    const string OverlayMarker = "favicon-32x32.png";
    const string OverlayLinks = "<link rel=\"icon\" href=\"/favicon.ico\" type=\"image/x-icon\"><link rel=\"icon\" type=\"image/png\" sizes=\"32x32\" href=\"/favicon-32x32.png\"><link rel=\"icon\" type=\"image/png\" sizes=\"16x16\" href=\"/favicon-16x16.png\"><link rel=\"apple-touch-icon\" sizes=\"180x180\" href=\"/apple-touch-icon.png\">";
    const string IndexHtmlRel = "src\\mcp_manager\\static\\index.html";

    static string OverlayDir()
    {
        string a = Path.Combine(consoleDir, "overlay");
        if (Directory.Exists(a)) return a;
        string b = Path.Combine(consoleDir, "deploy\\windows\\overlay");
        if (Directory.Exists(b)) return b;
        return a;
    }

    static bool OverlayAvailable()
    {
        return File.Exists(Path.Combine(OverlayDir(), "favicon.ico"));
    }

    // 幂等套用：overlay 图标拷进仓库 static，并确保 index.html 的 head 里有 4 条 <link>
    static void ApplyOverlay()
    {
        if (!OverlayAvailable()) return;
        try
        {
            string staticDir = Path.Combine(projectDir, "src\\mcp_manager\\static");
            if (!Directory.Exists(staticDir)) return;
            bool changed = false;
            foreach (string name in OverlayIcons)
            {
                string src = Path.Combine(OverlayDir(), name);
                string dst = Path.Combine(staticDir, name);
                if (!File.Exists(src)) continue;
                byte[] sb = File.ReadAllBytes(src);
                bool same = false;
                try { same = File.Exists(dst) && FilesEqual(dst, sb); } catch { }
                if (!same) { File.WriteAllBytes(dst, sb); changed = true; }
            }
            string index = Path.Combine(projectDir, IndexHtmlRel);
            if (File.Exists(index))
            {
                string html = File.ReadAllText(index, Encoding.UTF8);
                if (html.IndexOf(OverlayMarker, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    Match m = Regex.Match(html, "<title>.*?</title>", RegexOptions.Singleline);
                    if (m.Success) html = html.Insert(m.Index + m.Length, OverlayLinks);
                    else html = html.Replace("<head>", "<head>" + OverlayLinks);
                    File.WriteAllText(index, html, new UTF8Encoding(false));
                    changed = true;
                    Diag("INFO", "覆盖层", "已向 index.html 注入 favicon 链接");
                }
            }
            if (changed) Diag("INFO", "覆盖层", "已套用本地覆盖层（图标 " + OverlayIcons.Length + " 个 + index.html）");
        }
        catch (Exception ex) { Diag("WARN", "覆盖层", "套用失败: " + ex.Message); }
    }

    static bool FilesEqual(string path, byte[] data)
    {
        try
        {
            FileInfo fi = new FileInfo(path);
            if (!fi.Exists || fi.Length != data.Length) return false;
            byte[] cur = File.ReadAllBytes(path);
            for (int i = 0; i < cur.Length; i++) if (cur[i] != data[i]) return false;
            return true;
        }
        catch { return false; }
    }

    // 升级前彻底撤回 overlay：跟踪文件（index.html 等）用 checkout 还原，
    // 未跟踪的 overlay 图标直接移除（上游 v1.8.6+ 自带 favicon.ico，留着未跟踪同名文件会让 merge --ff-only 报错）
    static void RevertOverlay()
    {
        try
        {
            if (!Directory.Exists(Path.Combine(projectDir, ".git"))) return;
            int rc = -1;
            Run(gitExe, new string[] { "checkout", "--", IndexHtmlRel.Replace('\\', '/') }, projectDir, out rc, 20000);
            if (rc == 0) Diag("INFO", "覆盖层", "已还原 index.html（升级前撤回 overlay）");
            string staticDir = Path.Combine(projectDir, "src\\mcp_manager\\static");
            foreach (string name in OverlayIcons)
            {
                string rel = "src/mcp_manager/static/" + name;
                int rcTrack = -1;
                Run(gitExe, new string[] { "ls-files", "--error-unmatch", "--", rel }, projectDir, out rcTrack, 15000);
                if (rcTrack == 0)
                {
                    int rcCo = -1;
                    Run(gitExe, new string[] { "checkout", "--", rel }, projectDir, out rcCo, 20000);
                    if (rcCo == 0) Diag("INFO", "覆盖层", "已还原上游跟踪的图标: " + name);
                }
                else
                {
                    string abs = Path.Combine(staticDir, name);
                    if (File.Exists(abs))
                    {
                        File.Delete(abs);
                        Diag("INFO", "覆盖层", "升级前移除未跟踪的 overlay 图标: " + name);
                    }
                }
            }
        }
        catch (Exception ex) { Diag("WARN", "覆盖层", "还原失败: " + ex.Message); }
    }

    static bool ReinstallTool()
    {
        return ReinstallTool(null);
    }

    // version 为 null 表示按当前位置重装（源码版=editable 当前目录，绿色版=PyPI 最新）
    static bool ReinstallTool(string version)
    {
        bool ok = ReinstallToolCore(version);
        if (ok)
        {
            // 重装后 mmg.exe 可能落到了另一处（venv ↔ ~\.local\bin），版本缓存也需作废
            mmgVersionCache.Clear();
            MmgOk();
            currentVersion = ReadCurrentVersion();
        }
        return ok;
    }

    static bool ReinstallToolCore(string version)
    {
        if (Environment.GetEnvironmentVariable("MMG_SKIP_REINSTALL") == "1")
        {
            Console.WriteLine("  [跳过服务端重装：检测到 MMG_SKIP_REINSTALL=1，仅验证源码落盘]");
            return true;
        }
        if (!HasRepo())
        {
            Console.WriteLine("  绿色版：从 PyPI 重装" + (version == null ? "最新版" : " v" + version) + " ...");
            if (InstallGatewayWithRetry(version)) return true;
            Console.WriteLine("  uv 路线失败，改用 venv + pip ...");
            return InstallViaVenv(version);
        }
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            Console.WriteLine("  重装工具（第 " + attempt + " 次）...");
            int code = -1;
            string outText = Run(uvExe, new string[] { "tool", "install", "--editable", projectDir, "--python", "3.13", "--force" },
                                projectDir, out code, 300000);
            if (code == 0)
            {
                Console.WriteLine("  " + Tail(outText, 3).Replace("\n", "\n  "));
                return true;
            }
            Console.WriteLine("  本轮重装失败：" + Tail(outText, 8).Replace("\n", "\n  "));
            if (attempt < 3)
            {
                Console.WriteLine("  可能被残留进程占用，等待 5 秒后重试 ...");
                Thread.Sleep(5000);
            }
        }
        return false;
    }

    static void Rollback(string oldHead, string backup)
    {
        Console.WriteLine();
        Console.WriteLine("  回滚到升级前提交 " + oldHead.Substring(0, Math.Min(8, oldHead.Length)) + " ...");
        int rc = -1;
        Run(gitExe, new string[] { "reset", "--hard", oldHead }, projectDir, out rc, 60000);
        RestoreUpgradePatchOnOldTree();
        ReinstallTool();
        ApplyOverlay();
        currentVersion = ReadCurrentVersion();
        Console.WriteLine("  代码已回到 " + currentVersion + "，正在还原升级前的数据 ...");
        RestoreData(backup);
        if (StartService())
        {
            Console.WriteLine("  回滚完成：" + currentVersion + "（数据库与配置已还原为升级前状态）");
            Diag("WARN", "升级", "回滚完成，版本回到 " + currentVersion);
            Console.WriteLine("  数据备份仍保留在: " + backup);
        }
        else
        {
            Console.WriteLine("  回滚后仍启动失败，请手动检查 data\\logs\\console 下最新日志。");
            Diag("FATAL", "升级", "回滚后仍启动失败，需人工介入；诊断日志 " + diagLogPath);
        }
    }

    // 用备份覆盖 data，保证数据库迁移版本与回滚后的代码一致
    static void RestoreData(string backup)
    {
        if (backup == null || !Directory.Exists(backup))
        {
            Console.WriteLine("  未找到数据备份，跳过数据还原（库可能停留在新版本迁移上）。");
            return;
        }
        try
        {
            bool hasDb = File.Exists(Path.Combine(backup, "mcp-manager.sqlite"));
            if (hasDb)
            {
                // 先删主库与 WAL/SHM，避免旧库文件残留的 WAL 与新库错配
                string[] trio = new string[] { "mcp-manager.sqlite", "mcp-manager.sqlite-wal", "mcp-manager.sqlite-shm" };
                foreach (string name in trio)
                {
                    try
                    {
                        string target = Path.Combine(dataDir, name);
                        if (File.Exists(target)) File.Delete(target);
                    }
                    catch (Exception ex) { Console.WriteLine("  警告：无法删除 " + name + "：" + ex.Message); }
                }
            }
            CopyDir(backup, dataDir);
            if (hasDb)
            {
                long want = new FileInfo(Path.Combine(backup, "mcp-manager.sqlite")).Length;
                long got = new FileInfo(Path.Combine(dataDir, "mcp-manager.sqlite")).Length;
                if (want != got)
                {
                    Console.WriteLine("  警告：数据库还原后大小不一致（" + got + " != " + want + "），请手动核对。");
                    return;
                }
            }
            Console.WriteLine("  数据已还原: " + dataDir);
        }
        catch (Exception ex)
        {
            Console.WriteLine("  数据还原异常: " + ex.Message);
            Console.WriteLine("  可手动把 " + backup + " 整个目录覆盖回 data 后再启动。");
        }
    }

    static string BackupData()
    {
        try
        {
            string repoParent = Directory.GetParent(projectDir).FullName;
            string backupsRoot = Path.Combine(repoParent, "_backups");
            if (!Directory.Exists(backupsRoot)) Directory.CreateDirectory(backupsRoot);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string dest = Path.Combine(backupsRoot, "mcp-manager-gateway-data-" + stamp + "-pre" + currentVersion.Replace(".", ""));
            CopyDir(dataDir, dest);
            return dest;
        }
        catch (Exception ex)
        {
            Console.WriteLine("  备份异常: " + ex.Message);
            return null;
        }
    }

    static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (string entry in Directory.GetFiles(src))
        {
            try { File.Copy(entry, Path.Combine(dst, Path.GetFileName(entry)), true); } catch { }
        }
        foreach (string entry in Directory.GetDirectories(src))
        {
            CopyDir(entry, Path.Combine(dst, Path.GetFileName(entry)));
        }
    }

    // ---------- 启停 ----------

    // 启动重试：uv 重建工具环境后，新落地的 .pyd/DLL 可能被杀软实时防护独占扫描，
    // 表现为 ImportError: DLL load failed while importing _processors_cy:
    // 另一个程序正在使用此文件，进程无法访问。该锁几秒即释放，退避重试通常一次就过。
    const int StartAttempts = 3;
    const int StartRetryDelaySec = 6;

    // 通过 mmg-daemon.ps1 分离启动服务。
    // 关键在"分离"：Process.Start 拉起的子进程会继承本控制台的控制台窗口，
    // 用户直接点 X 关窗口时，Windows 会把整棵进程树一起收掉（历史故障：
    // 22:53:33 IOException 管道另一端无进程，随后服务消失）。
    // 这里改用 WMI Win32_Process.Create 启动 ps1，进程挂在 WmiPrvSE 下、不继承本控制台，
    // 关窗口不影响服务；守护脚本再负责崩溃重启。
    static bool StartViaDaemon()
    {
        string script = DaemonScript();
        string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                                 "WindowsPowerShell\\v1.0\\powershell.exe");
        if (!File.Exists(ps)) ps = "powershell.exe";

        // 已有守护在跑（例如上次会话留下的），不用再拉一个，等它把服务顶起来即可
        int existing = ReadDaemonPid();
        bool daemonAlive = existing > 0 && ProcessExists(existing);
        if (daemonAlive)
        {
            Diag("INFO", "启动", "已有守护进程 PID " + existing + "，等待其拉起服务");
            Console.WriteLine("  已有守护进程在运行（PID " + existing + "），等待它拉起服务 ...");
        }
        else
        {
            // 绿色版没有 .env，光靠脚本默认值会把数据目录落到 ~\.mcp-manager；
            // 这里把控制台算出来的生效配置直接传进去，两边看的是同一份数据。
            string cmdline = "\"" + ps + "\" -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" +
                             script + "\" -DataDir \"" + dataDir + "\" -Port " + port +
                             " -MmgExe \"" + mmgPath + "\"";
            DiagSep("通过守护进程启动服务");
            Diag("INFO", "启动", "守护命令行: " + cmdline);
            int daemonPid = 0;
            try
            {
                using (ManagementClass mc = new ManagementClass("Win32_Process"))
                using (ManagementBaseObject inParams = mc.GetMethodParameters("Create"))
                {
                    inParams["CommandLine"] = cmdline;
                    inParams["CurrentDirectory"] = consoleDir;
                    using (ManagementBaseObject outParams = mc.InvokeMethod("Create", inParams, null))
                    {
                        uint ret = Convert.ToUInt32(outParams["ReturnValue"]);
                        if (ret != 0)
                        {
                            Diag("ERROR", "启动", "WMI 创建守护进程失败，ReturnValue=" + ret);
                            return false;
                        }
                        daemonPid = Convert.ToInt32(outParams["ProcessId"]);
                    }
                }
            }
            catch (Exception ex)
            {
                Diag("ERROR", "启动", "WMI 创建守护进程异常: " + ex.Message);
                return false;
            }
            Diag("INFO", "启动", "守护进程已创建 PID " + daemonPid + "（分离运行，不随控制台退出）");
            Console.WriteLine("  已通过守护进程拉起服务（守护 PID " + daemonPid + "，独立于控制台，关闭本窗口不影响服务）");
        }

        Stopwatch sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 120000)
        {
            Thread.Sleep(500);
            if (IsPortOpen() && HealthOk())
            {
                Console.WriteLine("  启动成功  用时 " + (sw.ElapsedMilliseconds / 1000.0).ToString("0.0") + " 秒  →  " + publicUrl);
                Diag("INFO", "启动", "守护模式就绪，用时 " + sw.ElapsedMilliseconds + "ms，监听 PID " + Join(ListenerPids()) +
                                   "，服务输出 " + Path.Combine(homeDir, "mmg-serve.out.log"));
                PrintStatus();
                return true;
            }
            Console.Write("\r  等待就绪 ... " + (sw.ElapsedMilliseconds / 1000) + " 秒     ");
        }
        Console.Write("\r" + new string(' ', 40) + "\r");
        Console.WriteLine("  等待 120 秒仍未就绪，守护日志: " + Path.Combine(homeDir, "daemon.log"));
        Diag("WARN", "启动", "守护模式 120 秒未就绪，端口通=" + IsPortOpen());
        ShowLogTail(Path.Combine(homeDir, "mmg-serve.err.log"));
        return false;
    }

    static bool StartService()
    {
        Console.WriteLine();
        // 启动即代表"希望服务运行"，清掉上一次停止时留给守护进程的标记
        try
        {
            if (File.Exists(stopFlagPath))
            {
                File.Delete(stopFlagPath);
                Console.WriteLine("  已清除上次留下的守护停止标记。");
            }
        }
        catch { }
        if (IsPortOpen() || ListenerPids().Length > 0)
        {
            Console.WriteLine("  服务已经在运行，无需重复启动。");
            PrintStatus();
            return true;
        }
        // 上游源码缺失检测：没装 mcp-manager-gateway 源码时先提示并可直接安装，
        // 避免拿旧版 venv/PyPI 网关去起服务，或 uv editable 指向已删除目录时启动失败。
        MmgOk();
        if (!HasRepo())
        {
            Console.WriteLine("  [检测] 上游源码未安装: " + projectDir + " 不存在。");
            if (mmgBrokenNote != null) Console.WriteLine("  注意: " + mmgBrokenNote + "。");
            Console.WriteLine("  当前可用网关: " + mmgPath + "（版本 " + currentVersion + "）");
            Console.WriteLine("  建议先下载安装上游 mcp-manager-gateway 最新版源码（约几 MB，需联网），再启动服务。");
            Console.Write("  现在下载并安装上游源码？(Y/n): ");
            string ans = Console.ReadLine();
            if (ans == null) ans = "y";
            ans = ans.Trim().ToLowerInvariant();
            if (ans != "n" && ans != "no")
            {
                Console.WriteLine();
                if (!InstallUpstreamSource(false))
                {
                    Console.WriteLine();
                    Console.WriteLine("  上游源码安装失败，服务未启动。请检查网络后按 D 重试；");
                    Console.WriteLine("  若仍要用现有版本（" + currentVersion + "）启动，请再按 [1] 并选择 n。");
                    return false;
                }
                Console.WriteLine();
            }
            else
            {
                Console.WriteLine("  已跳过上游源码安装，将使用现有版本启动（缺少源码时升级与覆盖层不可用）。");
            }
        }
        if (!MmgOk())
        {
            Console.WriteLine("  找不到 mmg.exe: " + mmgPath);
            List<string> probs = EnvProblems(true);
            if (probs.Count > 0)
            {
                Console.WriteLine("  运行环境还没准备好，缺少: " + string.Join("、", probs.ToArray()));
                Console.WriteLine("  回到菜单按 [6] 可检测并一键安装（uv → Python 3.13 → mmg，uv 被拦时自动改走 venv + pip）。");
            }
            Console.WriteLine("  手动命令: uv tool install mcp-manager-gateway --python 3.13");
            Console.WriteLine("  若 uv 报 os error 10013 / tunnel error，改用 pip：");
            Console.WriteLine("    python -m venv %USERPROFILE%\\.mcp-manager\\venv");
            Console.WriteLine("    %USERPROFILE%\\.mcp-manager\\venv\\Scripts\\python -m pip install mcp-manager-gateway");
            return false;
        }
        try { if (!Directory.Exists(homeDir)) Directory.CreateDirectory(homeDir); } catch { }

        // 首选走守护进程启动：服务不挂在控制台的控制台上，关掉本窗口不会连带杀死服务，
        // 还额外得到崩溃自动重拉。守护脚本缺失（极简部署）时降级为直接启动。
        if (File.Exists(DaemonScript()))
        {
            if (StartViaDaemon()) return true;
            Console.WriteLine("  守护方式启动未成功，改用直接启动 ...");
            Diag("WARN", "启动", "守护方式未成功，降级为直接启动");
        }
        else
        {
            Diag("WARN", "启动", "找不到守护脚本 " + DaemonScript() + "，改用直接启动");
        }

        for (int attempt = 1; attempt <= StartAttempts; attempt++)
        {
            if (attempt > 1)
            {
                if (IsPortOpen() || ListenerPids().Length > 0)
                {
                    Console.WriteLine("  服务已在后台就绪，无需继续重试。");
                    PrintStatus();
                    return true;
                }
                Console.WriteLine("  第 " + (attempt - 1) + " 次启动失败，等待 " + StartRetryDelaySec +
                                  " 秒后重试（第 " + attempt + "/" + StartAttempts + " 次）...");
                for (int s = StartRetryDelaySec; s > 0; s--)
                {
                    Console.Write("\r  重试倒计时 " + s + " 秒 ...   ");
                    Thread.Sleep(1000);
                }
                Console.Write("\r" + new string(' ', 40) + "\r");
                if (IsPortOpen() || ListenerPids().Length > 0)
                {
                    Console.WriteLine("  服务已在后台就绪，无需继续重试。");
                    PrintStatus();
                    return true;
                }
            }

            string logPath;
            int state = StartServiceOnce(attempt, out logPath);
            if (state == 0) return true;
            if (state == 1) { PrintStatus(); return true; }
            if (state == 2) continue;
            if (state == 3)
            {
                Console.WriteLine("  已放弃重试（进程仍在运行但健康检查未过，避免重复拉起）。");
                return false;
            }
            return false;
        }

        Console.WriteLine("  连续 " + StartAttempts + " 次启动均失败。");
        Console.WriteLine("  若上面日志是 \"DLL load failed while importing ...\" 或 \"另一个程序正在使用此文件\"，");
        Console.WriteLine("  说明杀软实时防护在独占扫描刚重建的 site-packages：");
        Console.WriteLine("    把 " + projectDir + " 与 %APPDATA%\\uv\\tools 加入 360/Defender 白名单后重试。");
        return false;
    }

    // 返回值：0=就绪 1=已在运行 2=进程崩溃(可重试) 3=超时(进程仍在) 4=致命(拉不起来)
    static int StartServiceOnce(int attempt, out string logPathOut)
    {
        logPathOut = null;

        SetEnv("HOST", host);
        SetEnv("PORT", port);
        SetEnv("PUBLIC_URL", publicUrl);
        if (cfg.ContainsKey("DATA_DIR")) SetEnv("DATA_DIR", dataDir);   // 用校正后的路径，避免指向本机不存在的盘
        if (cfg.ContainsKey("DATABASE_URL")) SetEnv("DATABASE_URL", cfg["DATABASE_URL"]);
        if (cfg.ContainsKey("COOKIE_SECURE")) SetEnv("COOKIE_SECURE", cfg["COOKIE_SECURE"]);
        SetEnv("MCP_MANAGER_HOME", homeDir);

        // 让 python 的 stderr 用 UTF-8 输出，否则 traceback 里的中文在日志里是乱码
        SetEnv("PYTHONIOENCODING", "utf-8");

        string logPath = null;
        try
        {
            if (!Directory.Exists(consoleLogDir)) Directory.CreateDirectory(consoleLogDir);
            logPath = Path.Combine(consoleLogDir, "mmg-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") +
                                   (attempt > 1 ? "-retry" + attempt : "") + ".log");
        }
        catch { logPath = null; }
        logPathOut = logPath;

        Console.WriteLine(attempt > 1
            ? "  正在启动 mmg serve（第 " + attempt + " 次）..."
            : "  正在启动 mmg serve ...");
        DiagSep("启动服务 第 " + attempt + "/" + StartAttempts + " 次");
        Diag("INFO", "启动", "mmg=" + mmgPath + "  cwd=" + homeDir + "  " + host + ":" + port + "  DATA_DIR=" + dataDir);
        Diag("INFO", "启动", "服务日志将写入 " + (logPath ?? "(不可写，改为直接拉起)"));

        // 关键：服务的 stdout/stderr 用文件重定向，绝不接成控制台自己的管道。
        // 否则控制台一退出，管道断开，服务写日志时直接崩掉（表现为退出控制台后服务莫名消失）。
        // 走 cmd 的命令行而不是 .cmd 脚本：命令行由 CreateProcessW 传 Unicode，
        // 中文路径（D:\doubao测试\...）不会被 cmd 按 GBK 读成乱码。
        ProcessStartInfo psi;
        if (logPath != null)
        {
            string inner = "\"" + mmgPath + "\" serve 1>>\"" + logPath + "\" 2>&1";
            psi = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
                                       "/c \"" + inner + "\"");
            psi.WindowStyle = ProcessWindowStyle.Hidden;
        }
        else
        {
            psi = new ProcessStartInfo(mmgPath, "serve");
        }
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.WorkingDirectory = homeDir;

        Process child = null;
        try
        {
            child = Process.Start(psi);
            Console.WriteLine("  已拉起进程 PID " + child.Id +
                              (logPath != null ? "（日志重定向到文件，退出控制台后服务继续运行）" : ""));
        }
        catch (Exception ex)
        {
            Console.WriteLine("  启动失败: " + ex.Message);
            CloseConsoleLog();
            return 4;
        }

        Stopwatch sw = Stopwatch.StartNew();
        bool ready = false;
        while (sw.ElapsedMilliseconds < 120000)
        {
            Thread.Sleep(400);
            if (IsPortOpen() && HealthOk()) { ready = true; break; }
            if (child.HasExited && !IsPortOpen()) break;
            Console.Write("\r  等待就绪 ... " + (sw.ElapsedMilliseconds / 1000) + " 秒     ");
        }
        Console.Write("\r" + new string(' ', 40) + "\r");

        if (ready)
        {
            Console.WriteLine("  启动成功  用时 " + (sw.ElapsedMilliseconds / 1000.0).ToString("0.0") + " 秒  →  " + publicUrl);
            Diag("INFO", "启动", "就绪，用时 " + sw.ElapsedMilliseconds + "ms，监听 PID " + Join(ListenerPids()) + "，日志 " + logPath);
            PrintStatus();
            CloseConsoleLog();
            return 0;
        }

        if (child.HasExited)
        {
            int exitCode = -1;
            try { exitCode = child.ExitCode; } catch { }
            Console.WriteLine("  启动失败：mmg 进程已退出（退出码 " + exitCode + "）。");
            Diag("ERROR", "启动", "mmg 进程退出，退出码 " + exitCode + "，日志 " + logPath);
            string tailText = ReadLogSafe(logPath);
            if (tailText != null) Diag("ERROR", "启动", "服务日志尾部:\n" + Tail(tailText, 20));
            ShowLogTail(logPath);
            string text = ReadLogSafe(logPath);
            CloseConsoleLog();
            if (ContainsFileLockSignature(text))
            {
                Console.WriteLine("  诊断：这是 DLL/文件被占用导致的导入失败（杀软实时防护窗口），属瞬时故障。");
                Diag("WARN", "启动", "命中文件占用/DLL 导入失败特征，判为杀软瞬时故障");
            }
            return 2;
        }

        Console.WriteLine("  等待 120 秒仍未见 /healthz 通过，进程仍在运行。");
        Diag("WARN", "启动", "120 秒超时，进程仍在，端口通=" + IsPortOpen());
        if (IsPortOpen()) Console.WriteLine("  端口已通，但健康检查未通过，可稍后按 R 刷新。");
        ShowLogTail(logPath);
        CloseConsoleLog();
        return 3;
    }

    // 识别"文件被另一进程占用"这一类瞬时故障（ASCII 关键字，不受日志中文乱码影响）
    static bool ContainsFileLockSignature(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        if (text.IndexOf("DLL load failed", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (text.IndexOf("另一个程序正在使用此文件", StringComparison.Ordinal) >= 0) return true;
        if (text.IndexOf("being used by another process", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (text.IndexOf("WinError 32", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    static string ReadLogSafe(string logPath)
    {
        if (logPath == null || !File.Exists(logPath)) return null;
        try { return File.ReadAllText(logPath, Encoding.UTF8); } catch { return null; }
    }

    static void OnOutput(object sender, DataReceivedEventArgs e)
    {
        if (e.Data == null) return;
        lock (logLock)
        {
            if (consoleLog == null) return;
            try { consoleLog.WriteLine(e.Data); } catch { }
        }
    }

    static void CloseConsoleLog()
    {
        lock (logLock)
        {
            if (consoleLog != null) { try { consoleLog.Flush(); consoleLog.Dispose(); } catch { } consoleLog = null; }
        }
    }

    static void ShowLogTail(string logPath)
    {
        if (logPath == null || !File.Exists(logPath)) return;
        Console.WriteLine("  本次启动日志: " + logPath);
        try
        {
            string[] lines = File.ReadAllLines(logPath, Encoding.UTF8);
            int from = Math.Max(0, lines.Length - 12);
            Console.WriteLine("  ---- 日志末尾 ----");
            for (int i = from; i < lines.Length; i++) Console.WriteLine("  " + lines[i]);
            Console.WriteLine("  ------------------");
        }
        catch { }
    }

    // 启动 / 重启：服务未运行 → 走 [1] 启动；服务已运行 → 走重启（[2] 停止后再 [1] 启动）。
        // 合并成同一个入口后，菜单里不再单独占用一项，且两条路径必然选中同一个 mmg。
        static bool StartOrRestartService()
        {
            if (IsPortOpen() || ListenerPids().Length > 0)
            {
                Console.WriteLine();
                Console.WriteLine("  服务已在运行，执行重启（先停止再重新启动）...");
                return RestartService();
            }
            return StartService();
        }

        // 重启 = 停止 + 启动：完全复用 [2] StopService 与 [1] StartService 的同两条路径
    // （包括启动前的上游源码检测提示、守护进程拉起、重试与健康检查），不另写一套启动逻辑。
    static bool RestartService()
    {
        DiagSep("重启服务");
        Console.WriteLine();
        Console.WriteLine("  [重启] 先停止当前服务 ...");
        if (!StopService())
        {
            Console.WriteLine("  停止未完成（端口仍被占用），重启中止。请处理占用后重试。");
            return false;
        }
        Console.WriteLine();
        Console.WriteLine("  [重启] 重新启动服务 ...");
        return StartService();
    }

    static bool StopService()
    {
        bool any = false;
        Console.WriteLine();
        // 先落"用户主动停止"标记：万守护进程没被一起杀掉，也不会把服务重新拉起
        try
        {
            File.WriteAllText(stopFlagPath, DateTime.Now.ToString("o"));
            Console.WriteLine("  已写入守护停止标记（守护进程不会自动重启服务）。");
        }
        catch (Exception ex) { Console.WriteLine("  写入守护停止标记失败: " + ex.Message); }
        int daemon = ReadDaemonPid();
        if (daemon > 0 && ProcessExists(daemon))
        {
            Console.WriteLine("  停止守护进程 PID " + daemon);
            KillTree(daemon);
            any = true;
        }
        foreach (int pid in ProcessesByName("mmg.exe"))
        {
            Console.WriteLine("  停止 mmg.exe PID " + pid);
            Diag("INFO", "停止", "KillTree mmg.exe PID " + pid);
            KillTree(pid);
            any = true;
        }
        foreach (int pid in ListenerPids())
        {
            Console.WriteLine("  停止端口占用进程 PID " + pid);
            KillTree(pid);
            any = true;
        }
        foreach (int pid in PythonOfGateway())
        {
            Console.WriteLine("  停止 python 服务进程 PID " + pid);
            KillTree(pid);
            any = true;
        }
        if (!any) Console.WriteLine("  没有发现正在运行的服务。");

        for (int i = 0; i < 15; i++)
        {
            Thread.Sleep(1000);
            if (!IsPortOpen() && ListenerPids().Length == 0) break;
        }
        if (IsPortOpen())
        {
            Console.WriteLine("  端口仍未释放，可能还有别的进程占用。");
            Diag("ERROR", "停止", "端口 " + port + " 15 秒后仍被占用，PID " + Join(ListenerPids()));
            return false;
        }
        Console.WriteLine("  服务已停止，端口 " + port + " 已释放。");
        Diag("INFO", "停止", "完成，端口 " + port + " 已释放");

        if (File.Exists(stateFile))
        {
            int dp = ReadDaemonPid();
            if (dp <= 0 || !ProcessExists(dp))
            {
                try
                {
                    File.Delete(stateFile);
                    Console.WriteLine("  已清理残留实例记录 .mmg-instance.json");
                }
                catch (Exception ex) { Console.WriteLine("  清理残留记录失败: " + ex.Message); }
            }
        }
        Console.WriteLine("  提示：XMCP 反代若仍监听 192.168.*:" + port + "，此时访问会返回 502。");
        PrintStatus();
        return true;
    }

    // ---------- 命令执行 ----------

    // ---------- 全链路诊断日志 ----------
    // 控制台的每个判断、每次外部命令、每个网络出口的成败都落盘，便于事后排查。
    // 文件：<data>\logs\console\console-YYYYMMDD.log（按天追加）

    static void DiagInit()
    {
        if (diagLogPath != null) return;
        string dir = consoleLogDir;
        if (string.IsNullOrEmpty(dir))
        {
            try
            {
                string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                dir = Path.Combine(Path.Combine(profile, ".mcp-manager"), "logs");
            }
            catch { dir = projectDir; }
        }
        try
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            diagLogPath = Path.Combine(dir, "console-" + DateTime.Now.ToString("yyyyMMdd") + ".log");
        }
        catch { diagLogPath = null; }
    }

    static void Diag(string level, string module, string message)
    {
        try
        {
            DiagInit();
            if (diagLogPath == null) return;
            lock (diagLock)
            {
                StringBuilder sb = new StringBuilder();
                if (!diagBannerDone)
                {
                    diagBannerDone = true;
                    sb.AppendLine(new string('=', 78));
                    sb.AppendLine("MMG 控制台诊断日志  v" + ConsoleVersion + "  机器 " + Environment.MachineName +
                                  "  用户 " + Environment.UserName);
                    sb.AppendLine(new string('=', 78));
                }
                if (message != null && message.IndexOf('\n') >= 0)
                {
                    string[] lines = message.Replace("\r\n", "\n").Split('\n');
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (lines[i].Trim().Length == 0) continue;
                        sb.AppendLine(Stamp(level, module) + (i == 0 ? "" : "  | ") + lines[i].TrimEnd());
                    }
                }
                else
                {
                    sb.AppendLine(Stamp(level, module) + (message ?? ""));
                }
                File.AppendAllText(diagLogPath, sb.ToString(), new UTF8Encoding(false));
            }
        }
        catch { }
    }

    static string Stamp(string level, string module)
    {
        return "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] [" + level.PadRight(5) + "] [" + module + "] ";
    }

    static void DiagSep(string title)
    {
        try
        {
            DiagInit();
            if (diagLogPath == null) return;
            lock (diagLock)
            {
                File.AppendAllText(diagLogPath,
                    new string('-', 78) + Environment.NewLine +
                    Stamp("INFO", "环节") + title + Environment.NewLine,
                    new UTF8Encoding(false));
            }
        }
        catch { }
    }

    static void ShowDiagLog()
    {
        DiagInit();
        Console.WriteLine();
        if (diagLogPath == null || !File.Exists(diagLogPath))
        {
            Console.WriteLine("  诊断日志暂不可写（数据目录无法创建）。");
            return;
        }
        Console.WriteLine("  诊断日志: " + diagLogPath);
        try
        {
            string[] all = File.ReadAllLines(diagLogPath, Encoding.UTF8);
            Console.WriteLine("  共 " + all.Length + " 行，以下是最后 40 行：");
            Console.WriteLine(new string('-', 60));
            int from = Math.Max(0, all.Length - 40);
            for (int i = from; i < all.Length; i++) Console.WriteLine("  " + all[i]);
            Console.WriteLine(new string('-', 60));
        }
        catch (Exception ex) { Console.WriteLine("  读取失败: " + ex.Message); }
        Console.WriteLine();
        Console.Write("  用记事本打开完整日志？(y/N): ");
        string a = Console.ReadLine();
        if (a != null && a.Trim().Equals("y", StringComparison.OrdinalIgnoreCase))
        {
            try { Process.Start("notepad.exe", "\"" + diagLogPath + "\""); }
            catch (Exception ex) { Console.WriteLine("  打开失败: " + ex.Message); }
        }
    }

    static string Run(string exe, string[] args, string workDir, out int exitCode, int timeoutMs)
    {
        exitCode = -1;
        string cmdLine = Path.GetFileName(exe) + " " + BuildArgs(args);
        Stopwatch sw = Stopwatch.StartNew();
        Diag("DEBUG", "命令", "执行 " + Truncate(cmdLine, 400) + (workDir != null ? "   (cwd=" + workDir + ")" : ""));
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, BuildArgs(args));
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            if (workDir != null) psi.WorkingDirectory = workDir;

            StringBuilder buffer = new StringBuilder();
            Process p = Process.Start(psi);
            DataReceivedEventHandler handler = (s, e) =>
            {
                if (e.Data != null) { lock (buffer) { buffer.AppendLine(e.Data); } }
            };
            p.OutputDataReceived += handler;
            p.ErrorDataReceived += handler;
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(); } catch { }
                exitCode = -2;
                Diag("ERROR", "命令", Path.GetFileName(exe) + " 超时 " + timeoutMs + "ms 被终止");
            }
            else
            {
                p.WaitForExit();
                exitCode = p.ExitCode;
            }
            string result;
            lock (buffer) { result = buffer.ToString(); }
            string level = exitCode == 0 ? "DEBUG" : "ERROR";
            Diag(level, "命令", Path.GetFileName(exe) + " 退出码=" + exitCode + "  耗时=" + sw.ElapsedMilliseconds + "ms");
            if (exitCode != 0 && result != null && result.Trim().Length > 0)
                Diag(level, "命令", "输出尾部:\n" + Tail(result, 12));
            return result;
        }
        catch (Exception ex)
        {
            Diag("ERROR", "命令", "无法执行 " + exe + ": " + ex.Message);
            return "  无法执行 " + exe + ": " + ex.Message;
        }
    }

    static string BuildArgs(string[] args)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < args.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            string a = args[i];
            if (a.Length == 0) { sb.Append("\"\""); continue; }
            if (a.IndexOf(' ') >= 0 || a.IndexOf('\t') >= 0 || a.IndexOf('"') >= 0)
            {
                sb.Append('"').Append(a.Replace("\"", "\\\"")).Append('"');
            }
            else sb.Append(a);
        }
        return sb.ToString();
    }

    static void TryDelete(string path)
    {
        if (path == null) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    static string Truncate(string text, int max)
    {
        if (text == null) return "(无输出)";
        text = text.Trim();
        if (text.Length == 0) return "(无输出)";
        return text.Length <= max ? text : text.Substring(0, max) + " ...";
    }

    static string Tail(string text, int lines)
    {
        if (text == null) return "";
        string[] all = text.Trim().Split('\n');
        int from = Math.Max(0, all.Length - lines);
        StringBuilder sb = new StringBuilder();
        for (int i = from; i < all.Length; i++)
        {
            if (i > from) sb.Append('\n');
            sb.Append(all[i].TrimEnd('\r'));
        }
        return sb.ToString();
    }

    // ---------- 探测 ----------

    static void SetEnv(string key, string value)
    {
        try { Environment.SetEnvironmentVariable(key, value); } catch { }
    }

    static bool IsPortOpen()
    {
        try
        {
            using (TcpClient c = new TcpClient())
            {
                c.BeginConnect("127.0.0.1", int.Parse(port), null, null).AsyncWaitHandle.WaitOne(1200);
                return c.Connected;
            }
        }
        catch { return false; }
    }

    static bool HealthOk()
    {
        try
        {
            using (Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                s.ReceiveTimeout = 2000;
                s.Connect("127.0.0.1", int.Parse(port));
                byte[] req = Encoding.ASCII.GetBytes("GET /healthz HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
                s.Send(req);
                StringBuilder sb = new StringBuilder();
                byte[] buf = new byte[1024];
                DateTime deadline = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < deadline)
                {
                    int n;
                    try { n = s.Receive(buf); } catch { break; }
                    if (n <= 0) break;
                    sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                    if (sb.ToString().IndexOf("\"ok\"", StringComparison.Ordinal) >= 0) break;
                }
                string resp = sb.ToString();
                bool status = resp.IndexOf(" 200", StringComparison.Ordinal) >= 0 || resp.StartsWith("HTTP/1.1 200");
                bool okBody = resp.IndexOf("\"ok\"", StringComparison.Ordinal) >= 0;
                return status && okBody;
            }
        }
        catch { return false; }
    }

    static int[] ListenerPids()
    {
        List<int> pids = new List<int>();
        try
        {
            string netstat = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32\\netstat.exe");
            ProcessStartInfo psi = new ProcessStartInfo(netstat, "-ano");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.StandardOutputEncoding = Encoding.ASCII;
            using (Process p = Process.Start(psi))
            {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(5000);
                foreach (string line in output.Split('\n'))
                {
                    string t = line.Trim();
                    if (t.Length == 0) continue;
                    if (!t.Contains("LISTENING")) continue;
                    if (!t.Contains("127.0.0.1:" + port) && !t.Contains("0.0.0.0:" + port)) continue;
                    string[] parts = t.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 5) continue;
                    int pid;
                    if (int.TryParse(parts[parts.Length - 1], out pid) && pid > 0 && !pids.Contains(pid)) pids.Add(pid);
                }
            }
        }
        catch { }
        return pids.ToArray();
    }

    static int[] ProcessesByName(string name)
    {
        List<int> pids = new List<int>();
        try
        {
            foreach (Process p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(name)))
                pids.Add(p.Id);
        }
        catch { }
        return pids.ToArray();
    }

    static int[] PythonOfGateway()
    {
        List<int> pids = new List<int>();
        try
        {
            using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                "select ProcessId, CommandLine from Win32_Process where Name='python.exe' or Name='pythonw.exe'"))
            {
                foreach (ManagementObject mo in searcher.Get())
                {
                    object cmd = mo["CommandLine"];
                    if (cmd != null && cmd.ToString().IndexOf("mcp-manager-gateway", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        int pid = Convert.ToInt32(mo["ProcessId"]);
                        if (!pids.Contains(pid)) pids.Add(pid);
                    }
                }
            }
        }
        catch { }
        return pids.ToArray();
    }

    static void KillTree(int pid)
    {
        try
        {
            string taskkill = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32\\taskkill.exe");
            ProcessStartInfo psi = new ProcessStartInfo(taskkill, "/PID " + pid + " /T /F");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi)) { p.WaitForExit(8000); }
        }
        catch { }
    }

    static int ReadDaemonPid()
    {
        try
        {
            if (!File.Exists(stateFile)) return 0;
            string text = File.ReadAllText(stateFile, Encoding.UTF8);
            int idx = text.IndexOf("\"daemon_pid\"");
            if (idx < 0) return 0;
            int colon = text.IndexOf(':', idx);
            if (colon < 0) return 0;
            int end = colon + 1;
            while (end < text.Length && (text[end] == ' ' || text[end] == '"')) end++;
            int start = end;
            while (end < text.Length && char.IsDigit(text[end])) end++;
            if (end == start) return 0;
            return int.Parse(text.Substring(start, end - start));
        }
        catch { return 0; }
    }

    static bool ProcessExists(int pid)
    {
        try
        {
            using (ManagementObjectSearcher s = new ManagementObjectSearcher("select ProcessId from Win32_Process where ProcessId=" + pid))
            {
                foreach (ManagementObject mo in s.Get()) return true;
            }
            return false;
        }
        catch { return false; }
    }

    class TeeTextWriter : TextWriter
    {
        private readonly TextWriter primary;
        private readonly TextWriter secondary;

        public TeeTextWriter(TextWriter primary, TextWriter secondary)
        {
            this.primary = primary;
            this.secondary = secondary;
        }

        public override Encoding Encoding { get { return primary.Encoding; } }

        public override void Write(char value)
        {
            primary.Write(value);
            try { secondary.Write(value); } catch { }
        }

        public override void Write(string value)
        {
            primary.Write(value);
            try { secondary.Write(value); } catch { }
        }

        public override void Flush()
        {
            try { primary.Flush(); } catch { }
            try { secondary.Flush(); } catch { }
        }
    }
}
