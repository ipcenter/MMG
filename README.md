# MMG 控制台 · MCP Manager Gateway Console

Windows 桌面运维控制台，用来管理本机的 **MCP Manager Gateway（简称 MMG）** 服务：启停、守护、开机自启、环境自检与一键准备、检查更新与升级、日志诊断。

控制台使用 C# 编写、系统自带 `csc.exe` 编译，单 exe 免安装，不写系统目录（唯一注册表痕迹是主动开启自启时写入的 `HKCU\...\Run\mmg-gateway`）。

当前版本：**控制台 v1.0.9**，绿色包内置上游 **MCP Manager Gateway v1.7.0**。两者版本独立演进。

---

## 目录结构：目录合一、功能解耦

控制台与上游仓库统一放在根目录 `mmg-console\` 下；两者**各自是独立 git 仓库**，控制台只通过 `mmg-console.ini` 定位上游仓库，升级时只改动上游仓库目录。

```text
mmg-console\
├─ MMG控制台.exe              控制台主程序（双击运行）
├─ MMG守护.exe                无窗口启动器（登录自启用，GUI 子系统不留黑窗）
├─ mmg-daemon.ps1             守护脚本（单实例看护 mmg serve，异常退出退避重启）
├─ mmg-console.ini            上游仓库位置：REPO_DIR=mcp-manager-gateway
├─ .env / .env.example        控制台与守护的配置文件
├─ overlay\                   favicon 覆盖层（4 个图标文件，启动/升级后自动套用）
├─ src\                       控制台源码、编译/打包脚本、图标资源
│   ├─ MmgConsole.cs
│   ├─ MmgDaemonLauncher.cs
│   ├─ build-console.ps1
│   └─ package-portable.ps1
├─ release\                   历史绿色版 zip 与 README-绿色版.md
├─ README.md                  本说明
├─ README-绿色版.md
├─ 开发备忘录.md              本地开发记录（不上传版本库）
└─ mcp-manager-gateway\       上游 MCP Manager Gateway 仓库（独立 .git，origin = eraycc 上游）
    ├─ pyproject.toml
    ├─ src\mcp_manager\...
    └─ data\                  运行时数据目录（首次启动/运行后生成）
```

> `mmg-console\` 自己的 git 仓库已通过 `.gitignore` 忽略 `/mcp-manager-gateway/` 与 `/_backups/`，内嵌仓库不会被误提交。

## 快速开始

1. 双击 `mmg-console\MMG控制台.exe`。
2. 看状态区「环境」一行：
   - `环境: 就绪（uv + Python 3.13 + mmg）` → 直接按 `[1]` 启动服务；
   - `环境: 未就绪 —— 缺 ...` → 按 `[6]`，按提示确认后控制台自动准备（需联网）。
3. 启动成功后打开 `http://127.0.0.1:8765`。

运行前提：Windows 10/11，具备 `uv`、Python 3.13、`mmg` 可执行文件；**升级功能需要本机安装 Git**（控制台会自动在常见路径与 PATH 中查找 `git.exe`）。

---

## 控制台界面与颜色

```text
==================================================
   MCP Manager Gateway 控制台  v1.0.9  绿色版
   地址: http://127.0.0.1:8765
   数据: ...\mmg-console\mcp-manager-gateway\data
==================================================
   状态: 运行中  (监听 PID 37532, 健康)
   版本: 1.7.0
   守护: PID 27144（存活）
   自启: 已开启（登录时自动启动）
   环境: 就绪（uv + Python 3.13 + mmg）
```

状态区每项含义：

| 项 | 说明 |
|---|---|
| 地址 | 实际监听地址，来自 `.env` 的 `HOST` / `PORT` / `PUBLIC_URL` |
| 数据 | 生效的数据目录，来自 `.env` 的 `DATA_DIR`；未配置时默认 `<上游仓库>\data` |
| 状态 | **绿色**＝运行中且 `/healthz` 健康；**黄色**＝端口通但 `/healthz` 未通过；**红色**＝已停止 |
| 版本 | 当前安装的 `mcp-manager-gateway` 版本（读 pyproject / 安装元数据） |
| 守护 | `mmg-daemon.ps1` 的 PID（存活 / 已失效残留记录） |
| 自启 | 已开启 / 未开启 / 已注册但被系统或安全软件禁用（含禁用时间） |
| 环境 | uv / Python 3.13 / mmg 三项检测结果 |
| 提示 | 配置异常时的黄色提醒，例如 `DATA_DIR` 指向不存在的盘或网络盘 |

