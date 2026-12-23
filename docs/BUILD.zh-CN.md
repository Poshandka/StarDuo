# 在 Mac 上用自己的 Steam 游戏打包

## 用高性能离线助手打包

适用于 macOS 15 及以上的 Intel 和 Apple 芯片 Mac。准备自己安装的 macOS Steam 版《星露谷物语》**1.6.15.24356**，建议预留 4 GB。离线模板自带工具，无需安装 Xcode、Python、Node.js 或 .NET SDK。游戏文件留在本机。

1. [下载 Mac 通用版 DMG](https://github.com/Poshandka/StarDuo/releases/download/v2.3.1/StarDuo-2.3.1-Mac-Universal.dmg)，按[校验和首次打开指引](#mac-first-open)把 `StarDuo Builder.app` 拷贝到「应用程序」。首次启动时，请等待助手展开本机需要的工具。
2. 给 iPhone 或 iPad 打包选「完整 IPA」，在 Mac 上玩选「Mac 桌面版」。
3. 在 Steam 游戏库里右键《星露谷物语》，点「属性 → 已安装文件 → 浏览」。把游戏文件夹拖入助手，或点「选择」。助手也能识别对应的游戏 `.app` 和 `Contents` 目录。
4. 想全程断网，就取消勾选还没缓存的前置 Mod。需要 Content Patcher、SpaceCore 或 GMCM 时，勾选后点「一键补齐」联网下载并校验。已下载的前置可以离线复用，助手只把勾选的项目放入成品。
5. 等待环境检测完成，确认「保存到」位于游戏目录之外，点绿色生成按钮。完成后点「在访达中显示」。默认存到「下载」，重名时自动编号。在「环境详情」里可以重新检测，点「构建缓存」可将缓存改到外接盘。
6. `Stardew-2.3.1.ipa` 需自行签名后安装到 iOS 或 iPadOS 18.0 及以上设备。更新前备份存档和 Mod，沿用相同的签名身份和应用标识覆盖安装。桌面版请完整解压 `Stardew-2.3.1-Mac.zip`，打开 `Stardew.app`。Apple 芯片运行 Steam 的 x64 游戏程序需 Rosetta。

离线助手与 Windows 版共用 iOS 宿主。需要预编译本机游戏核心时，可按下方说明使用命令行构建。两种方式都需要本地游戏文件。[助手功能与缓存说明](../packaging/mac-builder/README.md)

<a id="mac-first-open"></a>

## Mac 首次打开与文件校验

### 打开前先核对安装包

2.3.1 首次安装建议下载 [DMG](https://github.com/Poshandka/StarDuo/releases/download/v2.3.1/StarDuo-2.3.1-Mac-Universal.dmg) 和 [DMG 校验页](https://github.com/Poshandka/StarDuo/releases/download/v2.3.1/StarDuo-2.3.1-Mac-Universal.dmg.verify.html)。需要手动解压或更新时也可使用 [ZIP](https://github.com/Poshandka/StarDuo/releases/download/v2.3.1/StarDuo-2.3.1-Mac-Universal.zip) 和 [ZIP 校验页](https://github.com/Poshandka/StarDuo/releases/download/v2.3.1/StarDuo-2.3.1-Mac-Universal.verify.html)。两种包包含同一款助手，校验页请与原始文件一一对应。若浏览器自动解压了 ZIP，请找回原始压缩包或重新下载。把 App 重新压缩会改变校验值。

- **有配套的 `.verify.html`**　用 Safari 或其他浏览器打开本地校验页，拖入一个原始安装包或点按钮选择它。DMG 对应 `.dmg.verify.html`，ZIP 对应 `.verify.html`。页面会在本机核对文件大小和 SHA-256，不上传文件。看到「校验通过」再打开。校验页也要取自可信的发布来源。
- **有配套的 `.sha256`**　把安装包和同名校验文件放在同一目录。在这个目录打开终端，输入 `shasum -a 256 -c`，留一个空格，拖入 `.dmg.sha256` 或 `.zip.sha256` 文件并回车。结果应为文件名和 `OK`。若下载时文件名多了编号，请先核对是否拿到了同一版。
- **原发布的 2.3（构建 275）**　[这一版](https://github.com/Poshandka/StarDuo/releases/tag/v2.3)没有配套校验页。若原包在「下载」，可运行下面的命令，逐字核对输出开头的 64 位 SHA-256。

```sh
shasum -a 256 "$HOME/Downloads/StarDuo-2.3-Mac-Universal.zip"
```

| 仅适用于原始文件 | 字节数 | SHA-256 |
| --- | ---: | --- |
| `StarDuo-2.3-Mac-Universal.zip`（275） | 198623039 | `08c1957a97567a2c7a1c33720cb6136cd7a30ca74c0e3e7e6f51ddf87e81959a` |

上述记录只适用于 2.3（构建 275）。其他版本请使用各自的校验页或校验文件。校验值只说明文件与参考版本一致，无法证明发布者身份或保证软件安全。

### 用访达安装

**DMG**　双击已校验的磁盘映像，沿绿色箭头将左侧助手拖到右侧的「应用程序」文件夹。如果该文件夹无写入权限，可将完整 App 拷贝到自己的可写文件夹。左下角的像素书是 `首次打开指引.pdf`，无需启动助手就能查看。等拷贝结束后推出磁盘，从刚刚保存的位置启动助手。请勿直接在只读磁盘映像里运行或更新。

**ZIP**　用访达的「归档实用工具」完整解压到新的可写文件夹。保留整个 `StarDuo Builder.app`，不要把内部文件覆盖到旧版上。

### 首次启动

1. 双击本机上的 `StarDuo Builder.app`。若助手正常打开，直接选择自己的 Steam 游戏目录。
2. 助手采用本地签名，未经 Apple 公证。如果系统仅提示无法验证开发者或无法检查恶意软件，先关闭提示。确认信任此版本后，按 [Apple 的说明](https://support.apple.com/zh-cn/102445)，在「系统设置 → 隐私与安全性」的「安全性」区域核对应用名称，再选择「仍要打开」并按系统提示确认。只为这一个应用确认，保留系统保护。
3. 如果系统提示文件已损坏、将损坏电脑或检测到恶意软件，或者下载校验失败，**停止打开**。重新核对项目地址、版本和文件来源。找不到「仍要打开」时，请先核对提示原文，受管理的 Mac 可能有额外限制。

### 遇到权限或校验错误

| 看到的提示 | 处理方式 |
| --- | --- |
| 没有权限打开应用 | 检查是否已将整个应用拷贝或解压到自己的可写目录。避免从其他电脑单独复制内部文件。 |
| 助手校验失败 | 助手会在运行工具前验证应用签名、资源、离线组件索引和所需归档。请退出助手，核对原始 DMG 或 ZIP，再复制完整应用到新目录。无需改动游戏、存档或 Mod。 |
| 无法运行内置 Python 或无法写入缓存 | 在「环境详情」里把「构建缓存」换到当前用户有写入和执行权限的本机目录，确认磁盘有足够空间。 |

<a id="app-icon"></a>

## 在 Mac 和 Windows 使用同一张主屏幕图标

没有自定义图标时，两个离线助手和 Mac 源码入口都从本地 Steam 素材生成星空标题图标。沿用旧版图标时，可以将旧工程里的 `dm/ios/Gen/Assets.xcassets/AppIcon.appiconset/icon.png` 另存为 `AppIcon.png`。请用同一份 1024 × 1024、8 位、非交错的 RGB 或 RGBA PNG。

| 平台 | 放置位置 |
| --- | --- |
| Mac | `~/Library/Application Support/StarDuoBuilder/AppIcon.png` |
| Windows | 在解压后的文件夹里与 `StarDuo Builder.exe` 放在一起，或保存为 `%APPDATA%\StarDuoBuilder\AppIcon.png`。EXE 旁的文件优先。 |

如文件夹不存在，请先创建。重新生成 IPA 后生效。Mac 源码命令也可用 `--icon "/自己的图标.png"` 仅为本次构建指定图片。

<a id="source-build"></a>

## 源码编译环境

准备 macOS Steam 版《星露谷物语》1.6.15.24356、原生架构的 Python 3.12 或更高版本，以及约 15 GB 构建空间。两种 Mac 使用同一条命令，生成面向 iPhone、iPad 和 Duo 的 arm64 未签名 IPA。游戏文件全程留在本机。

命令行用户需先安装 Python，可加 `--frameworks cp,gmcm` 只内置 Content Patcher 与 GMCM，或用 `--frameworks none` 全部不选。完整列表为 `cp,spacecore,gmcm`。

| 构建机 | 安装的 Xcode | iPhoneOS SDK | 自动准备的 .NET SDK |
| --- | --- | --- | --- |
| Intel Mac，macOS Sequoia 15.6 至 15.x 或 Tahoe 26.x | Xcode 26.3 Universal | 26.2 | 10.0.202 x64 |
| Apple 芯片 Mac | Xcode 27.2 | 27.2 | 10.0.404 arm64 |
| Apple 芯片 Mac | Xcode 27.3 | 27.3 | 10.0.404 arm64 |

两种 Apple 芯片构建都保留 .NET iOS 27.2 绑定。使用 27.3 时，脚本先核对 Xcode、iPhoneOS SDK 和绑定包，再仅对此次 iOS 构建放宽 .NET 的 Xcode 版本匹配。

构建 178 已在 Apple 芯片 Mac 的 Rosetta 环境中用 x64 工具编译游戏核心，配合本机的 Xcode 27.2 链接并校验了含 3,561 项游戏资源的完整 IPA。同一套 .NET 运行时在 iPhone 17 模拟器中加载了 SMAPI 和五个 Mod，角色能在雨天小镇行走。Intel 实体 Mac 配 Xcode 26.3 Universal 的完整构建仍待实机验证。

打开一次 Xcode，完成首次设置并安装 iOS 平台。Apple 的开发者下载页面提供 Xcode 26.3 的 Universal 安装包。官方下载旧版 Xcode 需要登录 Apple 账户。[Apple 开发工具下载](https://developer.apple.com/download/all/) · [Xcode 系统要求](https://developer.apple.com/xcode/system-requirements/) · [.NET 与 Xcode 26.3 的对应版本](https://github.com/dotnet/macios/releases/tag/dotnet-10.0.1xx-xcode26.2-10233)

## 用命令行打包

[下载 2.3.1 源码 ZIP](https://github.com/Poshandka/StarDuo/releases/download/v2.3.1/StarDuo-2.3.1-Source.zip)。解压后，在含有 `starduo.py` 的目录打开终端。

从 Steam 的游戏属性中选择「已安装文件 → 浏览」，即能找到游戏目录。把这个目录拖进终端也能输入完整路径。

```sh
python3 starduo.py "/自己的 Steam 游戏库/steamapps/common/Stardew Valley"
```

Mac 上同时装有多个 Xcode 时，可以只为这次构建指定安装位置。例如 Xcode 26.3 放在 `/Applications/Xcode-26.3.app` 时运行以下命令。

```sh
DEVELOPER_DIR="/Applications/Xcode-26.3.app/Contents/Developer" python3 starduo.py "/自己的 Steam 游戏库/steamapps/common/Stardew Valley"
```

通常输出是 `~/Downloads/Stardew-2.3.1.ipa`。想指定文件名时，使用 `-o` 和一个尚不存在的路径。用自己的签名工具安装。iPhone 和 iPad 共用这个文件。

### 命令会做什么

1. 在本地验证 Steam 游戏程序的 SHA-256 和 iPhoneOS SDK 版本。
2. 下载并校验公开的 MonoGame、SMAPI、Harmony、ANGLE、LZ4、百科读取器和原双屏界面源码。缺少匹配的 .NET 或 Node 工具时，自动安装到当前用户的构建缓存。
3. 在临时目录里应用 StarDuo 适配，编译图形和触控界面，用本地图稿生成应用图标，从自己的游戏素材生成离线百科。
4. 准备游戏程序、存档读写组件和资源，把它们编入同一个未签名 IPA，逐项检查包内文件的校验值，并扫描是否写入了用户目录、游戏目录或编译路径。成功后清理本次临时目录，输出安装包及它的 SHA-256。

默认缓存目录是 `~/Library/Caches/StarDuoBuilder`。外接盘可通过 `--cache` 指定缓存位置。构建失败时，终端会显示本地诊断日志的位置。请把缓存和输出放在 Steam 游戏目录及源码目录之外。

### 为什么没有现成的 IPA

每个用户用自己有权使用的 Steam 文件生成安装包。GitHub 发布适配源码、版本锁定信息、构建步骤、Mac 和 Windows 离线助手。构建工具通过固定的网址下载公开依赖，不接收游戏文件。新应用从默认设置开始，玩家可以在 App 中导入自己的 Mod。

### Windows x64 离线工具包

Windows 玩家可以直接打开工具包里的 `StarDuo Builder.exe`。使用命令行时，在完整解压的工具包里运行 `.\starduo.cmd "自己的 Windows Steam 游戏目录"`，即可在 `output` 文件夹取得完整 IPA。[Windows 操作步骤](WINDOWS.zh-CN.md)

维护者可以复用上述 Mac 环境、Steam 安装和依赖缓存，从本仓库制作工具包。

```sh
python3 starduo.py --windows-kit "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley"
```

成品在下载文件夹，文件名为 `StarDuo-2.3.1-Windows-x64.zip`。默认采用 `bcl` 档生成可复用的 iOS 模板并导出 Windows x64 程序，按 SHA-256 将两者配对。玩家使用工具包时只读取自己 Windows Steam 安装里的游戏程序和资源。从源码生成的工具包提供 `Start-IPA.cmd`，双击后编译并打开图形助手。发布时可附带预编译的 `StarDuo Builder.exe`。Windows 打包时可在本机按需获取三个前置 Mod，后续可从缓存离线复用。图标、副屏百科和存档读写组件在玩家自己的 Windows 电脑上生成，完整 IPA 留在本地。

当前源码默认在同一个工具包中放入常规与 Windows 10 兼容启动程序，共用运行时和模板。助手与 `starduo.cmd` 按系统自动选择。旧的 `--windows10-compat` 参数仅为兼容先前构建流程保留，正常制作统一包时省略。

要从同一个 iOS 模板重建 Mac 与 Windows 助手，请参考 [Mac 助手维护说明](../packaging/mac-builder/README.md)。

## 在打包助手中检查更新

从构建 276 开始，点击顶部木牌上的「检查更新」或版本号可检查 [GitHub 最新正式版](https://github.com/Poshandka/StarDuo/releases/latest)。助手平时不检查更新。确认更新后，助手会自动下载对应平台的完整压缩包，校验大小和 SHA-256，原位替换并重启。请把助手放在独立且可写的本机目录。更新助手不会更新系统或已安装的游戏。要更新手机或平板，请重新生成 IPA，备份后用原签名身份和应用标识安装。
