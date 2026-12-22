# 在 Mac 上用自己的 Steam 游戏打包

准备 macOS Steam 版《星露谷物语》1.6.15.24356、原生架构的 Python 3.12 或更高版本，以及约 15 GB 构建空间。两种 Mac 使用同一条命令，生成面向 iPhone、iPad 和 Duo 的 arm64 未签名 IPA。游戏文件全程留在本机。

| 构建机 | 安装的 Xcode | iPhoneOS SDK | 自动准备的 .NET SDK |
| --- | --- | --- | --- |
| Intel Mac，macOS Sequoia 15.6 至 15.x 或 Tahoe 26.x | Xcode 26.3 Universal | 26.2 | 10.0.202 x64 |
| Apple 芯片 Mac | Xcode 27.2 | 27.2 | 10.0.404 arm64 |
| Apple 芯片 Mac | Xcode 27.3 | 27.3 | 10.0.404 arm64 |

两种 Apple 芯片构建都保留 .NET iOS 27.2 绑定。使用 27.3 时，脚本先核对 Xcode、iPhoneOS SDK 和绑定包，再仅对此次 iOS 构建放宽 .NET 的 Xcode 版本匹配。

构建 178 已在 Apple 芯片 Mac 的 Rosetta 环境中用 x64 工具编译游戏核心，配合本机的 Xcode 27.2 链接并校验了含 3,561 项游戏资源的完整 IPA。同一套 .NET 运行时在 iPhone 17 模拟器中加载了 SMAPI 和五个 Mod，角色能在雨天小镇行走。Intel 实体 Mac 配 Xcode 26.3 Universal 的完整构建仍待实机验证。

打开一次 Xcode，完成首次设置并安装 iOS 平台。Apple 的开发者下载页面提供 Xcode 26.3 的 Universal 安装包。官方下载旧版 Xcode 需要登录 Apple 账户。[Apple 开发工具下载](https://developer.apple.com/download/all/) · [Xcode 系统要求](https://developer.apple.com/xcode/system-requirements/) · [.NET 与 Xcode 26.3 的对应版本](https://github.com/dotnet/macios/releases/tag/dotnet-10.0.1xx-xcode26.2-10233)

## 用图形助手打包

1. [下载 Mac 打包助手](https://github.com/Poshandka/StarDuo/releases/download/v2.2.9/StarDuo-2.2.9-Mac-Builder.zip)，解压并打开 `StarDuo Builder.app`。助手最低要求 macOS 15，构建还需满足上表对应的 Xcode 要求。助手未做开发者 ID 公证，也可以直接使用下方的源码命令。
2. 在 Steam 游戏库右键《星露谷物语》，点「属性 → 已安装文件 → 浏览」。把游戏文件夹拖入助手，或点「选择」。助手也能识别对应的游戏 .app 和 Contents 目录。
3. 选择「完整 IPA」或「Mac 桌面版」，确认保存位置，再点右下角生成按钮。完成后点「在访达中显示」。同名文件自动编号。
4. IPA 请自行签名安装。桌面版请完整解压 `Stardew-2.2.9-Mac.zip` 后打开 `Stardew.app`。后续构建可以复用缓存，空间不足时可在「构建缓存」里选外接盘。

## 用命令行打包

使用本版源码时，在项目目录打开终端。

从 Steam 的游戏属性中选择「已安装文件 → 浏览」，即能找到游戏目录。把这个目录拖进终端也能输入完整路径。

```sh
python3 starduo.py "/自己的 Steam 游戏库/steamapps/common/Stardew Valley"
```

Mac 上同时装有多个 Xcode 时，可以只为这次构建指定安装位置。例如 Xcode 26.3 放在 `/Applications/Xcode-26.3.app` 时运行以下命令。

```sh
DEVELOPER_DIR="/Applications/Xcode-26.3.app/Contents/Developer" python3 starduo.py "/自己的 Steam 游戏库/steamapps/common/Stardew Valley"
```

通常输出是 `~/Downloads/Stardew-2.2.9.ipa`。想指定文件名时，使用 `-o` 和一个尚不存在的路径。用自己的签名工具安装。iPhone 和 iPad 共用这个文件。

要沿用旧 Switch 转译版的桌面图标，在 Mac 上把自己旧工程里的 `dm/ios/Gen/Assets.xcassets/AppIcon.appiconset/icon.png` 存为 `~/Library/Application Support/StarDuoBuilder/AppIcon.png`。以后在 Mac 上生成 IPA 都会使用这张图。Windows 离线工具包从玩家自己的 Windows Steam 游戏生成图标。也可以用 `--icon "/自己的图标.png"` 为单次构建指定图片。未设置时使用 Steam 自带的图标。

### 命令会做什么

1. 在本地验证 Steam 游戏程序的 SHA-256 和 iPhoneOS SDK 版本。
2. 下载并校验公开的 MonoGame、SMAPI、Harmony、ANGLE、LZ4、百科读取器和原双屏界面源码。缺少匹配的 .NET 或 Node 工具时，自动安装到当前用户的构建缓存。
3. 在临时目录里应用 StarDuo 适配，编译图形和触控界面，用本地图稿生成应用图标，从自己的游戏素材生成离线百科。
4. 准备游戏程序、存档读写组件和资源，把它们编入同一个未签名 IPA，逐项检查包内文件的校验值，并扫描是否写入了用户目录、游戏目录或编译路径。成功后清理本次临时目录，输出安装包及它的 SHA-256。

默认缓存目录是 `~/Library/Caches/StarDuoBuilder`。外接盘可通过 `--cache` 指定缓存位置。构建失败时，终端会显示本地诊断日志的位置。请把缓存和输出放在 Steam 游戏目录及源码目录之外。

### 为什么没有现成的 IPA

每个用户用自己有权使用的 Steam 文件生成安装包。GitHub 发布适配源码、版本锁定信息、构建步骤、Mac 助手与 Windows 离线工具包。构建工具通过固定的网址下载公开依赖，不接收游戏文件。新应用从默认设置开始，玩家可以在 App 中导入自己的 Mod。

### Windows x64 离线工具包

Windows 玩家可以直接打开工具包里的 `StarDuo Builder.exe`。使用命令行时，在完整解压的工具包里运行 `.\starduo.cmd "自己的 Windows Steam 游戏目录"`，即可在 `output` 文件夹取得完整 IPA。[Windows 操作步骤](WINDOWS.zh-CN.md)

维护者可以复用上述 Mac 环境、Steam 安装和依赖缓存，从本仓库制作工具包。

```sh
python3 starduo.py --windows-kit "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley"
```

成品在下载文件夹，文件名为 `StarDuo-2.2.9-Windows-x64.zip`。这一步生成可复用的 iOS 模板并导出 Windows x64 程序，按 SHA-256 将两者配对。玩家使用工具包时只读取自己 Windows Steam 安装里的游戏程序和资源。从源码生成的工具包提供 `Start-IPA.cmd`，双击后编译并打开图形助手。发布页的两个 Windows 包还附带预编译的 `StarDuo Builder.exe`。Windows 打包时可在本机按需获取三个前置 Mod，后续可从缓存离线复用。图标、副屏百科和存档读写组件在玩家自己的 Windows 电脑上生成，完整 IPA 留在本地。

为遇到 CET 启动错误的旧版 Windows 10 x64 制作工具包时，在同一命令中加 `--windows10-compat`。成品文件名为 `StarDuo-2.2.9-Windows10-x64.zip`，用户仍然运行 `starduo.cmd`。[Windows 10 兼容说明](WINDOWS.zh-CN.md#windows-10-x64-提示-cet-错误)