颜色约定：**绿色**＝健康/已开启/就绪；**黄色**＝警告、菜单项或未开启；**红色**＝已停止/缺件/被禁用。

## 主菜单与功能说明

```text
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

- **[1] 启动服务**：清除上次的停止标记，通过 WMI 创建独立守护进程（`mmg-daemon.ps1`）再拉起 `mmg serve`。守护进程挂在 `WmiPrvSE` 下，不随控制台窗口关闭而退出；控制台轮询端口与 `/healthz`，就绪后打印耗时和监听 PID。若已有守护存活则直接等待其拉起服务，不会重复起双实例。
- **[2] 停止服务**：写入 `.mmg-user-stop` 标记（守护见到后不再自动拉起），停止守护进程和监听进程，等待端口释放并清理 `.mmg-instance.json`。
- **[3] 检查新版本**：查询上游最新 tag（GitHub 不可用时回退 PyPI / GitHub API），打印当前版本与最新版本；命中新版本先显示更新说明，再询问是否立即升级，答 `y` 进入升级流程。
- **[4] 升级到最新版本**：直接执行完整升级流程（见下文「升级机制」），过程中逐项打印进度，失败自动回滚。
- **[5] 自启设置**：子菜单 `[1] 开启自启 / [2] 关闭自启 / [0] 返回`。开启时写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\mmg-gateway`，值为 `"<根目录>\MMG守护.exe"`，并清除 `StartupApproved` 里的禁用标记；关闭时删除 Run 值与禁用标记。已注册但被任务管理器/360 禁用时，状态区会红字提示并可用 `[5]` 一键恢复。
- **[6] 环境检测与准备**：显示 uv / Python 3.13 / mmg 的实际路径与结论；缺件时给出可复制的命令行，可确认由控制台自动完成：下载 uv → `uv python install 3.13` → 安装网关本体（带源码仓库时用 `uv tool install --editable <上游仓库>`）。uv 被安全软件拦截（`10013` / `tunnel error`）时自动降级为系统 Python 3.13 建独立 venv 再 `pip install`。
- **[7] 查看诊断日志**：显示当天控制台全链路诊断日志（也可直接打开 `data\logs\console\console-YYYYMMDD.log`）。
- **[R] 刷新状态**；**[0] 退出**（退出控制台不影响已启动的服务）。

### 命令行模式

无需进入交互菜单，支持无斜杠或带 `/` 前缀：

| 命令 | 作用 |
|---|---|
| `MMG控制台.exe start` | 经守护启动服务并等待就绪 |
| `MMG控制台.exe stop` | 停止守护与服务 |
| `MMG控制台.exe check` | 检查新版本 |
| `MMG控制台.exe upgrade` | 升级到最新版本 |
| `MMG控制台.exe version` | 打印控制台版本号（如 `1.0.9`） |
| `MMG控制台.exe netcheck` | 网络出口连通性诊断（直连 / 代理 / curl 代发） |
| `MMG控制台.exe log` | 查看当天诊断日志 |
| `MMG控制台.exe autostart on\|off` | 开启 / 关闭登录自启 |
| `MMG控制台.exe status` | 打印状态（会等待按回车，脚本中避免使用） |

## 升级机制（功能解耦）

控制台与上游仓库解耦后，上游仓库保持纯净（`master = origin/master = 最新 tag`），升级不会再出现 `git merge --ff-only` 分叉失败：

