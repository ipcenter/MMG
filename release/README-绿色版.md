# MMG 控制台 v1.0.9 绿色版

免安装、删除即卸载。解压后得到一个 `mmg-console\` 目录，双击里面的 `MMG控制台.exe` 就能用。控制台和上游 MCP Manager Gateway 最新版放在同一个根目录下（`mcp-manager-gateway\` 子目录），但各自是独立 git 仓库，功能保持解耦。

## 这是什么

`MCP Manager Gateway`（简称 MMG）是 MCP 服务的管理/懒加载网关。这个控制台是它的 Windows 桌面运维入口：环境自检与一键准备、启停服务、检查新版本、备份升级、开机自启。

## 目录结构

```
MMG控制台-v1.0.9-绿色版.zip 解压后只有一个根目录：
  mmg-console\             根目录（控制台 + 上游项目统一在这里，方便管理）
    MMG控制台.exe          主程序，双击运行
    MMG守护.exe            登录自启用的无窗口启动器（GUI 子系统，不建控制台）
    mmg-daemon.ps1         守护脚本（异常退出自动重启）
    mmg-console.ini        指向 mcp-manager-gateway（上游仓库相对路径）
    .env.example           配置示例（复制成 .env 后修改）
    overlay\               favicon 覆盖层（启动/升级后自动套用）
    README.md              控制台说明
    README-绿色版.md       本说明
    mcp-manager-gateway\   上游 MCP Manager Gateway 最新版源码（独立 git 仓库，纯净，origin 指向 eraycc 上游）
      data\                运行时数据（首次启动生成）
```

升级时控制台只动 `mmg-console\mcp-manager-gateway\`：先撤回 favicon 覆盖层 → `git fetch --tags` → `git merge --ff-only v<新版本>` → 重新 `uv tool install --editable` 该目录 → 重新套用 favicon 覆盖层。升级需要本机装有 Git（控制台会自动在常见路径和 PATH 里找 `git.exe`）。

## 运行前提（控制台会自己检查）

服务端是 Python 程序，需要 `uv` + Python 3.13。**不用手动折腾**：双击运行后看状态行——

- `环境: 就绪` → 直接 `[1]` 启动服务；
- `环境: 未就绪 —— 缺 ...` → 按 `[6]`，控制台会列出缺什么、怎么装，并可直接一键安装。

一键准备做三件事（约 200~400MB，需联网）：

1. 下载 uv 官方压缩包并解压到 `%USERPROFILE%\.local\bin`（不走 `install.ps1`，避免精简系统里 PowerShell Security 模块加载失败）；
2. `uv python install 3.13`（uv 自管解释器，不污染系统 Python）；
3. 安装网关本体：带 `mcp-manager-gateway\` 源码子目录时 `uv tool install --editable mcp-manager-gateway --python 3.13`（装包内这份上游源码）；没有源码目录时从 PyPI 装 `mcp-manager-gateway`。

任何一步失败都会打印可复制的命令，照着在 PowerShell 里跑即可。国内网络装包慢可加 `--index-url https://pypi.tuna.tsinghua.edu.cn/simple`。

**v1.0.2 新增：uv 装不上时自动改走 pip。** 部分机器（安全软件、企业策略）会拦掉 `uv.exe` 的联网，报 `os error 10013` 或 `tunnel error`，此时换镜像也没用。控制台检测到这种失败后会自动改用系统 Python 3.13 建一个独立虚拟环境再装：

```
python -m venv %USERPROFILE%\.mcp-manager\venv
%USERPROFILE%\.mcp-manager\venv\Scripts\python -m pip install mcp-manager-gateway
```

