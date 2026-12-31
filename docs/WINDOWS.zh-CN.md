# 在 Windows 上用 StarDuo 2.4.0 打包

安装 Windows Steam 版《星露谷物语》**1.6.15.24356**（Steam 构建 16826371）。Windows 10 和 Windows 11 x64（Intel 或 AMD）共用同一份 x64 离线助手。助手会自动识别系统版本。打包在本机完成，无需 Mac、Xcode、Python 或 .NET SDK。

在 ZIP 所在的文件夹里打开 PowerShell，执行 `Get-FileHash .\StarDuo-2.4.0-Windows-x64.zip -Algorithm SHA256`。将结果与随包校验文件或 GitHub 同一版本发布页的 SHA-256 核对。若结果不一致，请停止解压并重新下载。

## 用打包助手生成完整 IPA 或桌面版

1. 将整个 ZIP 解压到一个新的可写文件夹，原 ZIP 留作修复工具用。保留 `tools`、`desktop`、`VERSION` 和 `ios-host.zip` 等文件，直接双击最外层的 **`StarDuo Builder.exe`**。请勿只复制 EXE 或在压缩包里运行。
2. 在 Steam 游戏库里右键《星露谷物语》，点「属性 → 已安装文件 → 浏览」。把含有 `Stardew Valley.dll` 和 `Content` 的游戏文件夹拖入助手，或点「选择」。已自动填入正确目录时可直接继续。
3. 给 iPhone 或 iPad 打包就保留「完整 IPA」，想在这台电脑上玩就选「Windows 桌面版」。确认「保存到」，默认是工具包内的 `output`。另选位置时，避开游戏目录和工具包的 `desktop` 子目录。
4. 断网打包时请取消勾选未缓存的前置 Mod。联网时可以任选 Content Patcher、SpaceCore 和 GMCM。点「环境详情」可查看工具与前置状态，也可以重新检测。缺少已选前置时，点「一键补齐」联网下载并校验。若提示工具缺失或损坏，可点同一按钮选择原 ZIP 恢复。工具包清单本身缺失时请重新完整解压。
5. 点右下角的绿色生成按钮。完成后点「打开所在文件夹」。重名文件会自动编号，旧文件保留。

| 选择 | 成品 | 使用方法 |
| --- | --- | --- |
| 完整 IPA | `Stardew-2.4.0.ipa` | 内含游戏资源，需自行签名后安装到 iOS 或 iPadOS 18.0 及以上设备。 |
| Windows 桌面版 | `Stardew-2.4.0-Windows-x64.zip` | 完整解压后双击 `Stardew\Stardew.exe`，保留旁边的文件。 |

从源码制作的工具包如仅有 `Start-IPA.cmd`，双击它会通过系统的 .NET Framework 4.x 编译并打开同一个助手。若报告模板或校验错误，请重新完整解压同一版本的工具包，避免混用新旧文件。

### 新增和替换的美化贴图

生成完整 IPA 或桌面 ZIP 时，助手会自动检查新增和替换的 XNB 美化贴图，按原路径保留并显示合计张数。例如，新增的 `Content/Portraits/Dobson.xnb` 只要能解码为有效贴图，就可以直接打包，无需移走文件或手动切换。

支持头像、人物、动物、建筑、家具、地图图块等贴图目录。新增贴图不会补回缺失的原版文件。文件能否在游戏中显示取决于游戏或 Mod 是否引用了该路径。

助手只读游戏目录。游戏程序、地图布局和数据仍须匹配原版。缺失原版文件、路径重名、大小写不符、链接、损坏或不支持的额外文件会中止打包。请把备份放在游戏目录外。Content Patcher 的美化包仍由「PC Mod」管理，最终显示效果取决于游戏内的加载顺序。

## 随包带入存档

先让角色过夜保存并退出游戏。选择 Steam 目录后，图形助手会默认选中所有完整的过夜存档和可用的 PC Mod。两个按钮分别显示已选数和扫描总数。成品含个人数据，请仅供自用。

点「存档」可逐项取消、清空、全选或更改目录。电脑存档一般在 `%APPDATA%\StardewValley\Saves`。选择包含各角色文件夹的 `Saves` 目录。只复制主存档、对应的 `SaveGameInfo` 和存在的 `spacecore-serialization.json`，跳过备份和临时文件。列表会说明无法带入的原因。

