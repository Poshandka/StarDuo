# StarDuo 打包助手 · Mac

通用离线版适用于 Intel 和 Apple 芯片 Mac，要求 macOS 15 或更高版本。准备自己在 Mac 上安装的 Steam 版《星露谷物语》1.6.15.24356。游戏、存档和生成的文件留在本机。

主窗口署名旁的图标分别打开 GitHub 项目和小红书。悬停可查看名称。

## 保留新增和替换的美化贴图

生成完整 IPA 或桌面 ZIP 时，助手会自动检查新增和替换的 XNB 美化贴图，按原路径保留并显示合计张数。例如，新增的 `Content/Portraits/Dobson.xnb` 只要能解码为有效贴图，就可以直接打包，无需移走文件或手动切换。

支持头像、人物、动物、建筑、家具、地图图块等贴图目录。新增贴图不会补回缺失的原版文件。文件能否在游戏中显示取决于游戏或 Mod 是否引用了该路径。

助手只读游戏目录。游戏程序、地图布局和数据仍须匹配原版。缺失原版文件、路径重名、大小写不符、链接、损坏或不支持的额外文件会中止打包。请把备份放在游戏目录外。Content Patcher 的美化包仍通过 Mod 列表管理，最终显示效果取决于游戏内的加载顺序。

## 随包带入存档

先让角色过夜保存并退出游戏。选择 Steam 目录后，图形助手会默认选中所有完整的过夜存档和可用的 PC Mod。在「本次打包内容」中查看已选数量。成品含个人数据，请仅供自用。

点「存档」一行可逐项取消、清空、全选或更改目录。电脑存档一般在 `~/.config/StardewValley/Saves`，设置过 `XDG_CONFIG_HOME` 时在其下的 `StardewValley/Saves`。选择包含各角色文件夹的 `Saves` 目录。只复制主存档、对应的 `SaveGameInfo` 和存在的 `spacecore-serialization.json`，跳过备份和临时文件。列表会说明无法带入的原因。

首次启动时只补入本机没有的农场，同名存档以本机为准。已经处理过的农场不会重复导入。要更新进度，请先备份，再通过存档管理手动导入。在加载依赖 Mod 的农场前，先检查游戏里的 Mod 是否已启用。

## 带上电脑里已安装的 Mod

选好游戏后，点「Mod」一行查看游戏目录下的 `Mods`。Mac 也会检查游戏应用内的 `Contents/MacOS/Mods`。可以扫描已解压的 Mod 和 SMAPI Mod ZIP，默认选中全部可用项。可搜索或按「全部」「已选择」「需处理」筛选，也可逐项勾选、全选可用项或清空。展开一行查看路径、配置和检查结果。缺少前置、清单冲突、入口无效的条目会列出原因。补齐文件后点「重新扫描」。清单通过的代码 Mod 仍需在游戏中验证。

- 勾选内容包会一起选中所需前置。取消某个前置时也会取消依赖它的项目。自动匹配优先保留本地版本和配置。版本过低或文件损坏时，请按提示更新。星露谷扩展和里奇赛德村请各自使用同一发行包里的全部组件，另备所需的 Farm Type Manager 和 Custom Companions。
- 只在本机打包。新 Mod 连同原有配置一起带入，成品可能含个人设置，请勿分发。首次导入后到游戏「Mod 管理」勾选启用。更新时请沿用原签名和应用标识覆盖安装，保留应用文稿，不要卸载或清空。已安装的同 ID 版本、配置和勾选状态以设备为准。要主动升级已有 Mod，请用「导入/更新」。

## 第一次打包

