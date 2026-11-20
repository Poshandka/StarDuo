# 在 Windows 上制作 Stardew 2.0

适用于 Windows 11 x64 的 Intel 和 AMD 电脑。准备好 Steam 安装的《星露谷物语》1.6.15.24356（Steam 构建 16826371）。可以在 Steam 的游戏属性里点「已安装文件 → 浏览」复制游戏目录。

生成 IPA 前请先取得与 2.0 **构建 144** 匹配的离线工具包。GitHub 源码下载适合直接制作 Windows 桌面版。若手上只有源码，制作 IPA 所需的离线工具包要先在 Apple 芯片 Mac 上生成。[Mac 制作工具包的步骤](BUILD.zh-CN.md)

1. 将 **StarDuo-2.0-Windows-x64.zip** 完整解压到一个可以写入的文件夹，保留里面的 `starduo.cmd`、`tools`、`desktop` 和 `ios-host.zip`。
2. 在这个文件夹打开 PowerShell，把下面引号里的路径换成自己的 Steam 游戏目录并运行。

```powershell
.\starduo.cmd "D:\SteamLibrary\steamapps\common\Stardew Valley"
```

成品在工具包旁的 **output\Stardew-2.0.ipa**。重复运行会保留上次的文件，依次生成 `Stardew-2.0 (2).ipa`、`Stardew-2.0 (3).ipa`。可以在命令末尾加 `--output "D:\Output\Farm.ipa"` 指定一个新的文件名。

工具包自带 x64 运行环境和对应的 iOS 模板。这个步骤可以断网完成，无需安装 .NET、Xcode 或连接 Mac。工具核对游戏程序、素材和成品，成功后显示完整路径和 SHA-256。用自己的签名方式安装到 iPhone 或 iPad，最低系统版本为 18.0。

如果提示游戏版本或素材不匹配，请检查 Steam 里的游戏版本，再使用「验证游戏文件的完整性」。额外放入 Content 的非游戏文件也会影响校验。存档和个人 Mod 文件夹由玩家自己保管，游戏内可以再导入兼容 Mod。

GitHub 提供源码和制作方法。Windows 用户需要先取得对应版本的离线工具包；维护者可在配好构建环境的 Apple 芯片 Mac 上运行 `python3 starduo.py --windows-kit "自己的 macOS Steam 游戏目录"` 生成它。工具包使用创建者本地生成的图标、百科和存档读写组件，和包含完整游戏的 IPA 一起保存在本地。


## 生成能在 Windows 直接玩的版本

在源码目录或离线工具包内运行以下命令。源码会从固定来源获取构建工具，离线工具包已备好这些组件。完成后解压整个 `output\Stardew-2.0-Windows-x64.zip`，双击 `Stardew\Stardew.exe`。

```powershell
.\starduo.cmd --desktop "D:\SteamLibrary\steamapps\common\Stardew Valley"
```

电脑按 F8 查看六位配对码，在同一局域网内用 iPhone 上的 Stardew 选择这台电脑即可连接。Windows 如询问网络权限，允许游戏在当前的专用网络通信。
