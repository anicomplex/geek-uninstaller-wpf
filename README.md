# 净卸 PureUninstaller

类似 Geek Uninstaller 的 Windows 卸载工具，增加了批量卸载和流氓软件一键清理。WPF / .NET Framework 4.8，单个 exe（约 500 KB），需要管理员权限，支持 Windows 10 2004 以上和 Windows 11（x64），这些系统都自带 4.8，不用另装运行库。

> 目前只在 Wine 下测试过，还没有在真实的 Windows 上验证。商店应用、系统还原点、UAC 提示、云母背景和从资源管理器拖放文件在 Wine 下无法测试。

## 功能

| | |
|---|---|
| 卸载 | 运行程序自带的卸载程序，结束后扫描残留的文件夹、快捷方式、注册表项、服务、计划任务、启动项、防火墙规则 |
| 强制卸载 | 用于卸载程序损坏或没出现在列表里的软件：选择或拖入程序、快捷方式、文件夹，查找相关文件和注册信息，删除前列出清单 |
| 安装监控 | 对比安装前后的变化，记录新增的文件、注册表项、服务和启动项，以后卸载时按记录清理 |
| 批量卸载 | 勾选多个程序依次卸载；识别 MSI、NSIS、Inno Setup、WiX、Squirrel 并使用静默参数，识别不出的弹出原卸载窗口 |
| 流氓软件清理 | 按规则库检查已安装程序、进程、服务、计划任务、启动项和被加入网址的浏览器快捷方式，一键清理 |
| 诊断报告 | 把系统环境、自检、软件清单、错误和日志导出为 Markdown，自动替换用户名、电脑名、SID 和邮箱，不联网 |
| 主题 | 亮色、暗色各 5 套，可跟随系统；Windows 11 22H2 起支持云母（Mica）背景 |
| 商店应用 | 列出并卸载 Microsoft Store 应用 |
| 其他 | 搜索、排序、修改安装、移除条目、打开目录/注册表/官网、导出 HTML 与 CSV |

快捷键：`Enter` 卸载，`空格` 勾选选中的行，`F5` 刷新，`Ctrl+F` 搜索。

## 安全设计

- 所有删除都要通过 `SafetyGuard`：系统目录、用户文档、Program Files 等根目录、微软注册表项一律拒绝；扫描时和删除前各检查一次。
- 名称只做相等比较。目录里还装着其他程序、或同名程序仍在时，不会列为可删除。
- 安装监控里不能确定归属的变化只作记录，卸载时默认不勾选。文件关联（HKCR）不在记录范围内。
- 只是名称相近的项目标为“请核对”，默认不勾选，批量自动清理也不会碰。
- 文件默认进回收站（超出回收站容量的会被 Windows 直接删除）；注册表、服务、计划任务删除前备份到 `%LOCALAPPDATA%\PureUninstaller\Backup`，双击 `.reg` 可恢复。
- 不会删除驱动类服务，避免影响开机。

## 流氓软件规则

内置规则在 `src/PureUninstaller.Core/Rules/rogue-rules.json`，分两级：

- `Rogue`：默认勾选。
- `Optional`：有正常用户的软件（360、金山毒霸、腾讯电脑管家等），默认不勾选。

只有文件名相符、没有安装目录或服务名佐证的项目，无论哪一级都不默认勾选。

部分规则带有 `evidence`（依据）和 `source`（出处），整理自公开资料，没有逐条复核；多数是特定年份、特定版本的情况，不代表软件现状。输入法、网盘、办公、聊天和影音软件不在内置规则里（已停更的暴风影音除外）。

界面上的“编辑自定义规则”会打开 `%LOCALAPPDATA%\PureUninstaller\rogue-rules.user.json`，格式相同，`id` 与内置规则相同时覆盖内置规则。

## 构建

安装 .NET 10 SDK（只用于编译）后运行 `build.ps1`，结果是 `dist\PureUninstaller.exe`。也可以用 Visual Studio 2026 打开 `PureUninstaller.slnx`。

测试：`dotnet run --project tests/PureUninstaller.Tests`。测试使用临时目录和随机命名的 HKCU 键，不会改动已安装的程序。

## 保持单文件

程序只引用系统自带的程序集：JSON 用 `System.Web.Extensions`，新框架才有的少量 API 在 `Compat.cs` 里补齐，界面项目直接编译 Core 的源码。添加带 DLL 的 NuGet 包会破坏单文件，`build.ps1` 会检查并报错。

## 目录

```
src/PureUninstaller.Core   枚举、卸载、残留扫描、规则检测（无界面依赖）
src/PureUninstaller        WPF 界面
tests/PureUninstaller.Tests
```
