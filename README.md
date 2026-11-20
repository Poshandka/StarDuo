# StarDuo 2.0

[English](README.en.md) · [2.0 版本说明](RELEASES/2.0.md) · [Mac 构建指南](docs/BUILD.zh-CN.md) · [Windows 指南](docs/WINDOWS.zh-CN.md) · [旧版 1.0](https://github.com/Poshandka/StarDuo/releases/tag/v1.0)

在 iPad 或展开的 Duo 上竖着玩《星露谷物语》，上半屏看农场，下半屏整理背包、看地图、和村民对话，虚拟按键放在副屏两侧。普通 iPhone 可以横屏游玩，也可以给同一局域网里的 iPad、Mac 或 Windows 电脑当副屏。

StarDuo 2.0 使用 **Steam 版 1.6.15.24356** 的 PC 游戏核心。用自己的游戏文件可以在本机生成完整的未签名 IPA，也可以生成 Mac 或 Windows 桌面版。手机端安装后显示为 **Stardew，构建 144**。

## 游戏和副屏

| 功能 | 玩的时候怎么用 |
| --- | --- |
| 主屏触控 | 点地面让角色跑过去，点村民对话，点树或石头会从背包选用合适的工具。双指捏合可以缩放画面。「按键布局与慢走区域」可以调整左摇杆内圈的大小。 |
| 随身背包和箱子 | 打开随身背包时，仍可用摇杆移动主屏上的角色。拖拽物品可换位，还能拆半、合并同类堆叠或一键整理。打开箱子后，可在副屏存取物品、补齐箱内已有的堆叠或整理箱子。 |
| 地图、日历和对话 | 在副屏查看地图、日历、社交、任务日志和技能。对话时点空白处逐句继续，出现选择题后点具体选项。切到地图后，可用「返回对话」回到原句。 |
| 制作和离线百科 | 从背包点「制作」查看已学配方、所需材料并制作物品。「查百科」可从物品跳到来源、用途、配方和相关任务，也可从社交页打开村民条目。资料由本机游戏文件生成，随应用安装，可离线查阅。 |
| 横屏工具栏 | 游戏画面横屏铺满，屏幕按键可以手动隐藏。普通 iPhone 的工具栏在原位放大到 1.2 倍，支持点选、拖动换位和拖出丢弃。日期、金钱、生命和能量条靠近右侧边缘。 |
| 手机端 Mod | SMAPI 4.5.2 默认关闭。需要时在 App 设置里打开，导入兼容的 Mod ZIP。副屏「更多」里的 Mod 页面可勾选启用或停用、删除和查看缺失依赖。重启游戏后可以核对实际加载状态。 |

## 局域网副屏与多人农场

**用 iPhone 当副屏。** 让两台设备连到同一局域网，在 iPad 上进入游戏，或在 Mac、Windows 游戏里按 **F8** 查看配对码。在 iPhone 的 Stardew 首页点「用 iPhone 作为副屏」，选择主机，首次连接按提示输入六位码。下次可直接选择已配对的主机。两块屏幕操作同一个角色。

**两个人一起玩农场。** 两位玩家各自启动游戏，在游戏的合作菜单里由一方开房、另一方加入，各自控制一名农夫。早期 PC 核心适配版在 Mac 宿主和 Duo 模拟器间验证过双方轮流开房，两端都看到了两名玩家。构建 144 的 Mac 与 iOS 真机农场联机，以及锁屏后重新加入农场，仍待实测。

## 机型、系统与验证情况

| 设备 | 要求与布局 |
| --- | --- |
| iPhone | 应用最低要求 iOS 18.0。普通 iPhone 的游戏和副屏模式均为横屏。 |
| iPad | 应用最低要求 iPadOS 18.0。横屏使用整块屏幕，竖屏时游戏和副屏上下各占一半。也可作为 iPhone 副屏的主机。 |
| iPhone Duo | 使用同一个 IPA。展开后竖屏上下各半，也可切换横屏。展开布局有 Duo 模拟器验证记录。 |
| Mac | 本机制作使用 Apple 芯片 Mac。桌面 App 声明的最低系统为 macOS 12.0，Apple 芯片运行 Steam 的 x64 游戏程序需 Rosetta。制作 IPA 另需能运行 Xcode 27.2 的系统。 |
| Windows | Windows 11 x64，Intel 或 AMD 64 位处理器。可制作 Windows 桌面版，使用匹配的离线工具包还可制作 IPA。 |

iPhone 12 和 iPad（第 10 代）都满足上述系统版本要求。其他机型可查 Apple 的兼容清单。[iOS 18 机型](https://support.apple.com/zh-cn/104985) · [iPadOS 18 机型](https://support.apple.com/zh-cn/104986)

此前的构建已用实体 iPad 作主机、iPhone 17 作副屏完成配对。构建 144 已编译并校验 iOS 真机更新包，最新横屏工具栏和状态条的位置仍待真机复测。Windows 打包曾在 Windows 11 ARM64 的 x64 兼容环境跑通，Intel 和 AMD 实体电脑上的验证仍待补充。

## 制作完整 IPA

### Apple 芯片 Mac

安装 Xcode 27.2、iPhoneOS 27.2 SDK 和 Python 3.12 或更高版本。下载并解压源码，在项目目录打开终端，把引号里的路径换成自己的 macOS Steam 游戏目录。

```sh
python3 starduo.py "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley"
```

成品是 `~/Downloads/Stardew-2.0.ipa`，内含游戏资源，自行签名后安装。首次构建会下载公开依赖，以后可复用缓存。设备已单独导入游戏资源时，Mac 命令可加 `--update-only` 生成较小的更新包，沿用原签名和应用标识覆盖安装。先前一直用包内资源的设备可继续用完整 IPA 更新。[Mac 构建与图标设置](docs/BUILD.zh-CN.md)

### Windows 11 x64

**在 Windows 生成 IPA，先要取得构建 144 的 Windows x64 离线工具包。** GitHub 提供源码和制作方法。维护者可在配好环境的 Apple 芯片 Mac 上运行 `python3 starduo.py --windows-kit "/自己的 Steam 游戏目录"` 制作工具包。[离线工具包制作说明](docs/BUILD.zh-CN.md)

完整解压工具包，在工具包目录打开 PowerShell，将路径换成自己的 Windows Steam 游戏目录。

```powershell
.\starduo.cmd "D:\SteamLibrary\steamapps\common\Stardew Valley"
```

成品是 `output\Stardew-2.0.ipa`，重复运行会保留已有文件。工具包自带运行环境和匹配的 iOS 模板，会核对 11 个游戏程序文件与 3,561 个素材文件，打包过程可全程离线。安装到设备前需自行签名。[Windows 操作步骤](docs/WINDOWS.zh-CN.md)

## 制作桌面版

两种桌面版都可以直接从源码制作。把示例路径换成对应平台的 Steam 游戏目录。Windows 首次从源码构建时会联网下载工具，也可以使用同版本离线工具包。

| 平台 | 在项目目录运行 | 解压成品后打开 |
| --- | --- | --- |
| Apple 芯片 Mac | `python3 starduo.py --desktop "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley"` | 「下载」里的 `Stardew-2.0-Mac.zip` → `Stardew.app` |
| Windows 11 x64 | `.\starduo.cmd --desktop "D:\SteamLibrary\steamapps\common\Stardew Valley"` | `output\Stardew-2.0-Windows-x64.zip` → `Stardew\Stardew.exe` |

桌面版通过 SMAPI 加载 iPhone 副屏组件。解压后请保留整个游戏文件夹。

## 项目来源与声明

StarDuo 的 Apple 宿主和部分触控界面沿用 nxnative 的代码，双屏交互设计受 SV3DS 启发。[nxnative](https://github.com/seedds/nxnative) · [SV3DS](https://github.com/gonzalo-araoz/SV3DS-releases)

StarDuo 是独立维护的玩家项目，与 ConcernedApe、任天堂和 Valve 没有官方关系。游戏、素材和商标归各自权利人所有。开源许可适用于本项目相应的代码和组件。分发游戏素材或修改后的游戏程序，需要另有相应的授权。[许可证与组件说明](LICENSES.txt)

GitHub 只提供适配源码、构建方法和校验信息。请使用自己有权使用的 Steam 游戏，在本地制作和保存安装包。游戏文件、提取的素材、生成的百科、个人存档、配对资料和签名证书都请留在本机。请勿在仓库中分享或索取游戏文件、密钥或未经授权的下载链接。

如果你认为某个文件或发布页面侵犯了你的版权或商标权，可向 GitHub 提交该页面的链接，说明涉及的内容。[GitHub 版权与商标反馈](https://docs.github.com/en/site-policy/content-removal-policies/submitting-content-removal-requests)
