# 净卸 PureUninstaller

类似 Geek Uninstaller 的 Windows 卸载工具，增加了批量卸载、流氓软件一键清理和系统垃圾清理。WPF / .NET Framework 4.8，单个 exe（约 800 KB），需要管理员权限，支持 Windows 10 2004 以上和 Windows 11（x64），这些系统都自带 4.8，不用另装运行库。

在 [Releases](https://github.com/anicomplex/geek-uninstaller-wpf/releases) 下载。exe 没有数字签名，首次运行时 SmartScreen 可能会提示，点“更多信息 → 仍要运行”。

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/apps-dark.png">
  <img src="docs/images/apps-light.png" alt="软件列表：名称、厂商、版本、大小、安装日期、最近使用时间和次数">
</picture>

| 批量卸载 | 垃圾清理 |
|---|---|
| ![批量卸载确认窗口](docs/images/batch.png) | ![垃圾清理页](docs/images/junk.png) |
| **启动项** | **主题** |
| ![启动项页](docs/images/startup.png) | ![设置页的主题选择](docs/images/settings.png) |

## 功能

| | |
|---|---|
| 卸载 | 运行程序自带的卸载程序，结束后扫描残留的文件夹、快捷方式、注册表项、服务、计划任务、启动项、防火墙规则 |
| 强制卸载 | 用于卸载程序损坏或没出现在列表里的软件：选择或拖入程序、快捷方式、文件夹，查找相关文件和注册信息，删除前列出清单 |
| 安装监控 | 对比安装前后的变化，记录新增的文件、注册表项、服务和启动项，以后卸载时按记录清理 |
| 批量卸载 | 勾选多个程序依次卸载；识别 MSI、NSIS、Inno Setup、WiX、Squirrel 并使用静默参数，识别不出的弹出原卸载窗口 |
| 流氓软件清理 | 按规则库检查已安装程序、进程、服务、计划任务、启动项和被加入网址的浏览器快捷方式，一键清理 |
| 垃圾清理 | 临时文件、错误报告、旧日志、浏览器和软件缓存、开发工具缓存、失效的快捷方式、使用痕迹、回收站；旧更新、Windows.old、缩略图等调用 Windows 自带的磁盘清理组件。清理前列出大小和位置，有影响的默认不勾选 |
| 启动项 | 查看并开关登录启动项、计划任务和服务。停用不删除原有登记，可随时恢复；登录启动项与任务管理器共用同一个开关 |
| 定位弹窗 | 把准星拖到弹窗上，找出它属于哪个软件、由哪个启动项启动，然后卸载、强制卸载或结束进程 |
| 完整备份 | 卸载前保存整个软件，之后可以一键还原。是否默认备份、保留多久可以设置，也可以每次临时选择 |
| 恢复中心 | 还原完整备份的软件；逐项还原清理过的残留文件、注册表项、服务、计划任务和快捷方式，也可以撤销还原 |
| 诊断报告 | 把系统环境、自检、软件清单、错误和日志导出为 Markdown，自动替换用户名、电脑名、SID、邮箱、QQ 号和微信号，不联网 |
| 主题 | 亮色、暗色各 5 套，可跟随系统；Windows 11 22H2 起支持云母（Mica）背景；动态效果可关闭，并遵循 Windows 的动画设置 |
| 商店应用 | 列出并卸载 Microsoft Store 应用 |
| 使用情况 | 列出每个软件最近一次使用的时间和打开次数，可以排序，找出很久没用的软件。数据来自 Windows 自己的记录（UserAssist 和 BAM），只读，不联网 |
| 其他 | 搜索、排序、修改安装、移除条目、打开目录/注册表/官网、导出 HTML 与 CSV |

快捷键：`Enter` 卸载，`空格` 勾选选中的行，`F5` 刷新，`Ctrl+F` 搜索，`Esc` 清除搜索。

## 安全设计

- 所有删除都要通过 `SafetyGuard`：系统目录、用户文档、Program Files 等根目录、微软注册表项一律拒绝；扫描时和删除前各检查一次。
- 名称只做相等比较。目录里还装着其他程序、或同名程序仍在时，不会列为可删除。
- 安装监控里不能确定归属的变化只作记录，卸载时默认不勾选。文件关联（HKCR）不在记录范围内。
- 只是名称相近的项目标为“请核对”，默认不勾选，批量自动清理也不会碰。
- 文件默认进回收站（超出回收站容量的会被 Windows 直接删除）；注册表、服务、计划任务删除前备份到 `%LOCALAPPDATA%\PureUninstaller\Backup`，都可以在恢复中心还原。
- 还原时不覆盖现有内容，也只还原允许删除的位置。没有使用完整备份时，软件自带的卸载程序删掉的内容无法找回；清空回收站后残留文件也无法还原。
- 不会删除驱动类服务，避免影响开机。
- 垃圾清理只处理写明的位置（`JunkRules.cs`），不按扩展名全盘查找，也不碰浏览器的登录、密码和历史记录，以及聊天软件的聊天记录和文件。临时文件要 7 天没有改动，删除时独占打开并核对实际位置，防止有人用目录联接把删除引到别处。这部分直接删除，不能还原。

## 完整备份的做法

- 文件：运行卸载程序之前，为安装目录、数据文件夹、快捷方式和 MSI 安装缓存建立硬链接。卸载程序删掉的只是原来的文件名，内容仍在备份里，所以不用先复制一遍；不支持硬链接的磁盘改为复制。
- 注册表：卸载前后各读一遍 `SOFTWARE`、服务和环境变量，把消失的键和值存下来，文件关联、COM、MSI 登记和 `PATH` 都包括在内，不靠名称猜测。这一步通常要十几到三十秒。
- 找不到程序文件、读不到文件或空间不够时，不运行卸载程序。卸载后发现有文件变化不在备份里，会在恢复中心注明。
- 备份存放在软件所在的磁盘：系统盘是 `%ProgramData%\PureUninstaller\Backup`，其他磁盘是 `\PureUninstaller.Backup`，只有管理员能修改。
- 不包括商店应用。带驱动或需要激活的软件，还原后可能仍要重新安装或激活。

## 流氓软件规则

内置规则在 `src/PureUninstaller.Core/Rules/rogue-rules.json`，分两级：

- `Rogue`：默认勾选。
- `Optional`：有正常用户的软件（360、金山毒霸、腾讯电脑管家等），默认不勾选。

只有文件名相符、没有安装目录或服务名佐证的项目，无论哪一级都不默认勾选。

部分规则带有 `evidence`（依据）和 `source`（出处），整理自公开资料，没有逐条复核；多数是特定年份、特定版本的情况，不代表软件现状。输入法、网盘、办公、聊天和影音软件不在内置规则里（已停更的暴风影音除外）。

界面上的“编辑自定义规则”会打开 `%LOCALAPPDATA%\PureUninstaller\rogue-rules.user.json`，格式相同，`id` 与内置规则相同时覆盖内置规则。

## 构建

安装 .NET 10 SDK（只用于编译）后运行 `build.ps1`，结果是 `dist\PureUninstaller.exe`。也可以用 Visual Studio 2026 打开 `PureUninstaller.slnx`。

测试：`dotnet run --project tests/PureUninstaller.Tests`。测试使用临时目录和随机命名的注册表键、服务和计划任务，结束后删除，不会改动已安装的程序。服务、计划任务和回收站相关的测试需要管理员权限，在 Wine 下跳过。GitHub Actions 上还会真的安装 gsudo 和 Notepad++，备份、卸载、还原，再核对文件、权限和注册表；本机不设置 `PU_TEST_MSI`、`PU_TEST_NSIS` 就不会运行。设置 `PU_TEST_CLEAN` 会真的清理当前电脑的垃圾，不要在自己的电脑上设置。

上面的截图由 `tests/screenshots.ps1` 在 GitHub Actions 上拍摄，界面有变化时手动运行“截图”工作流即可更新。

推送到 `main` 后，GitHub Actions 在 Windows 上编译、运行测试，并逐页打开界面截图检查（`tests/ui-check.ps1`）。全部通过后，如果 `Directory.Build.props` 里的版本号还没发布过，就用 `CHANGELOG.md` 里对应的一节自动发布新版本。

## 保持单文件

程序只引用系统自带的程序集：JSON 用 `System.Web.Extensions`，新框架才有的少量 API 在 `Compat.cs` 里补齐，界面项目直接编译 Core 的源码。添加带 DLL 的 NuGet 包会破坏单文件，`build.ps1` 会检查并报错。

## 目录

```
src/PureUninstaller.Core   枚举、卸载、残留扫描、规则检测、垃圾清理（无界面依赖）
src/PureUninstaller        WPF 界面
tests/PureUninstaller.Tests
```

## 许可

[MIT](LICENSE)