首次启动时只补入本机没有的农场，同名存档以本机为准。已经处理过的农场不会重复导入。要更新进度，请先备份，再通过存档管理手动导入。在加载依赖 Mod 的农场前，先检查游戏里的 Mod 是否已启用。

## 带上电脑里已安装的 Mod

**本地开发 SD-200（未发布）**　Windows 和 Mac 操作相同。在「本次打包内容」查看已选数量。点「存档」「Mod」或「前置框架」任意一行可更改选择。Mod 列表可按「全部」「已选择」「需处理」筛选。Windows 点选行、Mac 展开行可看路径、配置和检查结果。系统组件不计入待处理数，已核对的随包示例不出现在列表或处理记录中。

「前置框架」默认自动匹配，先使用电脑上的版本和配置。缺少必需的 Content Patcher、SpaceCore 或 GMCM 时，按实际选择匹配支持的版本。取消最后一个依赖它的 Mod 后就不再带入该框架。旧版手动选择会保留，可以点「前置框架」一行切回自动。缓存缺失时，点「一键补齐」联网获取所需框架。其他前置仍需自行安装。

底部显示「可以打包」时可直接生成。黄色提示会列出将跳过的数量，点提示可查看原因。缺少打包必需的组件时，生成按钮会停用。点红色提示进入「环境详情」，可重新检测或按提示补齐。

- Bush Bloom Mod 1.3.1（15792）等已核对的示例会自动跳过。Alternative Textures、Dynamic Reflections 和 Fashion Sense Buffs 的原版示例目录中也有可选扩展。需要使用时，请在 `Mods` 下独立安装扩展。主包和已有配置照常带入。
- BusLocations Continued 2.0.0 和 2.1.0 原版随附的沙漠站点会和主包分开列出，默认都勾选。取消站点可只带主包。

**有提示时**　打开「一键处理」。缺少前置时，按提示补齐文件，再点「补齐后重扫」。对「疑似示例」，只有确定不需要时才点「确认跳过示例」。对「需检查」或想保留的嵌套内容，请先备份，在副本里分开放到 `Mods` 下，再重扫。存档依赖的 Mod 请在读档前补齐。

选好游戏后，点「PC Mod」查看游戏目录下的 `Mods`。可直接把 SMAPI Mod 的 ZIP 或解压文件夹放进 `Mods`，默认选中全部可用项。一个 ZIP 中的多个 Mod 可以分开选。同 ID 同时有文件夹和 ZIP 时，优先使用文件夹及其中的配置。可以搜索、逐项勾选、全选可用项或清空。缺少前置、清单冲突、入口无效的条目会列出原因。补齐文件后点「重新扫描」。清单通过的代码 Mod 仍需在游戏中验证。

- 勾选内容包会一起选中所需前置。取消某个前置时也会取消依赖它的项目。已有同名内置前置时，如需电脑里的版本和配置，请先取消对应的内置选项。星露谷扩展和里奇赛德村请各自使用同一发行包里的全部组件，另备所需的 Farm Type Manager 和 Custom Companions。
- 从本地开发版 318 起，重扫发现已选项缺失、清单变化或不可用时会暂停生成。打开「PC Mod」查看项目。恢复原文件后重新扫描可找回选择。要换版本，请核对并勾选新版，再明确确认当前清单。取消确认会保留待复核状态。
- 若「Mod 管理」报告随包导入失败，按标识检查 ZIP 和 manifest.json，修复后重新打包并原位更新。不要为重试而卸载应用。若存档依赖失败的项目，请补齐依赖再游玩。

- 只在本机打包。新 Mod 连同原有配置一起带入，成品可能含个人设置，请勿分发。首次导入后到游戏「Mod 管理」勾选启用。更新时请沿用原签名和应用标识覆盖安装，保留应用文稿，不要卸载或清空。已安装的同 ID 版本、配置和勾选状态以设备为准。要主动升级已有 Mod，请用「导入/更新」。

## 用命令行生成完整 IPA（可选）

在解压后含有 `starduo.cmd` 的文件夹里打开 PowerShell，把引号中的路径换成自己的 Steam 游戏目录。

