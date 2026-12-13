# MMG 控制台 v1.0.0 绿色版

单文件、免安装、删除即卸载。双击 `MMG控制台.exe` 就能用。

## 这是什么

`MCP Manager Gateway`（简称 MMG）是 MCP 服务的管理/懒加载网关。这个控制台是它的 Windows 桌面运维入口：启停服务、检查新版本、备份升级、开机自启。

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

## 使用前提

控制台负责「管」，不负责「装」。启动服务前需要先装好服务端：

```powershell
uv tool install --editable <仓库目录> --python 3.13
```

`mmg` 会落到 `%USERPROFILE%\.local\bin\mmg.exe`，控制台自动去那儿找。

## 菜单

```
  [1] 启动服务
  [2] 停止服务
  [3] 检查新版本（含更新说明，可直接升级）
  [4] 升级到最新版本
  [5] 自启设置（开 / 关）
  [R] 刷新状态
  [0] 退出
```

状态行颜色含义：**绿色**＝运行中且健康；**黄色**＝端口通但 `/healthz` 未通过；**红色**＝已停止。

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
2. 删掉整个目录。

唯一的注册表痕迹就是那条 Run 项，别的都不写系统目录。

## 版本

控制台 `v1.0.0`，配套服务端 `1.6.9`。两者版本独立演进：控制台看 `MmgConsole.cs` 的 `ConsoleVersion`，服务端看 `pyproject.toml`。