# Windows 10 / 11 x64 图形打包助手

1. 将 Windows 10 / 11 x64 通用 ZIP 完整解压到可写入的新文件夹。保留原 ZIP，可供助手恢复缺失的组件。
2. 双击 `StarDuo Builder.exe`，在农场木牌下选择「完整 IPA」或「Windows 桌面版」。
3. 选择或拖入含有 `Stardew Valley.dll` 和 `Content` 的 Windows Steam 游戏文件夹。默认保存在工具包的 `output` 目录，也可另选保存位置。不要保存在游戏文件夹或工具包的 `desktop` 里。
4. 助手自动检查工具包与缓存。点「环境详情」可查看具体状态和重新检测。在「前置 Mod」勾选 Content Patcher、SpaceCore 或 GMCM，缺少所选前置时可点「一键补齐」。首次使用默认勾选已有的有效缓存，之后记住选择。取消勾选会从这次打包中排除该项，原缓存继续保留。
5. 点绿色生成按钮，等待校验完成。重名时会自动编号。点「打开所在文件夹」可直接找到本次成品。

两个生成按钮都会自动检查 Steam 的 `Content` 目录。若弹出「游戏素材检查」，可点「复制清单」或「打开游戏目录」，照提示处理后点「重新检查」。复查只核对素材，不下载、不删除、不移动文件。通过后再点绿色按钮生成成品。

| 选择 | 成品与使用方式 |
| --- | --- |
| 完整 IPA | `Stardew-版本号.ipa`，自行签名后安装到 iPhone 或 iPad。 |
| Windows 桌面版 | `Stardew-版本号-Windows-x64.zip`，完整解压，打开 `Stardew\Stardew.exe`。 |

助手只下载缺少或损坏的已选前置，并校验 SHA-256。其他打包组件可从原 ZIP 恢复，若清单本身缺失或损坏，请完整解压到新目录。游戏文件留在本机。

## 带上电脑里已安装的 Mod

选好游戏后，点「PC Mod」查看游戏目录下的 `Mods`。可直接把 SMAPI Mod 的 ZIP 或解压文件夹放进 `Mods`，默认不带入。一个 ZIP 中的多个 Mod 可以分开选。同 ID 同时有文件夹和 ZIP 时，优先使用文件夹及其中的配置。可以搜索、逐项勾选、全选可用项或清空。缺少前置、清单冲突、入口无效的条目会列出原因。补齐文件后点「重新扫描」。清单通过的代码 Mod 仍需在游戏中验证。

- 勾选内容包会一起选中所需前置。取消某个前置时也会取消依赖它的项目。已有同名内置前置时，如需电脑里的版本和配置，请先取消对应的内置选项。星露谷扩展和里奇赛德村请各自使用同一发行包里的全部组件，另备所需的 Farm Type Manager 和 Custom Companions。
- 只在本机打包。新 Mod 连同原有配置一起带入，成品可能含个人设置，请勿分发。首次导入后到游戏「Mod 管理」勾选启用。更新时请沿用原签名和应用标识覆盖安装，保留应用文稿，不要卸载或清空。已安装的同 ID 版本、配置和勾选状态以设备为准。要主动升级已有 Mod，请用「导入/更新」。电脑存档不随助手自动迁移。

## 从源码启动

没有预编译文件时，双击工具包中的 `Start-IPA.cmd`。它会用系统自带的 .NET Framework 4.x 编译器从 `tools\StarDuoGui.cs`、`tools\KitRepair.cs`、`tools\BuilderUpdate.cs`、`tools\PcMods.cs` 和 `tools\SteamContent.cs` 生成并启动助手。请使用可写入的文件夹。两个产品都在同一个窗口中。

手工预编译时也应加入 `SteamContent.cs` 与 `PcMods.cs`，保留 `tools\pc_mods.py`，并以 `/resource:SteamContent.txt,StarDuo.SteamContent` 嵌入逐文件清单。清单每行依次为小写 SHA-256、十进制字节数、相对 Content 的文件名，字段之间用一个空格分隔。文件名可以包含空格。更新支持的 Steam 版本时，用同版本原版文件生成清单并运行 `scripts/windows_kit.py` 的核对逻辑。正常打包使用原有的完整性校验，图形助手仅在发现差异、资源校验失败或手动复查时额外计算逐文件哈希。

`scripts/windows_kit.py` 将启动入口写入工具包根目录，源码和像素画位于 `tools` 与 `tools\art` 中。缺少图片时自动使用纯色控件。图形助手和 `starduo.cmd` 自动区分 Windows 10 与 11，选择对应的 IPA 打包程序。桌面版使用工具包自带的 Python 运行 `desktop\pack.py`。

## 更新助手

点击顶部的「检查更新」或旁边的版本号检查 GitHub 正式版。确认后下载 Windows x64 包，校验并在当前文件夹替换工具文件。更新前请关闭同目录的其他助手和打包命令，保留可写空间。建议将助手解压到独立文件夹。更新失败时会尝试还原，旧文件保存在本次 `.StarDuo-Update-…` 文件夹的 `previous` 子目录。
