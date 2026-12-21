> **v1.0.7 目录结构（已与上游仓库解耦）**：控制台整套资源独立在 `E:\XY项目代码库\mmg-console`；上游 MMG 仓库位置写在同目录 `mmg-console.ini` 的 `REPO_DIR=` 一行。根目录放 `MMG控制台.exe` / `MMG守护.exe` / `mmg-daemon.ps1` / `.env` / `overlay\`（favicon 覆盖层）；源码与构建脚本在 `src\`。下文凡提到 `deploy\windows` 的旧路径均对应现在的 `src\` 或根目录。
# mmg serve Windows 交互式管理脚本

**交互式主菜单**统一管理 `mmg serve`：配置、常驻服务、临时启动。配置存 `.env`（脚本同级目录），通用（`$env:USERPROFILE`，无硬编码用户名），无日志。

> 本文档中 `<repo>` 指 mcp-manager 仓库根目录（本文件所在 `deploy\windows` 的上两级）。
> 所有命令把 `<repo>` 替换为实际仓库路径即可。

## 文件

| 文件 | 作用 |
|---|---|
| `../..\MMG控制台.exe` | **绿色版控制台（v1.0.0，单文件免安装）**：启停、检查更新+一键升级、自启开关，输出红绿黄配色 |
| `MmgConsole.cs` | 控制台 C# 源码（UTF-8 BOM，无第三方依赖，用系统自带 csc 编译） |
| `build-console.ps1` | 编译控制台：自动带 `MMG.ico` 图标、自动补 BOM、目标被占用时改名替换 |
| `MMG.ico` / `MMG-logo.png` | 控制台图标（16~256 七种尺寸）与 512px 标志图 |
| `manage.ps1` | 交互式主菜单：配置管理 / 服务管理 / 直接启动（中文 UI，带 UTF-8 BOM） |
| `mmg-daemon.ps1` | 守护脚本：单实例守护 `mmg serve`，异常退出按 5/10/20/30/60 秒退避重启，日志落 `%USERPROFILE%\.mcp-manager\daemon.log` |
| `.mmg-user-stop` | 用户在控制台点「停止服务」时写入的标记，守护见到即退出、不自动拉起 |
| `.env` | 配置文件（由 manage.ps1 生成/编辑，KEY=VALUE，无 `MCP_MANAGER_` 前缀） |
| `README.md` | 本文档 |

## MMG 控制台（绿色版）

双击仓库根目录的 `MMG控制台.exe` 即用：单文件、免安装、不写系统目录，删掉就是卸载（唯一的注册表痕迹是 `[5] 自启设置` 主动写入的 HKCU Run 项）。

```
==================================================
   MCP Manager Gateway 控制台  v1.0.0  绿色版
   地址: http://127.0.0.1:8765
   数据: <数据目录>
==================================================
   状态: 运行中  (监听 PID 1234, 健康)      ← 绿色=健康 / 黄=端口通但 /healthz 未过 / 红=已停止
   版本: 1.6.9
   自启: 已开启（登录时自动启动）

  [1] 启动服务
  [2] 停止服务
  [3] 检查新版本（含更新说明，可直接升级）
  [4] 升级到最新版本
  [5] 自启设置（开 / 关）
  [R] 刷新状态
  [0] 退出
```

- **[3] 检查新版本**：命中新版本后先打印更新说明（GitHub Release 正文 → 附注标签 → 提交列表三级回退），再询问是否立即升级，答 y 不再二次确认。
- **[4] 升级到最新版本**：停服 → 备份 `data` → 快进标签 → `uv tool install --force` → 拉起；失败自动回滚代码**并把 data 还原回备份**（含清理 sqlite 的 `-wal`/`-shm`）。
- 启动失败若命中 `DLL load failed` / `另一个程序正在使用此文件`，会提示这是杀软实时防护窗口造成的瞬时独占，并把项目目录与 `%APPDATA%\uv\tools` 加白名单作为修复方向。
- 命令行模式：`/status`、`/start`、`/stop`、`/check`、`/upgrade`、`/autostart [on|off]`、`/version`。
- 日志：服务启动/崩溃见 `data\logs\console\mmg-*.log`，升级过程见 `upgrade-*.log`，守护见 `%USERPROFILE%\.mcp-manager\daemon.log`，mmg 子进程输出见同目录 `mmg-serve.out.log` / `mmg-serve.err.log`。
- 重新编译：`powershell -ExecutionPolicy Bypass -File deploy\windows\build-console.ps1`（需要系统自带 .NET Framework 4 的 `csc.exe`，不依赖 IDE）。

> 注：控制台本身免安装，但它拉起的是 `mmg`，所以运行前仍需 `uv tool install --editable . --python 3.13` 安装服务端。控制台版本（v1.0.0）与服务端版本（1.6.9）各自独立演进。

## 启动管理脚本

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "<repo>\deploy\windows\manage.ps1"
```

主菜单（中文）：

```
========================================
  mmg serve 管理器
========================================

  [1] 配置与管理
  [2] 服务管理
  [3] 直接启动
  [0] 退出
```

## 1. 配置与管理

子菜单：

```
  [1] 查看当前配置
  [2] 编辑 .env（记事本）
  [0] 返回
```

