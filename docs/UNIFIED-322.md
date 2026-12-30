# 2.4.0（322）统一工程

2.4.0 的两种安装方式共用游戏核心。319 的打包核心与 321 的独立入口在同一份源码内维护。

## 独立版下载

[独立版 IPA（未签名）](https://github.com/Poshandka/StarDuo/releases/download/v2.4.0/StarDuo-2.4.0-Standalone.ipa) · [校验记录](../RELEASES/standalone/2.4.0.json)

在本版最新源码目录中用 `python3 tools/workflow.py standalone "<下载的独立版 IPA>"` 核对原件，随后自行签名安装。公开客户端含 SMAPI 和项目图标，排除了本地百科、游戏素材和前置 Mod 压缩包。需要前置时请单独导入。以下构建说明适用于希望在本机制作个人版本的用户。

## 如何选入口

| 使用场景 | 操作 | 更新时要保留的内容 |
| --- | --- | --- |
| iPhone 或 iPad 首次安装独立版 | 在 StarDuo 首页打开游戏文件，用本人 Steam 账号授权下载已购买的游戏 | 保留独立版应用。下载中断后可继续，校验通过才切换 |
| 独立版已有 PC 资源 | 把完整的 Windows Steam 正式版 1.6.15.24356 的 Stardew Valley 文件夹放到独立版 Stardew 的文稿根目录，从游戏文件进入本地校验 | 不要将文件放入 Mods 或 Saves。保留已验证目录与必要原件 |
| 已使用 Mac 或 Windows 打包版 | 仍可用原方法在本地生成 IPA，使用原签名身份原位更新 | 沿用 PC 打包版的原文稿。不要删除原 App 来切换版本 |

两种安装的桌面名称相同。通过原独立版首页的 Steam 与游戏文件入口识别，部署时核对原签名团队、应用标识与版本。两个旧应用各自保留原有沙盒，覆盖安装只更新匹配的应用。它们不会自动互相复制角色、存档或 Mod。

## 构建

Mac 构建机仍需项目支持的 Xcode、.NET 和合法 Steam 安装，用于生成并校验适配代码和资源索引。使用独立版的玩家可直接在设备上准备资源。先按 [README](../README.md) 配置工具链。在仓库根目录指定自己的 Steam 安装路径与源码外的新输出目录。

```sh
game="$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley"
out=$(mktemp -d)
python3 starduo.py "$game" --standalone --output "$out/standalone.ipa"
python3 starduo.py "$game" --output "$out/full.ipa"
python3 starduo.py "$game" --windows-kit --output "$out/windows-x64.zip"
```

- 三条命令按需任选。独立版使用 bcl 档，可加 `--simulator-out "$out/Simulator.app"`。PC 完整包仍可选 `--aot-profile bcl`，原有 `--update-only` 与 `--desktop` 入口保留。不要混用多个目标参数。
- 从 Windows 工具包完整解压后的目录运行 `.\starduo.cmd "D:\SteamLibrary\steamapps\common\Stardew Valley"`。操作细节见 [Windows 指南](WINDOWS.zh-CN.md)，开发版要用同版模板。
- 首次构建独立版（从本地构建 337 起也包括电脑打包所用的 iOS 宿主）默认读取固定的 Madeira 提交 `6d79c0113d247582daff8f3a59ddba6c0a0f93d9`。已有本地 Git 副本时，可设置 `STARDUO_MADEIRA_SOURCE`。只读取固定提交所需文件与许可声明，无需外接旧实验版、宿主副本或私有补丁。
- 开发输出仅在本机核对。勿上传游戏数据、凭据、个人文稿、构建缓存和私有验证报告。

## 维护位置

- [宿主](../PcCoreHost/PcCoreHost.csproj)共用 [Program.cs](../PcCoreHost/Program.cs) 的游戏入口、SMAPI、渲染、输入及存档逻辑。独立版按条件编入 [OnDeviceHost.cs](../Mobile/Home/OnDeviceHost.cs)，只在进入共用宿主前处理资源准备及已校验程序集加载。
- [Mobile](../Mobile/) 包含首页、Steam 通道、本地校验与修复。[生成器](../Mobile/prepare.py) 从同一份 [AssemblyPreparation](../AssemblyPreparation/Program.cs) 生成设备内适配逻辑。修改游戏适配后应同时验证两个入口。
- 更新时保留已验证版本。框架摘要改变会触发本地适配，校验通过才切换版本指针。再次启动应复用结果。失败时先保留旧目录，检查缺失原件再修复。
- [统一构建入口](../starduo.py) 和 [打包校验](../package_full_ipa.py) 区分完整包、更新包和设备下载包。独立版清单标记为 `on-device`。构建指纹包括独立版模块。正式发布前仍需重新检查固定输入、声明与输出清单。

## 回归与回退

按 [分层回归](TESTING.md) 使用独立工作目录。文件与授权用例无需连接个人设备。

```sh
python3 -B -m unittest discover -s tests -p test_standalone.py
dotnet run --project tests/FilesMods -c Release --artifacts-path "$out/fixtures"
# 先将 STARDUO_MADEIRA_SOURCE 指向含固定提交的本地 Git 仓库
bash tests/MobileSteam/check.sh
# 按时间顺序传入同一测试目录中采集的多次标题页报告的私有副本
python3 tests/MobileChecks/restart.py "$out/before.json" "$out/after.json" "$out/cold.json"
```

实际授权、下载安装、进度写入和设备身份需要单独验收。先将旧版文稿和配置导出到独立位置，核对文件清单及摘要。若出现异常，停止升级，保留新旧文稿与版本目录。使用 319 核心和 321 独立入口的只读基线在副本上验证回退兼容性，避免卸载、清空文稿或跨应用覆盖。

### 322 的本地证据

本轮项目代码基线为 319（`b1c41d7`）与 321（`1d8c7b0`）。统一构建实现为 `b3c6494`。构建、数据和验证副本分开存放。独立版与电脑打包版的游戏程序集来源不同，共用宿主并不保证运行性能相同。

- **源码与文件回归**　6 组核心检查通过，包括 86 项 Python 测试，未跳过。另跑 19 项文件用例，覆盖 200 项 Mod、同名冲突、停用、恢复、更新配置、存档目录迁移、容器改名和迁移中断。旧版本副本分别测试了补齐 4 份必要原件、修复 1 份资源、失败与取消时保留已验证版本。
- **Steam**　5 组本地 Swift 测试覆盖授权条件、链接校验、目录和下载节点选择、超时切换与续传状态。设备端编译使用固定提交的本地 Git 副本。没有使用用户凭据登录或重新下载整份游戏。
- **独立版**　Mac 源码生成 iPhone 和 iPad 通用 IPA，检查标识、共享文件与后台任务声明、图形接口及运行文件清单。独立包不含游戏本体。独立版和模拟器程序来自同轮构建，模拟器在 iOS 18.5 下运行。设备包没有签名安装。
- **本地导入**　iPhone 模拟器以独立版的本地导入入口处理受支持的 Windows Steam 目录。首次复制 3,572 项，移走输入目录后再次冷启动复用 3,572 项，复制 0 项。两次均有独立会话号，进入游戏标题界面。这里验证的是离线资源路径，没有模拟全系统断网。
- **独立版升级**　iPad 模拟器先用 321 导入，移出原目录后安装 322。对照存档占位、续玩、Mod 与配置共 60 个文件，摘要一致。4 项中启用 Content Patcher 和一项测试内容包，另外 2 项停用。首启用本地原件适配新框架，保留旧版校验记录，3,572 项原件和素材摘要一致。再次启动复用全部文件，版本指针和校验记录不再变化。
- **样本排除**　初始空内容包触发 Content Patcher 错误。另一次重启取到了前一进程最后一份报告。两者均不作为通过依据。改用带有效配置和数据修改的测试内容包，分别比对 321、322 及 322 重开后的独立会话、启用项、实际加载状态和错误字段。未验证内容包的所有游戏内效果。
- **保存与读档**　在独立模拟器的隔离测试目录中放入已有测试农场的副本，用基于仓库 MatrixProbe 的临时探针验证普通共享存档目录。便携宿主没有预编译版的存档根目录覆盖功能，探针只接受指向隔离测试目录中 Saves 的相对链接。游戏依次触发保存、保存完成和进入次日。退出后在新进程读档，农场 ID 相同，日期增加一天，角色标记与 17 个木材的标记、数量和品质一致。原测试农场摘要不变。没有使用用户的个人存档。
- **电脑打包**　用一份源码生成 Apple 设备独立版、Mac 源码完整包、Windows x64 工具包。以两个档位的模板分别在 Mac 上运行同一份打包后端，使用 Mac、Windows 的 Steam 目录各出一份完整 IPA。5 份完整 IPA 都逐项核对 3,561 个素材文件的 SHA-256，结果与独立版索引一致。两种桌面包均在 Mac 上生成，已做压缩包校验，没有启动两个桌面客户端。
- **构建过程**　Windows 默认工具包第一次与其他构建并行时，MSBuild 报告子进程提前退出（MSB4166）。在隔离临时目录中限制该次构建使用一个处理器，随后构建通过。未找到证明具体退出原因的日志。没有更改默认构建参数。
- **待实机复核**　在两种已有安装上分别归档个人文稿后，用原签名身份覆盖更新。确认 Steam 登录与下载、暂停和续传、本地修复、断网启动、可见与停用 Mod、个人存档和过夜后冷读档。另测 Windows 10/11 助手图形界面及桌面版进入游戏。未对性能、功耗或大型 Mod 组合做本轮结论。


### 构建来源

| 本地输出 | 实际构建提交 | 预编译档 | 说明 |
| --- | --- | --- | --- |
| 独立版 IPA 与模拟器 | `b3c6494` | bcl | 不含游戏本体 |
| Mac 源码完整 IPA | `147d171` | bcl | Mac Steam 输入 |
| Windows x64 工具包 | `6598939` | bcl | 默认档，含 Win10 入口 |
| Windows x64 工具包 | `92dbb7d` | game | 兼容档 |

这些提交之间只增加测试或文档，共用构建指纹 `2ce8b1096f23757d7a3c69c0ddf9c081f94213b7a61f36fae9c8fcfd218bb3ce`。本轮未更新用户的 iPad 和 iPhone。以上记录没有替代正式版在线校验。