1. 按[首次打开与文件校验](../../docs/BUILD.zh-CN.md#mac-first-open)核对原始文件。DMG 请将助手拖到右侧「应用程序」文件夹，等拷贝完成后推出磁盘。打开拷贝到本机的 `StarDuo Builder.app`，等待它校验并展开当前处理器需要的工具。
2. 选择「完整 IPA」或「Mac 桌面版」。
3. 在 Steam 游戏库里打开「属性 → 已安装文件 → 浏览」。拖入游戏目录，或点击「选择」。也可选游戏的 .app 或 Contents。
4. 选择游戏目录以外的保存位置。要完全断网打包，可取消所有未缓存的前置 Mod。看到「可以打包」后点绿色生成按钮。如提示会跳过部分内容，可点提示查看原因。
5. 完成后点「在访达中显示」。完整 IPA 包含游戏资源，需自行签名。桌面 ZIP 需完整解压后打开 Stardew.app。Mac 桌面游戏沿用 Steam 的 Intel 运行环境，Apple 芯片运行桌面游戏时可能需要 Rosetta。

## 打包与链接

建议预留 4 GB。助手自动使用内置组件，生成 IPA 无需安装 Xcode、Python、Node.js 或 .NET SDK。开发者仍可通过[命令行](../../docs/BUILD.zh-CN.md#source-build)从源码构建。

点击顶部的「检查更新」或版本号，选择「更新并重启」。助手会从 GitHub 最新正式版下载对应的 DMG，校验文件大小和 SHA-256，再只读挂载。复制出的应用通过标识、版本、系统要求和签名检查后，助手推出本次挂载的磁盘，在原位置替换并重启。若系统拒绝启动，会尝试换回旧版。请从可写文件夹运行助手。

GitHub 最初发布的 2.3.1 及更早 Mac 助手需要手动升级一次。先退出旧助手，将支持 DMG 更新的新版拖到原来的文件夹，确认替换。之后更新无需再手动拖放。

空闲时底栏左侧显示小芽和 by Poshanka。点击「GitHub」打开项目页，点击「小红书」打开作者主页。只有主动点击时才会打开浏览器。

## iPhone 与 iPad 主屏幕图标

Mac 源码版和两个平台的离线版均从本地 Steam 游戏生成星空标题图标。需要自定义图标时，请在两台电脑放置同一张 1024 × 1024、8 位、非交错的 RGB 或 RGBA PNG。Mac 放在 `~/Library/Application Support/StarDuoBuilder/AppIcon.png`。Windows 放在解压后的助手根目录，与 `StarDuo Builder.exe` 同级。重新生成 IPA 后生效。

## 前置 Mod 与缓存

- Content Patcher 用于加载内容包，SpaceCore 提供扩展功能，GMCM 用于配置兼容 Mod。勾选只决定随成品携带哪些前置。进入游戏后的启用状态在「Mod 管理」中查看。
- 「前置框架」默认按已选 Mod 匹配缺少的必需框架。点「前置框架」一行可手动选择，已有手动设置会保留。已有校验通过的缓存可以离线使用。缺少所选前置时点「一键补齐」联网下载并校验，或取消该项。其他前置请自行安装。助手不包含 Mod 压缩包。
- 点「环境详情」可以重新检测，也可在里面把「构建缓存」改到外接盘。离线工具临时展开到该目录，正常退出后清理，已下载的前置继续保留。更换缓存位置后重新检查。
- 输出同名时自动编号。构建记录可能带本机路径，请勿直接公开。

## 维护者

请使用已审查的 Git 工作区、本机 Steam 安装和匹配的 Xcode。构建目录、缓存和成品要放在源码树及游戏目录之外。

### 为 Mac 和 Windows 生成同一版本的离线模板

助手的 iOS 模板需要从本次构建中提取。维护者先用 Mac 生成 Windows 套件，再把其中的模板和校验值交给 Mac 助手。使用 `bcl` 时，LLVM 会优化公共预编译模块，集合和 LINQ 也会预编译。个人游戏程序集和 Mod 在设备端解释执行。

```sh
python3 starduo.py "$GAME" --windows-kit --aot-profile bcl --cache "$CACHE" -o "$OUT/windows.zip"
unzip -p "$OUT/windows.zip" ios-host.zip > "$OUT/ios-host.zip"
HOST_SHA=$(shasum -a 256 "$OUT/ios-host.zip" | awk '{print $1}')
python3 -IB scripts/mac_offline_kit.py "$GAME" --cache "$CACHE" --output "$OUT/Offline" \
  --ios-host "$OUT/ios-host.zip" --ios-host-sha256 "$HOST_SHA"
python3 -IB scripts/build_mac_builder.py "$OUT/StarDuo Builder.app" --offline-kit "$OUT/Offline"
python3 -IB scripts/build_mac_dmg.py "$OUT/StarDuo Builder.app" \
  "$OUT/StarDuo-$(cat VERSION)-Mac-Universal.dmg"
```

`GAME` 指向经验证的 Steam 目录，`CACHE` 为构建缓存，`OUT` 为已创建的空输出目录。仅对刚在本机构建并通过校验的模板计算上述摘要。使用其他来源时应独立核对摘要。Mac 导出器仍从固定的 2.2.9 工具包读取公共脚本和许可证，模板中的可执行文件在两个平台保持一致。不要把本地游戏、个人图标或签名资料放进通用工具包。

Windows 套件中的 `Start-IPA.cmd` 可在 Windows 上构建并启动图形界面。发布包还会带上用同一版源码编译的 `StarDuo Builder.exe`。

助手使用本机临时签名，未经 Apple 公证。构建脚本将交付 App 的目录和主程序设为 `755`，普通资源设为 `644`。缓存和运行时临时目录保持私有。分发前请复核架构、许可证及隐私扫描。

生成 DMG 前请先推出同一版本的安装磁盘。脚本会检查签名、访达布局和拷贝结果。发布前请双击 DMG 核对实际窗口布局，再推出磁盘。

### 准备 GitHub 发布附件

请用本次生成的 DMG 和已加入 `StarDuo Builder.exe` 的 Windows 正式 ZIP。将 `WIN_ZIP` 设为完整的 `StarDuo-版本号-Windows-x64.zip` 路径。使用全新的输出目录。

```sh
python3 -IB scripts/stage_builder_release.py \
  "$OUT/StarDuo-$(cat VERSION)-Mac-Universal.dmg" "$WIN_ZIP" "$OUT/github-assets" --pins "$OUT/$(cat VERSION).json"
```

核对输出的 JSON 并随源码提交到 `RELEASES/<版本号>.json`，让自动化构建用它校验最新发布附件。该文件不要单独上传到 Release。只上传 `github-assets` 中的 Mac 通用 DMG 和 Windows x64 ZIP。脚本校验两个包的版本、Mac 签名和 Windows 模板，在终端输出摘要，不会自动发布。将 SHA-256 写进对应的安装指南。校验页、校验文件和测试记录留在本地，源码由 GitHub 根据标签自动提供。

Mac 更新只接受与最新正式标签匹配的 `StarDuo-版本号-Mac-Universal.dmg`。GitHub API 限流时，会从已确认的正式版附件列表核对摘要，从下载响应核对字节数。缺少可验证的信息时保留原应用。若要在本地测试更新，请把发布元数据 JSON 的路径赋给 `RELEASE_JSON`，在 Mac 上运行以下命令。测试使用临时应用验证替换和重启失败回滚。

```sh
xcrun swiftc -swift-version 5 packaging/mac-builder/BuilderUpdate.swift tests/BuilderUpdateChecks.swift -o "$OUT/check-update"
"$OUT/check-update" "$RELEASE_JSON" "$OUT/github-assets/StarDuo-$(cat VERSION)-Mac-Universal.dmg" "$(cat VERSION)"
```

### 其他回归检查

```sh
python3 -IB tests/test_mac_offline_kit.py
python3 -IB tests/test_mac_offline.py
python3 -IB tests/test_mac_builder_distribution.py
python3 -IB tests/test_mac_environment.py
python3 -IB tests/test_builder_gui.py
```
