# 用自己的 Steam 游戏制作 IPA

准备一台 Apple 芯片 Mac，安装并打开一次 Xcode 27.2，完成 Xcode 的首次设置，确认已安装 iOS 27.2 平台。终端里的 `python3 --version` 需要是 3.12 或更新版本。为第一次下载工具和编译游戏留出约 15 GB 临时空间。准备一份未修改的 macOS Steam 游戏，支持版本为 1.6.15.24356。

在 GitHub 下载源码 ZIP 并解压，或在 2.0 发布后用下面的命令只克隆当前版本。

```sh
git clone --depth 1 --branch v2.0 https://github.com/Poshandka/StarDuo.git
cd StarDuo
```

从 Steam 的游戏属性中选择「已安装文件 → 浏览」，即能找到游戏目录。把这个目录拖进终端也能输入完整路径。

```sh
python3 starduo.py "/自己的 Steam 游戏库/steamapps/common/Stardew Valley"
```

通常输出是 `~/Downloads/Stardew-2.0.ipa`。想指定文件名时，使用 `-o` 和一个尚不存在的路径。用自己的签名工具安装。iPhone 和 iPad 共用这个文件。

要沿用旧 Switch 转译版的桌面图标，在 Mac 上把自己旧工程里的 `dm/ios/Gen/Assets.xcassets/AppIcon.appiconset/icon.png` 存为 `~/Library/Application Support/StarDuoBuilder/AppIcon.png`。以后生成 IPA 或制作 Windows 离线工具包都会使用这张图。也可以用 `--icon "/自己的图标.png"` 为单次构建指定图片。未设置时使用 Steam 自带的图标。

### 命令会做什么

1. 在本地验证 Steam 游戏程序的 SHA-256 和 iPhoneOS SDK 版本。
2. 下载并校验公开的 MonoGame、SMAPI、Harmony、ANGLE、LZ4、百科读取器和原双屏界面源码。缺少匹配的 .NET 或 Node 工具时，自动安装到当前用户的构建缓存。
3. 在临时目录里应用 StarDuo 适配，编译图形和触控界面，用本地图稿生成应用图标，从自己的游戏素材生成离线百科。
4. 准备游戏程序、存档读写组件和资源，把它们编入同一个未签名 IPA，逐项检查包内文件的校验值，并扫描是否写入了用户目录、游戏目录或编译路径。成功后清理本次临时目录，输出安装包及它的 SHA-256。

默认缓存目录是 `~/Library/Caches/StarDuoBuilder`。外接盘可通过 `--cache` 指定缓存位置。构建失败时，终端会显示本地诊断日志的位置。请把缓存和输出放在 Steam 游戏目录及源码目录之外。

### 为什么没有现成的 IPA

每个用户用自己有权使用的 Steam 文件生成安装包。GitHub 只保存必要的适配源码、版本锁定信息和构建步骤。构建工具通过固定的网址下载公开依赖，不接收游戏文件。新应用从默认设置开始，玩家可以在 App 中导入自己的 Mod。

### Windows x64 离线工具包

Windows 玩家在解压后的离线工具包里运行 `.\starduo.cmd "自己的 Windows Steam 游戏目录"`，即可在 `output` 文件夹取得完整 IPA。[Windows 操作步骤](WINDOWS.zh-CN.md)

维护者可以复用上述 Mac 环境、Steam 安装和依赖缓存，从本仓库制作工具包。

```sh
python3 starduo.py --windows-kit "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley"
```

成品在下载文件夹，文件名为 `StarDuo-2.0-Windows-x64.zip`。这一步生成可复用的 iOS 模板并导出 Windows x64 程序，按 SHA-256 将两者配对。玩家使用工具包时只读取自己 Windows Steam 安装里的游戏程序和资源。源码、版本记录和这套构建方法进入 GitHub，工具包与个人生成的 IPA 留在本地。
