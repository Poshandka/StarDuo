# StarDuo 打包助手 · Mac

通用离线版适用于 Intel 和 Apple 芯片 Mac，要求 macOS 15 或更高版本。准备自己在 Mac 上安装的 Steam 版《星露谷物语》1.6.15.24356。游戏、存档和生成的文件留在本机。

## 第一次打包

1. 按[首次打开与文件校验](../../docs/BUILD.zh-CN.md#mac-first-open)核对原始文件。DMG 请将助手拖到右侧「应用程序」文件夹，等拷贝完成后推出磁盘。ZIP 请完整解压。打开拷贝到本机的 `StarDuo Builder.app`，等待它校验并展开当前处理器需要的工具。
2. 选择「完整 IPA」或「Mac 桌面版」。
3. 在 Steam 游戏库里打开「属性 → 已安装文件 → 浏览」。拖入游戏目录，或点击「选择」。也可选游戏的 .app 或 Contents。
4. 选择游戏目录以外的保存位置。要完全断网打包，可取消所有未缓存的前置 Mod。确认「环境已就绪」后点击绿色生成按钮。
5. 完成后点「在访达中显示」。完整 IPA 包含游戏资源，需自行签名。桌面 ZIP 需完整解压后打开 Stardew.app。Mac 桌面游戏沿用 Steam 的 Intel 运行环境，Apple 芯片运行桌面游戏时可能需要 Rosetta。

## 打包与链接

建议预留 4 GB。助手自动使用内置组件，生成 IPA 无需安装 Xcode、Python、Node.js 或 .NET SDK。开发者仍可通过[命令行](../../docs/BUILD.zh-CN.md#source-build)从源码构建。

进入助手后，点击顶部的「检查更新」或旁边的版本号，手动检查 GitHub 最新正式版。确认「更新并重启」后，助手会下载 Mac 通用包，核对 SHA-256、应用标识、版本、最低系统要求和签名，再替换原位置的 App。若系统拒绝启动则尝试换回旧版。更新需要可写入的本机文件夹。

空闲时底栏左侧显示小芽和 by Poshanka。点击「GitHub」打开项目页，点击「小红书」打开作者主页。只有主动点击时才会打开浏览器。

## iPhone 与 iPad 主屏幕图标

Mac 源码版和两个平台的离线版均从本地 Steam 游戏生成星空标题图标。需要自定义图标时，请在两台电脑放置同一张 1024 × 1024、8 位、非交错的 RGB 或 RGBA PNG。Mac 放在 `~/Library/Application Support/StarDuoBuilder/AppIcon.png`。Windows 放在解压后的助手根目录，与 `StarDuo Builder.exe` 同级。重新生成 IPA 后生效。

## 前置 Mod 与缓存

- Content Patcher 用于加载内容包，SpaceCore 提供扩展功能，GMCM 用于配置兼容 Mod。勾选只决定随成品携带哪些前置。进入游戏后的启用状态在「Mod 管理」中查看。
- 通用助手全新安装默认不选前置，后续记住勾选。已有校验通过的缓存可以离线使用。缺少所选前置时点「一键补齐」联网下载并校验，或取消该项。助手不包含 Mod 压缩包。
- 点「环境详情」可以重新检测，也可在里面把「构建缓存」改到外接盘。离线工具临时展开到该目录，正常退出后清理，已下载的前置继续保留。更换缓存位置后重新检查。
- 输出同名时自动编号。构建记录可能带本机路径，请勿直接公开。

## 维护者

请使用已审查的 Git 工作区、本机 Steam 安装和匹配的 Xcode。构建目录、缓存和成品要放在源码树及游戏目录之外。

### 为 Mac 和 Windows 生成同一版本的离线模板

2.3.1 的 iOS 模板需要从本次构建中提取。维护者先用 Mac 生成 Windows 套件，再把其中的模板和校验值交给 Mac 助手。使用 `bcl` 时，LLVM 会优化公共预编译模块，集合和 LINQ 也会预编译。个人游戏程序集和 Mod 在设备端解释执行。

```sh
python3 starduo.py "$GAME" --windows-kit --aot-profile bcl --cache "$CACHE" -o "$OUT/windows.zip"
unzip -p "$OUT/windows.zip" ios-host.zip > "$OUT/ios-host.zip"
HOST_SHA=$(shasum -a 256 "$OUT/ios-host.zip" | awk '{print $1}')
python3 -IB scripts/mac_offline_kit.py "$GAME" --cache "$CACHE" --output "$OUT/Offline" \
  --ios-host "$OUT/ios-host.zip" --ios-host-sha256 "$HOST_SHA"
python3 -IB scripts/build_mac_builder.py "$OUT/StarDuo Builder.app" --offline-kit "$OUT/Offline" \
  --archive "$OUT/StarDuo-$(cat VERSION)-Mac-Universal.zip"
python3 -IB scripts/build_mac_dmg.py "$OUT/StarDuo Builder.app" \
  "$OUT/StarDuo-$(cat VERSION)-Mac-Universal.dmg"
```

`GAME` 指向经验证的 Steam 目录，`CACHE` 为构建缓存，`OUT` 为已创建的空输出目录。仅对刚在本机构建并通过校验的模板计算上述摘要。使用其他来源时应独立核对摘要。Mac 导出器仍从固定的 2.2.9 工具包读取公共脚本和许可证，模板中的可执行文件在两个平台保持一致。不要把本地游戏、个人图标或签名资料放进通用工具包。

Windows 套件中的 `Start-IPA.cmd` 可在 Windows 上构建并启动图形界面。发布包还会带上用同一版源码编译的 `StarDuo Builder.exe`。

助手使用本机临时签名，未经 Apple 公证。构建脚本将交付 App 的目录和主程序设为 `755`，普通资源设为 `644`。`--archive` 另外使用系统 `ditto` 解压成品，核对权限及所有架构签名。缓存和运行时临时目录保持私有。分发前请复核架构、许可证及隐私扫描。

生成 DMG 前请先推出旧的「StarDuo 打包助手」磁盘。脚本使用 macOS 原生工具生成背景图、像素书图标及单页 PDF，挂载只读成品，检查应用签名、安装入口、访达布局与复制结果。脚本只会向输出目录和自己的工作映像写入文件。发布前请再双击 DMG，确认实际窗口布局与图标位置。

首次安装可提供 `.dmg`、`.dmg.sha256` 和 `.dmg.verify.html`。顶部的「检查更新」仍查找 `StarDuo-版本号-Mac-Universal.zip`，请同时保留同一份 App 生成的 `.zip`、`.zip.sha256`、`.verify.html`。两种校验页各自内嵌对应文件的大小与摘要。请保留文件名与内容，重新打包需重新生成配套文件，不要同名覆盖已发布的文件。

```sh
python3 -IB tests/test_mac_offline_kit.py
python3 -IB tests/test_mac_offline.py
python3 -IB tests/test_mac_builder_distribution.py
python3 -IB tests/test_mac_environment.py
python3 -IB tests/test_builder_gui.py
```