1. 读取上游仓库当前 `HEAD`，停服务；
2. 备份数据目录到 `mmg-console\_backups\mcp-manager-gateway-data-<时间戳>-pre<版本>`；
3. **撤回 favicon 覆盖层**（恢复 `index.html`，清除未跟踪图标），保证仓库工作区干净；
4. `git fetch --tags --prune origin`；
5. `git merge --ff-only v<最新版本>`（上游仓库在当前分支快进）；
6. `uv tool install --editable <mmg-console\mcp-manager-gateway> --python 3.13 --force` 重装服务端；
7. **重新套用 favicon 覆盖层**；
8. 启动服务并健康检查；任一步失败自动 `git reset --hard` 回滚代码、重装原版本，并把 `data` 还原回备份（含清理 SQLite `-wal` / `-shm`）。

绿色版 zip 发布形态与源码目录一致：压缩包内只有一个 `mmg-console\` 根目录，包含控制台文件和带 `.git` 的 `mcp-manager-gateway\` 子目录（`origin` 指向 `https://github.com/eraycc/mcp-manager-gateway.git`）。用户解压后直接使用；升级就是上述 git 快进 + editable 重装，只更新包内的 `mcp-manager-gateway\`。只有目录中确实没有 `.git` 时，才退回从 PyPI 覆盖安装。

## favicon 覆盖层

上游仓库不含 favicon，控制台通过 `overlay\` 目录维护 4 个图标：

| 文件 | 用途 |
|---|---|
| `favicon.ico` | 经典图标（含 16/32/48 等多尺寸） |
| `favicon-16x16.png` | 小尺寸标签页图标（Firefox/Zen 需要显式 PNG） |
| `favicon-32x32.png` | 常规标签页图标 |
| `apple-touch-icon.png` | 180×180 触屏/收藏图标 |

每次控制台启动（以及升级完成、回滚后）都会幂等执行 `ApplyOverlay()`：把 4 个文件拷入 `mcp-manager-gateway\src\mcp_manager\static\`，并在 `src\mcp_manager\static\index.html` 的 `</title>` 后注入 4 条 `<link>`。升级前 `RevertOverlay()` 会 `git checkout -- index.html` 并清掉未跟踪图标。

因此在上游仓库执行 `git status` 看到 `M src/mcp_manager/static/index.html` 和 4 个未跟踪图标属于正常现象（覆盖层生效中），不是脏数据。

## 配置 `.env`

位置：`mmg-console\.env`（不建也能跑，默认 `127.0.0.1:8765`，数据落在 `<上游仓库>\data`）。修改后需停止并重新启动服务/程序生效；含中文路径时保存为 **UTF-8 with BOM**。

| 键 | 默认值 | 说明 |
|---|---|---|
| `HOST` | `127.0.0.1` | 监听地址 |
| `PORT` | `8765` | 监听端口 |
| `PUBLIC_URL` | `http://<HOST>:<PORT>` | 对外 URL |
| `DATA_DIR` | `<上游仓库>\data` | 数据目录，SQLite 不可放网络盘 |
| `DATABASE_URL` | （无，默认 SQLite） | 数据库连接串 |
| `COOKIE_SECURE` | （无） | Cookie 是否强制 HTTPS |

守护启动时读取 `.env` 并映射为 `HOST`、`PORT`、`PUBLIC_URL`、`DATA_DIR`、`DATABASE_URL`、`COOKIE_SECURE` 环境变量；未提供 `DATA_DIR` 时，守护按 `mmg-console.ini` 的 `REPO_DIR` 自动落到 `<上游仓库>\data`，保证登录自启与控制台使用同一份数据。

## 运行时状态文件与日志

