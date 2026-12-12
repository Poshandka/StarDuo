# 在 Windows 上制作 Stardew 2.2.7

常规工具包面向 Windows 11 x64 的 Intel 和 AMD 电脑。Windows 10 x64 遇到 CET 启动错误时，可使用下方的兼容工具包。准备好 Steam 安装的《星露谷物语》1.6.15.24356（Steam 构建 16826371）。可以在 Steam 的游戏属性里点「已安装文件 → 浏览」复制游戏目录。

在 Windows 上制作 IPA 时，完整解压 Windows x64 离线工具包，里面已备齐所需工具。构建 236 请使用 2.2.7 对应的工具包。[下载 Windows 离线工具包](https://github.com/Poshandka/StarDuo/releases/download/v2.2.7/StarDuo-2.2.7-Windows-x64.zip)

1. 将 **StarDuo-2.2.7-Windows-x64.zip** 完整解压到一个可以写入的文件夹，保留里面的 `starduo.cmd`、`tools`、`desktop` 和 `ios-host.zip`。
2. 在这个文件夹打开 PowerShell，把下面引号里的路径换成自己的 Steam 游戏目录并运行。

```powershell
.\starduo.cmd "D:\SteamLibrary\steamapps\common\Stardew Valley"
```

成品在工具包旁的 **output\Stardew-2.2.7.ipa**。重复运行会保留上次的文件，依次生成 `Stardew-2.2.7 (2).ipa`、`Stardew-2.2.7 (3).ipa`。可以在命令末尾加 `--output "D:\Output\Farm.ipa"` 指定一个新的文件名。

工具包自带 x64 运行环境和对应的 iOS 模板。这个步骤可以断网完成，无需安装 .NET、Xcode 或连接 Mac。工具核对游戏程序、素材和成品，成功后显示完整路径和 SHA-256。用自己的签名方式安装到 iPhone 或 iPad，最低系统版本为 18.0。

如果提示游戏版本或素材不匹配，请检查 Steam 里的游戏版本，再使用「验证游戏文件的完整性」。额外放入 Content 的非游戏文件也会影响校验。存档和个人 Mod 文件夹由玩家自己保管，游戏内可以再导入兼容 Mod。

工具包会从你的 Steam 游戏生成副屏百科、桌面图标和存档读写组件。这些内容只进入你自己生成的 IPA。想从源码重建离线工具包时可参考 [Mac 构建指南](BUILD.zh-CN.md)。

### 可选的内置前置 Mod

普通打包命令全程离线。如果要把 Content Patcher 2.9.1、SpaceCore 1.28.4 和 Generic Mod Config Menu 1.16.0 一起装进 IPA，第一次联网时使用下面这条命令。

```powershell
.\starduo.cmd "D:\SteamLibrary\steamapps\common\Stardew Valley" --with-frameworks
```

工具从固定的公开地址下载这三个前置并核对 SHA-256。原始 ZIP 保存在工具包旁的 `framework-cache`。此后用普通命令即可离线复用，也可以将这个缓存一起复制到离线电脑上。三个前置在 App 内默认关闭，会随需要它们的 Mod 启用。

### 在 iPhone 或 iPad 上导入 Mod 和 Steam 存档

IPA 的 iOS 界面由工具包里的模板决定。换用新版工具包后，在 Windows 重新运行同一条命令，并用原来的签名和 App 标识覆盖安装新生成的 IPA。

打开一次 Stardew，在「文件 → 我的 iPhone 或我的 iPad → Stardew」即可看到两个文件夹。将整个农场文件夹复制到 `Saves`，再从游戏标题页点「加载」。将 Mod ZIP 或解压后的文件夹复制到 `Mods`，回到 App 即会自动导入。在模组管理中勾选后，下次启动游戏时加载。

- 构建 209 起，在 App 设置点「Mod管理 → 导入Mod」直接进入「文件」。可直接选 ZIP，也可进入一个已解压的 Mod 文件夹后点「打开」。要混选，请在它们所在的目录点「打开」，勾选需要的 ZIP 和文件夹，最后点「导入」。构建 208 在「Mod管理」里先选择导入类型，构建 206、207 的入口在设置里的「导入模组」。
- 在「存档中心」点「导入农场文件夹」，进入 `角色名_数字` 目录后点「打开」。如果只传了两个文件，点「从存档文件导入」，同时勾选主存档和 `SaveGameInfo`。传来的是 ZIP 时先解压。导入成功后，从游戏标题页点「加载」。


## Windows 10 x64 提示 CET 错误

如果运行 `starduo.cmd` 立即显示 `Your Windows doesn't fully support CET`，可以使用[Windows 10 x64 兼容工具包](https://github.com/Poshandka/StarDuo/releases/download/v2.2.7/StarDuo-2.2.7-Windows10-x64.zip)。将它解压到一个新文件夹，先运行 `.\starduo.cmd --help`。看到 `Usage` 后，再运行上面的 Steam 目录命令。

兼容版采用微软提供的应用级 CET 选项。与常规工具包相比，IPA 打包器少一层硬件栈保护，作用范围仅限本地进程。具体兼容性仍取决于 Windows 10 的系统构建号。[微软的 CET 兼容说明](https://learn.microsoft.com/en-us/dotnet/core/compatibility/interop/9.0/cet-support)

在同一离线包里加上 `--desktop` 即可制作 Windows 桌面游戏。这个入口用包内的 Python 打包，生成的 `Stardew.exe` 使用 Steam 游戏自带的 .NET 6 运行环境。

## 生成能在 Windows 直接玩的版本

在源码目录或离线工具包内运行以下命令。源码会从固定来源获取构建工具，离线工具包已备好这些组件。完成后解压整个 `output\Stardew-2.2.7-Windows-x64.zip`，双击 `Stardew\Stardew.exe`。

```powershell
.\starduo.cmd --desktop "D:\SteamLibrary\steamapps\common\Stardew Valley"
```

离线工具包里的桌面打包命令也支持 `--with-frameworks`，与 IPA 共用同一个前置缓存。用源码直接制作桌面版时会自动准备这三个前置。

电脑按 F8 查看六位配对码，在同一局域网内用 iPhone 上的 Stardew 选择这台电脑即可连接。Windows 如询问网络权限，允许游戏在当前的专用网络通信。

### iOS 的 BCL 预编译档

在 Mac 上运行 `python3 starduo.py "/你的/Steam/游戏目录" --windows-kit --aot-profile bcl` 可以重新生成工具包。把新工具包交给 Windows 用户后，原有的一条命令继续有效。已有工具包的原生宿主在 Mac 生成时就选定了档位。默认是 `game`，`bcl` 目前只额外预编译 `System.Linq` 和 `System.Collections`，两档都保留用户游戏和 Mod 的解释执行。完整 `all` 档仅用于 Mac 上为自己构建的 IPA。
