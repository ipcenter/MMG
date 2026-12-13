# MMG 控制台 v1.0.3 绿色版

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
MMG控制台.exe /netcheck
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
  [R] 刷新状态
  [0] 退出
```

颜色含义：**绿色**＝运行中且健康 / 已停止项里的"环境就绪"；**黄色**＝端口通但 `/healthz` 未通过 / 菜单项；**红色**＝已停止 / 环境缺件。

绿色版没有 `.git` 源码仓库，升级走 PyPI（先试 `uv tool install mcp-manager-gateway==<版本> --force`，uv 被拦就自动改走 venv + pip）；从源码仓库跑的话仍走 git 标签快进。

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
3. 想连服务端一起清掉：uv 装的执行 `uv tool uninstall mcp-manager-gateway`；pip 路线装的直接删 `%USERPROFILE%\.mcp-manager\venv` 整个目录。

唯一的注册表痕迹就是那条 Run 项，别的都不写系统目录。

## 版本

控制台 `v1.0.3`，配套服务端 `1.6.9`。两者版本独立演进：控制台看 `MmgConsole.cs` 的 `ConsoleVersion`，服务端看 `pyproject.toml`。