| 路径 | 内容 |
|---|---|
| `mmg-console\.mmg-instance.json` | 当前实例记录（守护/监听 PID、启动时间、端口等）；控制台停止/升级前会核对 |
| `mmg-console\.mmg-user-stop` | 用户主动停止服务的标记；守护见到后退出且不自动重启，下次启动自动清除 |
| `mcp-manager-gateway\data\logs\console\console-YYYYMMDD.log` | **控制台全链路诊断日志**（启动路径、菜单操作、外部命令、网络出口、升级与回滚、异常堆栈） |
| `mcp-manager-gateway\data\logs\console\mmg-*.log` | 服务启动与崩溃输出 |
| `mcp-manager-gateway\data\logs\console\upgrade-*.log` | 升级全过程日志 |
| `%USERPROFILE%\.mcp-manager\daemon.log` | 守护进程日志：拉起/退出、退避重启、端口被占用时待机 |
| `%USERPROFILE%\.mcp-manager\launcher.log` | 自启启动器日志（记录登录拉起守护的 PID 与失败原因） |
| `%USERPROFILE%\.mcp-manager\mmg-serve.out.log` / `.err.log` | 守护拉起的服务进程 stdout / stderr |
| `mmg-console\_backups\` | 升级前的数据备份目录 |

### 网络出口与降级

检查更新、下载 uv/依赖时采用统一出口链：直连优先 → 环境变量代理（`HTTPS_PROXY`/`HTTP_PROXY`/`ALL_PROXY`）→ 系统代理 → 本机常见代理端口；若本进程 socket 被系统策略拒绝（`10013`），自动改用系统 `curl.exe`，再不行用 PowerShell `Invoke-WebRequest` 代发。可用 `MMG控制台.exe netcheck` 查看每个候选出口的实测结果。

## 常见问题

- **状态黄色「端口通但 /healthz 未通过」**：端口被其他进程占用，或 mmg 正在启动/异常；按 `[7]` 看日志、查 `mmg-serve.err.log`。
- **自启显示已开启但登录没反应**：任务管理器/安全软件禁用了启动项；按 `[5]` 重新开启会清掉 `StartupApproved` 禁用标记。若仍被拦截，把程序加入安全软件信任。
- **升级提示快进失败**：检查 `mcp-manager-gateway\` 是否有人工改动（`git -C ... status`）；覆盖层的 `M index.html` + 4 个图标是正常的，会被自动撤回。也可手动在仓库执行 `git reset --hard origin/master` 后重试（先备份 `data`）。
- **启动失败提示 `DLL load failed` 或文件被占用**：多为杀毒软件实时扫描造成瞬时独占；把 `mmg-console\` 与 `%APPDATA%\uv\tools` 加入白名单后重试。
- **favicon 不显示**：先确认首页包含 `favicon-32x32.png`，并执行过控制台启动/升级以套用覆盖层；Firefox/Zen 对仅 ICO 或 `sizes="any"` 不识别，覆盖层已显式提供 16/32 PNG。

## 编译与打包（开发）

```powershell
# 编译控制台与无窗口启动器（自动带图标、补 UTF-8 BOM、被占用时改名替换）
powershell -ExecutionPolicy Bypass -File src\build-console.ps1

# 打绿色版 zip：单根目录 mmg-console\，内含控制台 + 上游纯净仓库（克隆本地 mcp-manager-gateway 的 master）
powershell -ExecutionPolicy Bypass -File src\package-portable.ps1 [-Version 1.0.9]

# 本地以 editable 方式安装上游服务端（开发/调试）
uv tool install --editable .\mcp-manager-gateway --python 3.13 --force
```

- 需要系统自带 `.NET Framework 4` 的 `csc.exe`（`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`），无第三方依赖。
- 控制台版本号在 `src\MmgConsole.cs` 的 `ConsoleVersion`；打包脚本自动读取，绿色版输出到 `release\MMG控制台-v<版本>-绿色版.zip`。
- 控制台仓库与上游仓库分开提交：`mmg-console` 仓库不跟踪 `mcp-manager-gateway\` 子目录和 `开发备忘录.md`。

## 卸载

1. 控制台按 `[5]` → `[2]` 关闭自启（或命令行 `MMG控制台.exe autostart off`）；
2. 停止服务后删除整个 `mmg-console\` 目录（数据在 `mcp-manager-gateway\data\`，需要保留请先拷走）；
3. 清理已安装的服务端：`uv tool uninstall mcp-manager-gateway`；若曾走 venv + pip 降级路线，再删除 `%USERPROFILE%\.mcp-manager\venv`。