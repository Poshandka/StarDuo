# Windows 10 / 11 x64 图形打包助手

1. 完整解压对应版本的 StarDuo Windows 离线工具包。使用独立助手时，将 `StarDuo Builder.exe` 放在 `starduo.cmd` 旁边，把附带的 `tools\art` 合并到工具包的同名目录。
2. 双击 `StarDuo Builder.exe`，在农场木牌下选择「完整 IPA」或「Windows 桌面版」。
3. 选择或拖入含有 `Stardew Valley.dll` 和 `Content` 的 Windows Steam 游戏文件夹。默认保存在工具包的 `output` 目录，也可另选保存位置。不要保存在游戏文件夹或工具包的 `desktop` 里。
4. 点绿色生成按钮，等待校验完成。重名时会自动编号。点「打开所在文件夹」可直接找到本次成品。

| 选择 | 成品与使用方式 |
| --- | --- |
| 完整 IPA | `Stardew-版本号.ipa`，自行签名后安装到 iPhone 或 iPad。 |
| Windows 桌面版 | `Stardew-版本号-Windows-x64.zip`，完整解压，打开 `Stardew\Stardew.exe`。 |

助手不会上传游戏，也不会下载工具包或替换 iOS 模板。游戏版本和 Mod 兼容性取决于所用的工具包。Windows 10 出现 CET 提示时请换用同版本的 Windows 10 x64 兼容包。

## 从源码启动

没有预编译文件时，双击工具包中的 `Start-IPA.cmd`。它会用系统自带的 .NET Framework 4.x 编译器从 `tools\StarDuoGui.cs` 生成并启动助手。请使用可写入的文件夹。两个产品都在同一个窗口中。

`scripts/windows_kit.py` 将启动入口写入工具包根目录，源码和像素画位于 `tools` 与 `tools\art` 中。缺少图片时自动使用纯色控件。IPA 调用 `tools\StarDuo.Builder.exe`，桌面版用离线包的 Python 直接运行 `desktop\pack.py`。原有 `starduo.cmd` 保持不变。