- **[1] 查看当前配置**：显示 `.env` 当前内容。
- **[2] 编辑 .env（记事本）**：用 notepad 打开 `.env`，保存并关闭后回车重新显示。

`.env` 格式（KEY=VALUE，`#` 注释，无默认值的项默认注释）：

```
HOST=127.0.0.1
PORT=8765
PUBLIC_URL=http://127.0.0.1:8765
# DATA_DIR=./mcp-manager/
# DATABASE_URL=mysql://user:password@localhost:3306/mcp_manager?charset=utf8mb4
# COOKIE_SECURE=false
```

| 键 | 默认值 | 说明 |
|---|---|---|
| `HOST` | `127.0.0.1` | 监听地址 |
| `PORT` | `8765` | 监听端口 |
| `PUBLIC_URL` | `http://127.0.0.1:8765` | 对外 URL |
| `DATA_DIR` | （无） | 数据目录，默认 home 下 |
| `DATABASE_URL` | （无） | 数据库连接串，默认 SQLite |
| `COOKIE_SECURE` | （无） | cookie 是否强制 HTTPS |

守护脚本启动时读取 `.env`，把非注释的键映射成 MMG 标准环境变量 `HOST`、`PORT`、`PUBLIC_URL`、`DATA_DIR`、`DATABASE_URL` 和 `COOKIE_SECURE`，所以**改 `.env` 后重启服务/程序才生效**。管理器显示配置时会把数据库连接串、密码、Token、API Key 和密钥替换为 `[REDACTED]`。

每次启动会原子写入脚本目录下的 `.mmg-instance.json`，记录守护/子进程 PID、启动时间、可执行文件、脚本路径、home 和端口。停止、重启、升级和卸载只处理这些字段全部复核通过的实例；同机其他 MMG 进程不会按名称被批量结束。无法验证记录时，管理器会保持 fail closed 并提示人工检查。

## 2. 服务管理（常驻）

子菜单：

```
  [1] 安装为常驻服务
  [2] 启动服务
  [3] 停止服务
  [4] 重启服务
  [5] 卸载服务
  [6] 查看服务状态
  [0] 返回
```

- **安装**：写 HKCU Run 键（`mmg-gateway`），登录时自动启动守护（无管理员权限要求；HKCU 是当前用户，mmg 需要读 `~/.mcp-manager` 凭据）。安装后可选立即启动。
- **卸载**：停 mmg + 删 HKCU Run 键。
- **状态**：显示 mmg 进程 / 守护进程 / 端口（读 .env 的 PORT）/ autostart 是否安装。

> 「服务」= HKCU Run 自启 + 守护脚本。重启电脑后登录会自动拉起。

### 状态显示示例

```
--- 服务状态（端口 8765）---
  mmg: 运行中 (PID 12345)
  守护: 运行中 (PID 67890)
  端口 8765 : 监听中
  自启 (HKCU Run): 已安装
```

> 端口号动态读 `.env` 的 `PORT`，不写死 8765。改 `.env` 端口后重启服务，状态显示自动跟随。

## 3. 直接启动（临时后台）

子菜单：

```
  [1] 启动程序（临时后台）
  [2] 停止程序
  [3] 查询程序状态
  [0] 返回
```

- **启动**：临时后台拉守护脚本（Hidden 窗口），**重启电脑后不会自动恢复**（区别于「服务」）。
- **停止**：杀守护进程 + mmg 子进程。
- **状态**：显示 mmg 进程 / 端口（读 .env 的 PORT）。

### 状态显示示例

```
--- 直接启动状态（端口 8765）---
  mmg: 运行中 (PID 12345)
  端口 8765 : 监听中
```

## 两种启动方式的区别

| | 服务（服务管理） | 直接启动 |
|---|---|---|
| 持久化 | 是（HKCU Run，登录自启） | 否（临时，重启需重新启） |
| 启动命令 | `manage.ps1` → [2]→[1]/[2] | `manage.ps1` → [3]→[1] |
| 停止命令 | `manage.ps1` → [2]→[3] | `manage.ps1` → [3]→[2] |
| 崩溃自愈 | 是（守护 while 循环） | 是（守护 while 循环） |
| 日志 | 无 | 无 |

## 验证

```powershell
Get-Process -Name mmg -ErrorAction SilentlyContinue | Select-Object Id,StartTime
# 端口用 .env 的 PORT（默认 8765）
Get-NetTCPConnection -LocalPort 8765 -State Listen -ErrorAction SilentlyContinue
```

端口在监听即成功。

## 为什么 .env 放脚本目录而非 ~/.mcp-manager

mcp-manager 的 `Settings`（pydantic-settings）默认读 `MCP_MANAGER_HOME/.env`（即 `~/.mcp-manager/.env`），env 前缀 `MCP_MANAGER_`。
但用户要求配置存**脚本同级目录**（`deploy\windows\.env`），且用无 `MCP_MANAGER_` 前缀的短键名（HOST/PORT/...）。
所以 `mmg-daemon.ps1` 启动时**显式读 `deploy\windows\.env`**，把键映射成 `MCP_MANAGER_*` 环境变量（HOST/PORT 走 CLI 参数），再启动 mmg。
这样配置集中在脚本目录，方便版本管理和单点编辑，不污染 `~/.mcp-manager`。
