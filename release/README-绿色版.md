# MMG 控制台 v1.0.1 绿色版

单文件、免安装、删除即卸载。双击 `MMG控制台.exe` 就能用。

## 这是什么

`MCP Manager Gateway`（简称 MMG）是 MCP 服务的管理/懒加载网关。这个控制台是它的 Windows 桌面运维入口：环境自检与一键准备、启停服务、检查新版本、备份升级、开机自启。

## 目录结构

```
MMG控制台.exe              主程序，双击运行
README-绿色版.md           本说明
deploy\windows\            控制台与服务端共用的部署资源
  mmg-daemon.ps1           登录自启时用的守护脚本（异常退出自动重启）
  build-console.ps1        重新编译控制台的脚本
  MmgConsole.cs            控制台源码
  MMG.ico / MMG-logo.png   图标与标志
  .env.example             配置示例
```

## 运行前提（控制台会自己检查）

服务端是 Python 程序，需要 `uv` + Python 3.13。**不用手动折腾**：双击运行后看状态行——

- `环境: 就绪` → 直接 `[1]` 启动服务；
- `环境: 未就绪 —— 缺 ...` → 按 `[6]`，控制台会列出缺什么、怎么装，并可直接一键安装。

一键准备做三件事（约 200~400MB，需联网）：

1. 下载 uv 官方压缩包并解压到 `%USERPROFILE%\.local\bin`（不走 `install.ps1`，避免精简系统里 PowerShell Security 模块加载失败）；
2. `uv python install 3.13`（uv 自管解释器，不污染系统 Python）；
3. `uv tool install mcp-manager-gateway --python 3.13`（从 PyPI 装网关本体）。

任何一步失败都会打印可复制的命令，照着在 PowerShell 里跑即可。国内网络装包慢可加 `--index-url https://pypi.tuna.tsinghua.edu.cn/simple`。

## 菜单

```
  [1] 启动服务
  [2] 停止服务
  [3] 检查新版本（含更新说明，可直接升级）
  [4] 升级到最新版本
  [5] 自启设置（开 / 关）
  [6] 环境检测与准备（uv / Python 3.13 / mmg）
  [R] 刷新状态
  [0] 退出
```

颜色含义：**绿色**＝运行中且健康 / 已停止项里的"环境就绪"；**黄色**＝端口通但 `/healthz` 未通过 / 菜单项；**红色**＝已停止 / 环境缺件。

绿色版没有 `.git` 源码仓库，升级走 PyPI（`uv tool install mcp-manager-gateway==<版本> --force`）；从源码仓库跑的话仍走 git 标签快进。

## 配置

不建 `.env` 也能跑：默认 `127.0.0.1:8765`，数据落在 `<程序目录>\data`。

要改端口或数据目录，把 `deploy\windows\.env.example` 复制成 `deploy\windows\.env` 再改。**该文件必须保存为 UTF-8 with BOM**，否则中文路径会报 `OSError: [WinError 123]`。

## 日志

| 位置 | 内容 |
|---|---|
| `data\logs\console\mmg-*.log` | 服务启动与崩溃输出 |
| `data\logs\console\upgrade-*.log` | 升级全过程 |
| `%USERPROFILE%\.mcp-manager\daemon.log` | 守护进程 |
| `%USERPROFILE%\.mcp-manager\mmg-serve.err.log` | 守护拉起的子进程 stderr（崩溃现场） |

## 卸载

1. 控制台 `[5] 自启设置` → 关闭自启（删掉 HKCU Run 项）；
2. 删掉整个目录；
3. 想连服务端一起清掉，再执行 `uv tool uninstall mcp-manager-gateway`。

唯一的注册表痕迹就是那条 Run 项，别的都不写系统目录。

## 版本

控制台 `v1.0.1`，配套服务端 `1.6.9`。两者版本独立演进：控制台看 `MmgConsole.cs` 的 `ConsoleVersion`，服务端看 `pyproject.toml`。