装出来的 `mmg.exe` 在 `%USERPROFILE%\.mcp-manager\venv\Scripts\`，控制台会自动找到并显示版本，不需要改 PATH。这条路只用系统 Python 的 pip，网络走的是系统信任链，实测能装成功。

## 联网与代理（v1.0.3）

检查更新、下载依赖都走统一的出口链，**直连优先，不通自动换代理**：

1. 直连；
2. 环境变量 `HTTPS_PROXY` / `HTTP_PROXY` / `ALL_PROXY`；
3. 系统（IE）代理设置里的地址，`ProxyEnable=0` 也会试一次；
4. 本机常见代理端口，只试真的在监听的：7890 / 7891 / 7897 / 7898 / 10809 / 10808 / 1080 / 8889 / 8080 / 2080 / 20171 / 33210。

**还有一层兜底**：部分机器的安全策略会拒绝本程序自己发 socket（`10013`，换代理也没用）。检测到这种拒绝后，控制台自动改用系统自带的 `curl.exe` 代发请求，再不行用 `powershell` 的 `Invoke-WebRequest`。所以即使 exe 被拦，检查更新和下载依然可用，界面会黄字说明「已改用系统 curl 代发」。

想看每个出口通不通，命令行跑：

```
MMG控制台.exe /netcheck     出口连通性诊断
MMG控制台.exe /log          查看全链路诊断日志
```

会列出候选出口，并分别显示「本程序」与「curl」的实测结果。注意代理出口本身也可能被 GitHub 拒（403），这种情况直连反而是通的——所以顺序是直连优先。

## v1.0.2 修掉的三个坑

1. **退出控制台后服务跟着消失**：以前服务的 stdout/stderr 接在控制台自己的管道上，控制台一退，管道断开，服务写日志时就崩了。现在改成重定向到日志文件，关掉控制台服务照样跑（要停请按 `[2]`）。
2. **同一仓库换机器就起不来**：`.env` 里写的绝对路径（比如另一台机器的 `E:\`）在本机不存在时，服务端会直接退出。现在会自动改用程序目录下的 `data`，并在状态区给出黄色提示。
3. **数据放在共享盘上必崩**：SQLite 不支持 SMB/网络盘，会报 `disk I/O error`。控制台检测到 `data` 位于网络盘时会提前警告，请把 `DATA_DIR` 指到本机硬盘。

## 菜单

```
  [1] 启动服务
  [2] 停止服务
  [3] 检查新版本（含更新说明，可直接升级）
  [4] 升级到最新版本
  [5] 自启设置（开 / 关）
  [6] 环境检测与准备（uv / Python 3.13 / mmg）
  [7] 查看诊断日志（排查问题用）
  [R] 刷新状态
  [0] 退出
