# MMG 控制台 v1.0.13 绿色版

免安装、删除即卸载。解压后得到一个 `mmg-console\` 目录，双击里面的 `MMG控制台.exe` 就能用。这个包**只包含控制台本体**；上游 `mcp-manager-gateway` 源码在首次使用时由控制台下载到 `mmg-console\mcp-manager-gateway\`，之后可按 git 标签快进升级。

## 这是什么

`MCP Manager Gateway`（简称 MMG）是 MCP 服务的管理/懒加载网关。这个控制台是它的 Windows 桌面运维入口：环境自检与一键准备、首次下载上游源码、启停服务、检查新版本、备份升级、开机自启。

## 目录结构

```text
MMG控制台-v1.0.13-绿色版.zip 解压后只有一个根目录：
  mmg-console\
    MMG控制台.exe          主程序，双击运行
    MMG守护.exe            登录自启用的无窗口启动器（GUI 子系统，不建控制台）
    mmg-daemon.ps1         守护脚本（异常退出自动重启）
    mmg-console.ini        指向 mcp-manager-gateway（上游源码相对路径）
    .env.example           配置示例（复制成 .env 后修改）
    overlay\               favicon 覆盖层（源码下载/升级后自动套用）
    README.md              控制台完整说明
    README-绿色版.md        本说明
    mcp-manager-gateway\   按 [8] 后自动生成；上游源码（独立 git 仓库，origin 指向 eraycc 上游）
      data\                运行时数据（首次启动生成）
```

## 首次使用步骤

1. 双击 `MMG控制台.exe`。
2. 看状态区「环境」：
   - `环境: 就绪` → 可直接 `[1]` 启动；
   - `环境: 未就绪 —— 缺 ...` → 按 `[6]`，控制台会自动准备 uv、Python 3.13 和网关本体。
3. 若状态区显示「上游源码: 未安装」，按 `[8]`：
   - 优先 Git 克隆最新 tag 到 `mcp-manager-gateway\`；
   - 无 Git 或克隆失败时，按 GitHub Release sdist（`.tar.gz`）→ GitHub tag 快照 → PyPI 最新 sdist 的顺序下载源码包，`.whl` wheel 会被排除；
   - 压缩包先校验 `pyproject.toml` 再解压迁移，源码就绪后自动 editable 重装并套用 favicon 覆盖层。
4. 启动成功后打开 `http://127.0.0.1:8765`。

> 后续升级只动 `mmg-console\mcp-manager-gateway\`：撤回 favicon 覆盖层 → `git fetch --tags` → `git merge --ff-only v<新版本>` → `uv tool install --editable` 该目录 → 重新套用覆盖层。Git 快进升级需要本机装有 Git；控制台会在常见路径和 PATH 里找 `git.exe`。

## 运行前提（控制台会自己检查）

服务端是 Python 程序，需要 `uv` + Python 3.13。**不用手动折腾**：控制台状态行会列出缺什么、怎么装，并可一键安装。

一键准备做三件事（约 200~400MB，需联网）：

1. 下载 uv 官方压缩包并解压到 `%USERPROFILE%\.local\bin`；
2. `uv python install 3.13`（uv 自管解释器，不污染系统 Python）；
3. 环境准备结束后，若还没有本地源码，提示按 `[8]` 下载最新上游源码；下载完成后用本地源码 editable 安装。

uv 被安全软件拦截（`os error 10013` / `tunnel error`）时，控制台会自动改用系统 Python 3.13 建独立虚拟环境再 `pip install`。任何一步失败都会打印可复制的命令，照着在 PowerShell 里跑即可；国内网络装包慢可加 `--index-url https://pypi.tuna.tsinghua.edu.cn/simple`。

## 联网与代理

检查更新、下载源码和依赖都走统一出口链：**直连优先，不通自动换代理**。

1. 直连；
2. 环境变量 `HTTPS_PROXY` / `HTTP_PROXY` / `ALL_PROXY`；
3. 系统（IE）代理设置；
4. 本机常见代理端口：7890 / 7891 / 7897 / 7898 / 10809 / 10808 / 1080 / 8889 / 8080 / 2080 / 20171 / 33210。

部分机器的安全策略会拒绝本程序自己发 socket（`10013`）。检测到这种拒绝后，控制台自动改用系统自带 `curl.exe` 代发请求，再不行用 `PowerShell Invoke-WebRequest`。想看每个出口通不通，命令行跑：

```text
MMG控制台.exe /netcheck     出口连通性诊断
MMG控制台.exe /log          查看全链路诊断日志
```

## 菜单

```text
  [1] 启动服务
  [2] 停止服务
  [3] 检查新版本（含更新说明，可直接升级）
  [4] 升级到最新版本
  [5] 自启设置（开 / 关）
  [6] 环境检测与准备（uv / Python 3.13 / mmg）
  [7] 查看诊断日志（排查问题用）
  [8] 下载/安装上游 mcp-manager-gateway 源码（首次使用）
  [9] 重启服务（停止后重新启动）
  [R] 刷新状态
  [0] 退出
```

颜色含义：**绿色**＝运行中且健康 / 自启正常；**黄色**＝端口通但 `/healthz` 未通过 / 菜单项 / 未开启自启；**红色**＝已停止 / 环境缺件 / 自启被系统禁用。

## 配置

不建 `.env` 也能跑：默认 `127.0.0.1:8765`，数据落在 `mmg-console\mcp-manager-gateway\data`；`.env` 放在控制台根目录 `mmg-console\` 下。

要改端口或数据目录，把 `.env.example` 复制成 `.env` 再改。**该文件必须保存为 UTF-8 with BOM**，否则中文路径会报 `OSError: [WinError 123]`。

## 日志

| 位置 | 内容 |
|---|---|
| **`data\logs\console\console-YYYYMMDD.log`** | **控制台全链路诊断日志（按天），排查先看这个** |
| `data\logs\console\mmg-*.log` | 服务启动与崩溃输出 |
| `data\logs\console\upgrade-*.log` | 升级全过程 |
| `%USERPROFILE%\.mcp-manager\daemon.log` | 守护进程：拉起/退出、退避重启、端口被占用时待机 |
| `%USERPROFILE%\.mcp-manager\launcher.log` | 自启启动器：登录拉起守护的 PID、脚本路径、失败原因 |
| `%USERPROFILE%\.mcp-manager\mmg-serve.out.log` | 守护拉起的服务 stdout |
| `%USERPROFILE%\.mcp-manager\mmg-serve.err.log` | 守护拉起的子进程 stderr（崩溃现场） |

## 卸载

1. 控制台 `[5] 自启设置` → 关闭自启（删掉 HKCU Run 项）；
2. 删掉整个目录；
3. 想连服务端一起清掉：uv 装的执行 `uv tool uninstall mcp-manager-gateway`；pip 路线装的直接删 `%USERPROFILE%\.mcp-manager\venv` 整个目录。

唯一的注册表痕迹就是那条 Run 项，别的都不写系统目录。

## 版本

控制台 `v1.0.13`；上游服务端不在包内，首次按 `[8]` 时拉取当时的最新 tag。两者版本独立演进：控制台看 `MmgConsole.cs` 的 `ConsoleVersion`，服务端看 `pyproject.toml`。