```powershell
.\starduo.cmd "D:\SteamLibrary\steamapps\common\Stardew Valley"
```

成品在工具包内的 **output\Stardew-2.4.0.ipa**。重复运行会保留上次的文件，依次生成 `Stardew-2.4.0 (2).ipa`、`Stardew-2.4.0 (3).ipa`。可以在命令末尾加 `--output "D:\Output\Farm.ipa"` 指定一个新的文件名。

工具包自带 x64 运行环境和对应的 iOS 模板。这个步骤可以断网完成，无需安装 .NET、Xcode 或连接 Mac。工具核对游戏程序、素材和成品，成功后显示完整路径和 SHA-256。用自己的签名方式安装到 iPhone 或 iPad，最低系统版本为 18.0。

如果提示游戏版本不匹配，请先核对 Steam 版本。有「游戏素材检查」功能的图形助手在生成 IPA 和 Windows 桌面版时都会自动列出 `Content` 里的异常文件。命令行仍使用原有校验提示。

| 检查结果 | 建议操作 |
| --- | --- |
| 缺失、大小或内容不符 | 先备份替换过的素材，再到 Steam 的「属性 → 已安装文件」中验证游戏文件的完整性。 |
| 多余 | 确认目录和文件类型。助手只接受支持的 XNB 贴图。请将备份放在游戏目录外，不要删除原件。 |
| 路径大小写不同 | 按清单将文件或文件夹先改为临时名称，再改成箭头右侧的原版名称。 |
| 无法读取、不支持的链接 | 关闭占用文件的程序，核对权限，使用已下载到本机的真实文件夹。 |

可以复制清单或打开游戏目录。所有路径都相对于 `Content`，检查不上传、移动或删除游戏文件。处理后点「重新检查」，通过后点生成按钮。复查不自动生成成品。助手的「一键补齐」只处理助手组件和前置 Mod。无需清空存档或 `Mods` 文件夹。