```

颜色含义：**绿色**＝运行中且健康 / 自启正常；**黄色**＝端口通但 `/healthz` 未通过 / 菜单项 / 未开启自启；**红色**＝已停止 / 环境缺件 / 自启被系统禁用。

## v1.0.5 修掉的两个坑

1. **自启显示"已开启"，登录后却一动不动**：以前只查 `HKCU\...\Run` 有没有那条值。可任务管理器/360 的"禁用启动项"并不删这条值，而是在 `...\Explorer\StartupApproved\Run` 里把首字节写成 `03`，系统登录时会跳过它。现在两层都查——被禁用时红字显示「已注册但被系统/安全软件禁用，登录不会启动」并附禁用时间；按 `[5]` 重新开启会顺手把禁用标记清成启用。
2. **关掉控制台窗口，服务跟着死**：以前 `[1]` 是在控制台里直接拉起 mmg，子进程挂在同一个控制台窗口上，点 X 关窗时 Windows 把整棵进程树一起收掉（历史现场：`IOException: 管道的另一端上无任何进程` 后服务消失）。现在 `[1]` 改为经 `mmg-daemon.ps1` 分离启动（WMI 创建，父进程是 `WmiPrvSE.exe`，不继承控制台），关窗口服务照跑，白得崩溃自动重启。守护脚本新增 `-DataDir` / `-Port` 参数，绿色版没有 `.env` 也能对着控制台显示的那份数据启动。

v1.0.8 起绿色包自带纯净的 `mcp-manager-gateway\.git` 源码子目录（v1.0.9 起统一收进 `mmg-console\` 根目录），升级改走 git 标签快进（和源码仓库模式一样：`fetch --tags` + `merge --ff-only` + editable 重装）；只有目录里确实没有 `.git` 时才退回 PyPI 覆盖安装。

## v1.0.6 修掉的坑：登录弹一个空白 PowerShell 窗口

**现象**：每次登录 Windows，屏幕上都冒出一个标题为「Windows PowerShell 5.1」的空终端窗口，里面只有一个光标，没有任何输出。

**原因**：自启项以前直接写 `powershell.exe -WindowStyle Hidden -File mmg-daemon.ps1`。powershell 是控制台子系统程序，Explorer 拉起它时**先创建一个可见的控制台**，powershell 随后才执行 `-WindowStyle Hidden` 去隐藏；而 Win11 的默认终端（Windows Terminal）会把这个控制台接过去显示，隐藏动作作用在旧的窗口句柄上，于是窗口留在屏幕上。实测：按 Run 键方式启动必然多出一个终端窗口。

**修法**：新增 `MMG守护.exe`（GUI 子系统，`src\MmgDaemonLauncher.cs`）。它自身不创建控制台，用 `CREATE_NO_WINDOW` 拉起守护脚本——控制台窗口从诞生那一刻就不存在，Windows 终端没有东西可接管。实测同一操作零窗口。

- 自启项现在写的是 `"<程序目录>\MMG守护.exe"`，不再出现 powershell 字样；
- 控制台启动时会自动把旧的 powershell 写法迁成新写法（不改变启用状态，并顺带清掉系统禁用标记）；
- 启动器拉起失败会写 `%USERPROFILE%\.mcp-manager\launcher.log`（例如目录结构不完整、找不到 `mmg-daemon.ps1`）；
- 万一只拷了 `MMG控制台.exe` 没拷 `MMG守护.exe`，自启会退回旧写法，并在菜单里明确提示"登录后会弹 PowerShell 窗口"。

## 配置

不建 `.env` 也能跑：默认 `127.0.0.1:8765`，数据落在 `<项目目录>\data`（即 `mmg-console\mcp-manager-gateway\data`）；`.env` 放在控制台根目录 `mmg-console\` 下。

要改端口或数据目录，把 `.env.example` 复制成 `.env` 再改。**该文件必须保存为 UTF-8 with BOM**，否则中文路径会报 `OSError: [WinError 123]`。

## 日志

| 位置 | 内容 |
|---|---|
| **`data\logs\console\console-YYYYMMDD.log`** | **控制台全链路诊断日志（按天），排查先看这个** |
| `data\logs\console\mmg-*.log` | 服务启动与崩溃输出 |
| `data\logs\console\upgrade-*.log` | 升级全过程 |
| `%USERPROFILE%\.mcp-manager\daemon.log` | 守护进程：每次拉起/退出、退避重启、端口被外部占用时待机 |
| `%USERPROFILE%\.mcp-manager\launcher.log` | 自启启动器（v1.0.6）：每次登录拉起守护的 pid、脚本路径，失败原因 |
| `%USERPROFILE%\.mcp-manager\mmg-serve.out.log` | 守护拉起的服务 stdout |
| `%USERPROFILE%\.mcp-manager\mmg-serve.err.log` | 守护拉起的子进程 stderr（崩溃现场） |

### 诊断日志记了什么（v1.0.4）

出问题不用再猜，按 `[7]` 或跑 `MMG控制台.exe /log` 就能看到，也可以直接用记事本打开那个文件。里面按时间顺序记录：

- 启动时的全部关键路径：程序目录、数据目录、mmg / uv / git 位置、监听配置、服务端版本、`DATA_DIR` 被校正的原因；
- 每一次菜单选择；
- **每一条外部命令**：完整命令行、工作目录、退出码、耗时；失败时附输出尾部 12 行；
- **每一个网络出口的成败**：候选出口清单、逐个失败原因、命中 10013 的判定、最终由谁代发成功；
- 环境检测三项的实际路径与结论；
- 启动服务：用的 mmg、工作目录、端口、日志路径、就绪耗时与监听 PID；失败时附服务日志尾部 20 行；
- 停止服务：杀了哪些 PID、端口是否释放；
- 升级：版本走向、模式、失败回滚全过程；
- 未捕获异常：类型、消息、完整堆栈（界面上也会提示日志位置）。

格式示例：

```
==============================================================================
MMG 控制台诊断日志  v1.0.4  机器 XY-S  用户 Administrator
==============================================================================
[2026-12-13 15:48:08.532] [INFO ] [网络] 候选出口 2 个: 直连 | 系统代理(http://192.168.1.2:7893)
[2026-12-13 15:48:08.644] [ERROR] [网络] 本程序 直连 失败: 以一种访问权限不允许的方式做了一个访问套接字的尝试。
[2026-12-13 15:48:08.645] [WARN ] [网络] 命中 10013（本进程 socket 被拒），停止换代理，改用外部进程代发
[2026-12-13 15:48:09.374] [INFO ] [网络] curl 代发 直连 成功，138846 字符
------------------------------------------------------------------------------
[2026-12-13 15:48:14.065] [INFO ] [环节] 启动服务 第 1/3 次
```

## 卸载

1. 控制台 `[5] 自启设置` → 关闭自启（删掉 HKCU Run 项）；
2. 删掉整个目录；
3. 想连服务端一起清掉：uv 装的执行 `uv tool uninstall mcp-manager-gateway`；pip 路线装的直接删 `%USERPROFILE%\.mcp-manager\venv` 整个目录。

唯一的注册表痕迹就是那条 Run 项，别的都不写系统目录。

## 版本

控制台 `v1.0.9`，随机附带的上游服务端为打包时的最新 tag（当前 `v1.7.0`）。两者版本独立演进：控制台看 `MmgConsole.cs` 的 `ConsoleVersion`，服务端看 `pyproject.toml`。
