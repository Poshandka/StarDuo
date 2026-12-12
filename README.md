# StarDuo 2.2.7

构建 236 · [本版改动](RELEASES/2.2.7.md) · [GitHub 发布页](https://github.com/Poshandka/StarDuo/releases/tag/v2.2.7)

[下载项目源码 ZIP](https://github.com/Poshandka/StarDuo/releases/download/v2.2.7/StarDuo-2.2.7-source.zip) · [Windows x64 离线工具包](https://github.com/Poshandka/StarDuo/releases/download/v2.2.7/StarDuo-2.2.7-Windows-x64.zip) · [Windows 10 x64 兼容包](https://github.com/Poshandka/StarDuo/releases/download/v2.2.7/StarDuo-2.2.7-Windows10-x64.zip) · [English](README.en.md) · [2.2.7 版本说明](RELEASES/2.2.7.md) · [Mac 构建指南](docs/BUILD.zh-CN.md) · [Windows 指南](docs/WINDOWS.zh-CN.md) · [旧版 1.0](https://github.com/Poshandka/StarDuo/releases/tag/v1.0)

在 iPad 或展开的 Duo 上竖着玩《星露谷物语》，上半屏看农场，下半屏整理背包、看地图、和村民对话，虚拟按键放在副屏两侧。普通 iPhone 可以横屏游玩，也可以给同一局域网里的 iPad、Mac 或 Windows 电脑当副屏。

StarDuo 2.2.7 使用 **Steam 版 1.6.15.24356** 的 PC 游戏核心。用自己的游戏文件可以在本机生成完整的未签名 IPA，也可以生成 Mac 或 Windows 桌面版。手机端安装后显示为 **Stardew**。[当前源码的构建号](APP_BUILD)

构建 236 支持外接键盘，iPad 还可用鼠标和触控板。按 Esc 可以关闭菜单，鼠标指向物品就能看到说明。进入矿井或骷髅洞时，适配的光影 Mod 会让游戏使用原版光影，离开后恢复你的设置。[键盘鼠标操作](#键盘鼠标) · [帧率与副屏设置](docs/PERFORMANCE-228.zh-CN.md)

## 制作完整 IPA

先在本机的 Steam 库里右键《星露谷物语》，选择「属性 → 已安装文件 → 浏览」。下面两条命令都要把引号里的示例路径换成这个游戏文件夹的路径。

### Intel Mac 和 Apple 芯片 Mac

安装原生架构的 Python 3.12 或更高版本。Intel Mac 选 **Xcode 26.3 Universal**（iPhoneOS 26.2 SDK），Apple 芯片 Mac 选 **Xcode 27.2**（iPhoneOS 27.2 SDK）。打开一次 Xcode 完成设置。下载并解压项目源码，在含有 `starduo.py` 的文件夹打开终端。两种 Mac 都在本机从源码编译，包括游戏核心和副屏。[Apple 开发工具下载](https://developer.apple.com/download/all/)

```sh
python3 starduo.py "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley"
```

成品是 `~/Downloads/Stardew-2.2.7.ipa`，内含游戏资源，自行签名后安装。首次构建会下载公开依赖，以后可复用缓存。设备已单独导入游戏资源时，Mac 命令可加 `--update-only` 生成较小的更新包，沿用原签名和应用标识覆盖安装。先前一直用包内资源的设备可继续用完整 IPA 更新。[Mac 构建与图标设置](docs/BUILD.zh-CN.md)

<a id="windows-11-x64"></a>

### Windows x64

Intel 或 AMD 的 Windows 11 电脑使用常规离线工具包。Windows 10 x64 遇到 CET 启动报错时选兼容包。请使用对应的 2.2.7 工具包。[下载工具包](https://github.com/Poshandka/StarDuo/releases/download/v2.2.7/StarDuo-2.2.7-Windows-x64.zip) · [下载 Windows 10 兼容包](https://github.com/Poshandka/StarDuo/releases/download/v2.2.7/StarDuo-2.2.7-Windows10-x64.zip) · [制作步骤](docs/BUILD.zh-CN.md)

完整解压工具包，在含有 `starduo.cmd` 的文件夹打开 PowerShell。

```powershell
.\starduo.cmd "D:\SteamLibrary\steamapps\common\Stardew Valley"
```

成品是 `output\Stardew-2.2.7.ipa`，重复运行会保留已有文件。工具包自带运行环境和匹配的 iOS 模板，会核对 11 个游戏程序文件与 3,561 个素材文件，打包过程可全程离线。安装到设备前需自行签名。[Windows 操作步骤](docs/WINDOWS.zh-CN.md)

## 制作桌面版

两种桌面版都可以直接从源码制作。把示例路径换成对应平台的 Steam 游戏目录。Windows 首次从源码构建时会联网下载工具，也可以使用同版本离线工具包。

| 平台 | 在项目目录运行 | 解压成品后打开 |
| --- | --- | --- |
| Intel Mac 或 Apple 芯片 Mac | `python3 starduo.py --desktop "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley"` | 「下载」里的 `Stardew-2.2.7-Mac.zip` → `Stardew.app` |
| Windows 11 x64 | `.\starduo.cmd --desktop "D:\SteamLibrary\steamapps\common\Stardew Valley"` | `output\Stardew-2.2.7-Windows-x64.zip` → `Stardew\Stardew.exe` |

桌面版通过 SMAPI 加载 iPhone 副屏组件。解压后请保留整个游戏文件夹。

## 键盘鼠标

请使用本版源码或配套的 2.2.7 离线工具包。iPhone 支持外接键盘，iPad 另外支持鼠标和触控板。接好设备后直接操作，无需在游戏里配对。

| 操作 | 默认用法 |
| --- | --- |
| 移动和菜单 | 按住 WASD 移动，E 或 Esc 开关菜单。没有 Esc 时按 ⌘ 加英文句号。 |
| 选择工具 | 按 1 到 0、减号、等号，依次选工具栏的 12 格。 |
| 使用与交互 | iPad 上左键使用工具。想拆空熔炉时，站到旁边、选好镐，对准熔炉按住左键。右键用于互动、收取成品或对话。背包里按住 Shift 点右键可按游戏规则拆分。 |
| 悬停和滚动 | 指向物品看提示。滚轮或触控板双指滑动可以换工具，也能在支持滚动的菜单里翻页。副屏保留系统指针。 |
| 输入文字 | 先选中起名框或聊天框，用系统输入法选字。输入中文时先确认候选，再按回车提交。 |

在 App 设置的「操作」里可以关闭「键盘鼠标支持」，也可以单独调整「使用键鼠时隐藏触控按键」「隐藏系统指针」「滚轮方向」「滚轮灵敏度」和「Esc 替代键」。改动在下次启动游戏时读取。启用反引号后，编辑文字时仍可正常打出反引号。触摸屏幕或操作手柄可恢复原有的触控布局。移动端短按右摇杆不再打开聊天框，长按仍可打开表情。关闭键鼠支持后，指针点击回到触摸处理。

在「键盘与鼠标」里可以交换移动键、菜单键、工具栏快捷键等，iPad 还可互换鼠标左右键。用鼠标拖动背包中的物品，松开到另一个背包格可放下或交换。商店里按住商品半秒后可连续购买，移开或松开停止。续购只适用于原版金币交易，商品变化时会停下。

普通箱子可单击存取，也可以把物品拖到另一侧。绿框表示可接收，红框表示放不下，拖回原格会取消。游戏按原版规则堆叠和选格。商店长按时快速移出再移回也会停止续购。开启「菜单与对话降帧」后，iPad 移动鼠标、拖动和滚动时可恢复设置的帧率，停止操作约 1 秒后回到 30 帧。单人游戏中，副屏未显示时，鼠标在原版背包或商店静置约 10 秒后按 20 帧绘制，游戏更新速度不变。温控和帧率上限始终生效。

「手柄按键映射」里的实体摇杆死区默认 18%，可调到 13% 至 40%。手柄轻微漂移时可以调大。触屏摇杆的慢走范围单独设置。切换输入方式后，已经按住的摇杆需要回中再拨动。

实际按键跟随游戏与 Mod 的绑定。系统保留的快捷键不会交给游戏。触控板右键需要在 iPad 系统设置中启用辅助点按。游戏区域的键鼠不会触发触控寻路。用手指点普通矿井或骷髅洞的下行梯时，角色会先走到可操作的位置再下层，点竖井仍需确认。

[键鼠回归检查与已知限制](docs/INPUT-228.zh-CN.md)

## 游戏和副屏

| 功能 | 玩的时候怎么用 |
| --- | --- |
| 主屏触控 | 点地面跑过去，点村民对话，点树或石头自动选工具。选中箱子等可放置物品后，单点目标地块即可放置。选中食物或饮料，再点自己的角色即可确认食用。双指捏合可缩放画面。「按键布局与慢走区域」可以调整左摇杆内圈的大小。 |
| 应用设置 | 从构建 202 起，设置界面使用简体中文，游戏语言可单独选择。帧率默认隐藏，需要时可在「游戏 → 显示帧率」开启。 |
| 手柄键位 | 从构建 201 起，触屏、副屏及连接到 iPhone 或 iPad 的手柄默认使用 Xbox 布局，A 在下、B 在右、X 在左、Y 在上。已有自定义手柄映射会保留。在 App 设置或游戏内「按键设置」打开「手柄按键映射」，可逐键改绑、取消绑定，或点「恢复默认映射」切回 Xbox 布局。选到已分配的键会自动互换。改动立即生效，重启后保留。手柄连在副屏 iPhone 上时，从副屏左下角的连接图标进入。 |
| 随身背包和箱子 | 打开随身背包时，仍可用摇杆移动主屏上的角色。拖拽物品可换位，还能拆半、合并同类堆叠或一键整理。打开箱子后，可在副屏存取物品、补齐箱内已有的堆叠或整理箱子。 |
| 地图、日历和对话 | 在副屏查看地图、日历、社交、任务日志和技能。对话时点空白处逐句继续，出现选择题后点具体选项。切到地图后，可用「返回对话」回到原句。 |
| 制作和离线百科 | 从背包点「制作」查看已学配方、所需材料并制作物品。「查百科」可从物品跳到来源、用途、配方和相关任务，也可从社交页打开村民条目。资料由本机游戏文件生成，随应用安装，可离线查阅。 |
| 横屏工具栏 | 游戏画面横屏铺满，屏幕按键可以手动隐藏。普通 iPhone 的工具栏在原位放大到 1.2 倍，支持点选、拖动换位和拖出丢弃。iPad 工具栏随可用空间缩放，位于底部时与右侧精力条底边对齐。日期、金钱、生命和能量条靠近右侧边缘。 |
| iPad 游戏界面 | 构建 209 起，背包、商店、任务、游戏 HUD 和使用游戏菜单的 Mod 默认略小。全尺寸横屏最多缩小约 10%，竖屏分屏和小窗口的减幅更轻。可在游戏选项中微调界面大小，农场视野可单独缩放。 |
| 手机端 Mod | 构建 208 起，打开 App 设置里的「Mod管理」查看已安装列表，构建 209 起，点左上角「导入Mod」直接打开「文件」。单个 ZIP 可直接选，单个已解压的 Mod 可进入其文件夹后点「打开」。需要混选时，在它们所在的目录点「打开」，勾选要导入的 ZIP 和文件夹，再点「导入」，也可以全选。每个 Mod 要保留自己的 `manifest.json` 和配套文件。导入合集会跳过已安装项，保留原有版本和勾选，并显示新增数量。构建 206、207 在设置里直接点「导入模组」。开启「启用模组」（默认关闭）后，SMAPI 4.5.2 会在下次启动游戏时加载已勾选项。设置和副屏「更多」都能调整勾选、删除、查看加载结果和缺失依赖。 |
| 内置前置 | Mac 源码构建会准备 Content Patcher 2.9.1、SpaceCore 1.28.4 和 Generic Mod Config Menu 1.16.0。Windows 若要预装这三个前置，第一次打包时在命令末尾加 `--with-frameworks`，以后可直接离线复用。新安装的前置默认关闭。导入或勾选 Mod 时，按清单自动勾选必需前置和内容包对应的框架，也会处理多层依赖。可选前置可以手动勾选。其他框架可自行导入。 |
| 触屏快捷键 | 在 App 设置里导入并启用 VirtualKeyboard 1.1.0，重启后点左上角的小键盘展开或收起快捷键。游戏会记住你的选择。iPad 默认使用大号图标和字母键。点 Add 添加按键，点 Edit 后可拖动或删除按键。使用「随处开箱」时，点箱子和背包面板外的空白可以关箱。 [作者下载页](https://github.com/SourceZh/VirtualKeyboard/releases/tag/V1.1.0) |

使用通过程序集校验的 DynamicShader 1.1.0 和 SDV-Radiance 2.5.1 时，普通矿井、骷髅洞和两处入口大厅使用原版光影。离开后按各自的勾选和设置恢复效果。

## 在「文件」里管理存档和 Mod

从构建 206 起，打开一次 Stardew 后，在 **文件 → 我的 iPad（或我的 iPhone）→ Stardew** 可以直接管理游戏文件。

- **Saves** 存放实际过夜存档。粘贴解压后的整个 `角色名_数字` 文件夹，再打开标题画面的「加载」。原有农场和之后过夜保存的进度也在这里。首次升级遇到同名农场时，保留原来在玩的农场，另一份在同级的「存档冲突」文件夹。
- **Mods** 接收 Mod ZIP 和解压后的模组文件夹。回到 Stardew 或打开「模组管理」后自动导入，结果写在 `Mods/导入结果.txt`。成功处理的原件移入 `Mods/已导入`，可自行清理。勾选和删除仍在模组管理里操作，启用的模组在下次启动游戏时加载。

### 通过存档中心导入 Steam 或 App Store 版农场

1. 在原游戏里睡一晚。Steam 版请把「角色名_数字」文件夹复制到 iPhone 或 iPad 的「文件」里，收到 ZIP 时先解压。App Store 版的角色文件夹在「我的 iPhone」或「我的 iPad」下的 **Stardew Valley** 里。
2. 打开 **Stardew → 存档中心**，点「导入农场文件夹」（构建 204 及以前叫「导入原版存档」），进入角色目录后点「打开」。从构建 204 起，也可以点 **从存档文件导入**，同时选择同一农场的主存档（与角色文件夹同名）和 `SaveGameInfo`。
3. 回到 Stardew 首页，点「立即开始」，在游戏标题页点「加载」，选刚导入的农场。

导入的是上次过夜保存的进度。原版存档会保留，本机已有同名农场时会提示并保留已有进度。当前支持游戏内容版本 1.6.15 及以前的兼容存档。

## 局域网副屏与多人农场

**用 iPhone 当副屏。** 让两台设备连到同一局域网，在 iPad 上进入游戏，或在 Mac、Windows 游戏里按 **F8** 查看配对码。在 iPhone 的 Stardew 首页点「用 iPhone 作为副屏」，选择主机，首次连接按提示输入六位码。下次可直接选择已配对的主机。两块屏幕操作同一个角色。

**两个人一起玩农场。** 两位玩家各自启动游戏，在游戏的合作菜单里由一方开房、另一方加入，各自控制一名农夫。早期 PC 核心适配版在 Mac 宿主和 Duo 模拟器间验证过双方轮流开房，两端都看到了两名玩家。2.2.7 版 Mac 与 iOS 真机农场联机，以及锁屏后重新加入农场，仍待实测。

## 机型、系统与验证情况

| 设备 | 要求与布局 |
| --- | --- |
| iPhone | 应用最低要求 iOS 18.0。普通 iPhone 的游戏和副屏模式均为横屏。 |
| iPad | 应用最低要求 iPadOS 18.0。横屏使用整块屏幕，竖屏时游戏和副屏上下各占一半。也可作为 iPhone 副屏的主机。 |
| iPhone Duo | 使用同一个 IPA。展开后竖屏上下各半，也可切换横屏。展开布局有 Duo 模拟器验证记录。 |
| Mac | Intel Mac 用 Xcode 26.3 Universal 制作 IPA，构建机需 macOS Sequoia 15.6 至 15.x 或 Tahoe 26.x。Apple 芯片 Mac 用 Xcode 27.2。桌面 App 的最低系统为 macOS 12.0，Apple 芯片运行 Steam 的 x64 游戏程序需 Rosetta。 |
| Windows | Windows 11 x64，Intel 或 AMD 64 位处理器。旧版 Windows 10 x64 遇到 CET 启动报错时可使用兼容包，Windows 10 实机仍待验证。可制作 Windows 桌面版，使用匹配的离线工具包还可制作 IPA。 |

iPhone 12 和 iPad（第 10 代）都满足上述系统版本要求。其他机型可查 Apple 的兼容清单。[iOS 18 机型](https://support.apple.com/zh-cn/104985) · [iPadOS 18 机型](https://support.apple.com/zh-cn/104986)

此前的构建已用实体 iPad 作主机、iPhone 17 作副屏完成配对。Windows 打包曾在 Windows 11 ARM64 的 x64 兼容环境跑通，Intel 和 AMD 实体电脑上的验证仍待补充。构建 178 的 Mac x64 工具已在 Rosetta 下验证，实体 Intel Mac 搭配 Xcode 26.3 的完整出包仍待复测。[Intel Mac 验证范围](docs/BUILD.zh-CN.md)

## 项目来源与声明

StarDuo 的 Apple 宿主和部分触控界面沿用 nxnative 的代码，双屏交互设计受 SV3DS 启发。[nxnative](https://github.com/seedds/nxnative) · [SV3DS](https://github.com/gonzalo-araoz/SV3DS-releases)

StarDuo 是独立维护的玩家项目，与 ConcernedApe、任天堂和 Valve 没有官方关系。游戏、素材和商标归各自权利人所有。开源许可适用于本项目相应的代码和组件。分发游戏素材或修改后的游戏程序，需要另有相应的授权。[许可证与组件说明](LICENSES.txt)

GitHub 提供适配源码、构建方法、校验信息与 Windows 离线工具包。请使用自己有权使用的 Steam 游戏，在本地制作和保存安装包。游戏文件、提取的素材、生成的百科、个人存档、配对资料和签名证书都请留在本机。请勿在仓库中分享或索取游戏文件、密钥或未经授权的下载链接。

如果你认为某个文件或发布页面侵犯了你的版权或商标权，可向 GitHub 提交该页面的链接，说明涉及的内容。[GitHub 版权与商标反馈](https://docs.github.com/en/site-policy/content-removal-policies/submitting-content-removal-requests)
