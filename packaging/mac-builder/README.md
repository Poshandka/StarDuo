# StarDuo 打包助手 · Mac

通用离线版适用于 Intel 和 Apple 芯片 Mac，要求 macOS 15 或更高版本。准备自己在 Mac 上安装的 Steam 版《星露谷物语》1.6.15.24356。游戏、存档和生成的文件留在本机。

## 第一次打包

1. 解压后双击 `StarDuo Builder.app`。保留 App 整体，等待它校验并展开当前处理器需要的工具。
2. 选择「完整 IPA」或「Mac 桌面版」。默认使用「离线模板」，也可在同一窗口选「源码编译」。
3. 在 Steam 游戏库里打开「属性 → 已安装文件 → 浏览」。拖入游戏目录，或点击「选择」。也可选游戏的 .app 或 Contents。
4. 选择游戏目录以外的保存位置。要完全断网打包，可取消所有未缓存的前置 Mod。确认「环境已就绪」后点击绿色生成按钮。
5. 完成后点「在访达中显示」。完整 IPA 包含游戏资源，需自行签名。桌面 ZIP 需完整解压后打开 Stardew.app。Mac 桌面游戏沿用 Steam 的 Intel 运行环境，Apple 芯片运行桌面游戏时可能需要 Rosetta。

## 两种方式

| 模式 | 适用情况 | 所需环境 |
| --- | --- | --- |
| 离线模板 | 首次使用、无开发工具或离线出包 | 自带两种 CPU 对应的工具，建议预留 4 GB。生成 IPA 不需要安装 Xcode、Python、Node.js 或 .NET SDK。 |
| 源码编译 | 需要预编译游戏核心或自己改过构建源码 | 制作 IPA 需安装匹配的 Xcode，完成首次启动与许可确认。仅制作桌面版可安装命令行工具。首次建议预留 15 GB。 |

两种 IPA 的游戏程序和资源均从你选择的 Steam 安装目录读取。模板预编译了 iOS 宿主，游戏主程序集与部分适配层在设备上解释执行。源码版会针对本机的游戏程序集进一步预编译。具体帧率、发热和 Mod 兼容性与场景及设备有关。

## iPhone 与 iPad 主屏幕图标

Mac 源码版和两个平台的离线版均从本地 Steam 游戏生成星空标题图标。需要自定义图标时，请在两台电脑放置同一张 1024 × 1024、8 位、非交错的 RGB 或 RGBA PNG。Mac 放在 `~/Library/Application Support/StarDuoBuilder/AppIcon.png`。Windows 放在解压后的助手根目录，与 `StarDuo Builder.exe` 同级。重新生成 IPA 后生效。

## 前置 Mod 与缓存

- Content Patcher 用于加载内容包，SpaceCore 提供扩展功能，GMCM 用于配置兼容 Mod。勾选只决定随成品携带哪些前置。进入游戏后的启用状态在「Mod 管理」中查看。
- 通用助手全新安装默认不选前置，后续记住勾选。已有校验通过的缓存可以离线使用。缺少所选前置时点「一键补齐」联网下载并校验，或取消该项。助手不包含 Mod 压缩包。
- 「构建缓存」可改到外接盘。离线工具临时展开到该目录，正常退出后清理，已下载的前置继续保留。更换缓存位置后重新检查。
- 源码模式下「一键补齐」可按需准备独立 Python、.NET SDK、iOS 工作负载、Node.js 和公开依赖。首次编译时仍可能联网恢复 NuGet 包。详见[构建指南](../../docs/BUILD.zh-CN.md)。
- 输出同名时自动编号。构建记录可能带本机路径，请勿直接公开。

## 维护者

请使用已审查的 Git 工作区、本机 Steam 安装和匹配的 Xcode。构建目录、缓存和成品要放在源码树及游戏目录之外。

### 为 Mac 和 Windows 生成同一版本的离线模板

2.3 的 iOS 模板需要从本次构建中提取。维护者先用 Mac 生成 Windows 套件，再把其中的模板和校验值交给 Mac 助手。使用 `bcl` 时，LLVM 会优化公共预编译模块，集合和 LINQ 也会预编译。个人游戏程序集和 Mod 在设备端解释执行。

```sh
python3 starduo.py "$GAME" --windows-kit --aot-profile bcl --cache "$CACHE" -o "$OUT/windows.zip"
unzip -p "$OUT/windows.zip" ios-host.zip > "$OUT/ios-host.zip"
HOST_SHA=$(shasum -a 256 "$OUT/ios-host.zip" | awk '{print $1}')
python3 -IB scripts/mac_offline_kit.py "$GAME" --cache "$CACHE" --output "$OUT/Offline" \
  --ios-host "$OUT/ios-host.zip" --ios-host-sha256 "$HOST_SHA"
python3 -IB scripts/build_mac_builder.py "$OUT/StarDuo Builder.app" --offline-kit "$OUT/Offline"
```

`GAME` 指向经验证的 Steam 目录，`CACHE` 为构建缓存，`OUT` 为已创建的空输出目录。仅对刚在本机构建并通过校验的模板计算上述摘要。使用其他来源时应独立核对摘要。Mac 导出器仍从固定的 2.2.9 工具包读取公共脚本和许可证，模板中的可执行文件在两个平台保持一致。不要把本地游戏、个人图标或签名资料放进通用工具包。

Windows 套件中的 `Start-IPA.cmd` 可在 Windows 上构建并启动图形界面。发布包还会带上用同一版源码编译的 `StarDuo Builder.exe`。

如只需轻量源码助手，可运行 `python3 -IB scripts/build_mac_builder.py "$OUT/StarDuo Builder.app"`。打包脚本会读取工作树中的 Git 跟踪文件。助手使用本机临时签名，未经 Apple 公证。分发前请复核压缩包、架构、签名、许可证及隐私扫描。

```sh
python3 -IB tests/test_mac_offline_kit.py
python3 -IB tests/test_mac_offline.py
python3 -IB tests/test_builder_gui.py
```