工具包会从你的 Steam 游戏生成副屏百科、桌面图标和存档读写组件。这些内容只进入你自己生成的 IPA。想从源码重建离线工具包时可参考 [Mac 构建指南](https://github.com/Poshandka/StarDuo/blob/main/docs/BUILD.zh-CN.md)。

### 可选的内置前置 Mod

图形助手记住你的选择。首次使用会勾选已有的有效缓存，全新工具包默认不选，直接离线打包即可。勾选仅决定内置哪些前置，进入游戏后由 Mod 管理按需启用。即使保留着缓存，取消勾选的项目也不会随新成品打包。

通用包的命令行参数 `--frameworks cp,spacecore,gmcm` 支持任选组合，用 `--frameworks none` 排除所有前置。省略此参数时，普通打包命令全程离线。如果要把 Content Patcher 2.9.1、SpaceCore 1.28.4 和 Generic Mod Config Menu 1.16.0 一起装进 IPA，第一次联网时使用下面这条命令。

```powershell
.\starduo.cmd "D:\SteamLibrary\steamapps\common\Stardew Valley" --with-frameworks
```

工具从固定的公开地址下载这三个前置并核对 SHA-256。原始 ZIP 保存在工具包内的 `framework-cache`。此后用普通命令即可离线复用，也可以将这个缓存一起复制到离线电脑上。三个前置在 App 内默认关闭，会随需要它们的 Mod 启用。

### 在 iPhone 或 iPad 上导入 Mod 和 Steam 存档

更新前请先备份存档和 Mod。使用新版工具包重新生成完整 IPA，沿用原签名和 App 标识覆盖安装，保留原应用。

打开一次 Stardew，在「文件 → 我的 iPhone 或我的 iPad → Stardew」即可看到两个文件夹。将整个农场文件夹复制到 `Saves`，再从游戏标题页点「加载」。将 Mod ZIP 或解压后的文件夹复制到 `Mods`，回到 App 即会自动导入。在模组管理中勾选后，下次启动游戏时加载。

- 启动游戏前打开「Mod管理 → 导入/更新」。可以选 ZIP 或解压后的 Mod 文件夹，也可以打开上级目录，勾选多个包后导入。更新时仅替换相同标识、版本号明确更高的正式版本，保留勾选状态和根目录的 `config.json`。通过「文件」自动导入时会跳过已装的 Mod。请另行备份自定义文件。[更新详情](https://github.com/Poshandka/StarDuo/blob/main/README.md#mod-update)
- 将整个 `角色名_数字` 存档文件夹传到设备上，ZIP 请先解压。在「存档中心」点「导入存档」（公开版 2.4.0 叫「导入农场文件夹」），进入该文件夹后点「打开」。导入成功后，从游戏标题页点「加载」。

## Windows 10 x64 提示 CET 错误

通用包内的 `StarDuo Builder.exe` 和 `starduo.cmd` 自动使用适合当前系统的启动程序。请不要单独双击 `tools` 内的程序。

如果旧工具包启动时报 `Your Windows doesn't fully support CET`，请在新的可写目录完整解压上面的 2.4.0 通用包，在该目录打开 PowerShell，先运行 `.\starduo.cmd --help`。看到 `Usage` 后，再运行上面的 Steam 目录命令。

Windows 10 启动程序采用微软提供的应用级 CET 选项。与常规程序相比，IPA 打包器少一层硬件栈保护，作用范围仅限本地进程。具体兼容性仍取决于 Windows 10 的系统构建号。[微软的 CET 兼容说明](https://learn.microsoft.com/en-us/dotnet/core/compatibility/interop/9.0/cet-support)

在同一离线包里加上 `--desktop` 即可制作 Windows 桌面游戏。这个入口用包内的 Python 打包，生成的 `Stardew.exe` 使用 Steam 游戏自带的 .NET 6 运行环境。

## 用命令行生成 Windows 桌面版（可选）

在源码目录或离线工具包内运行以下命令。源码会从固定来源获取构建工具，离线工具包已备好这些组件。完成后解压整个 `output\Stardew-2.4.0-Windows-x64.zip`，双击 `Stardew\Stardew.exe`。

```powershell
.\starduo.cmd --desktop "D:\SteamLibrary\steamapps\common\Stardew Valley"
```

离线工具包里的桌面打包命令也支持 `--with-frameworks`，与 IPA 共用同一个前置缓存。用源码直接制作桌面版时会自动准备这三个前置。

电脑按 F8 查看六位配对码，在同一局域网内用 iPhone 上的 Stardew 选择这台电脑即可连接。Windows 如询问网络权限，允许游戏在当前的专用网络通信。

## iOS 的 BCL 预编译档

在 Mac 上运行 `python3 starduo.py "/你的/Steam/游戏目录" --windows-kit --aot-profile bcl` 可以重新生成工具包。把新工具包交给 Windows 用户后，原有的一条命令继续有效。已有工具包的原生宿主在 Mac 生成时就选定了档位。2.4.0 离线套件默认使用 `bcl`，需要旧编译配置时可显式传入 `--aot-profile game`。`bcl` 对公开预编译模块启用 LLVM，并额外预编译 `System.Linq` 和 `System.Collections`，两档都保留用户游戏和 Mod 的解释执行。完整 `all` 档仅用于 Mac 上为自己构建的 IPA。

## iOS 图标与双平台模板

Mac 和 Windows 助手从相同的 Steam 内容合成星空标题图标。希望在两台电脑使用同一张自定义图标时，将 1024 × 1024、8 位非交错 RGB 或 RGBA 的 `AppIcon.png` 放在 Windows 助手 EXE 旁或 `%APPDATA%\StarDuoBuilder` 下。EXE 旁的文件优先。Mac 使用 `~/Library/Application Support/StarDuoBuilder/AppIcon.png`。重新打包后生效。

维护者可参考 [Mac 助手说明](../packaging/mac-builder/README.md) 导出共用的 iOS 模板。离线打包不需要用户安装 Xcode。模板在电脑上打包时已经固定编译选项，旧工具包需要整体更新。

## 在打包助手中检查更新

从构建 276 开始，点击顶部木牌上的「检查更新」或版本号可检查 [GitHub 最新正式版](https://github.com/Poshandka/StarDuo/releases/latest)。助手平时不检查更新。确认更新后，助手会自动下载对应平台的完整压缩包，校验大小和 SHA-256，原位替换并重启。请把助手放在独立且可写的本机目录。更新助手不会更新系统或已安装的游戏。要更新手机或平板，请重新生成 IPA，备份后用原签名身份和应用标识安装。
