# 在 Windows 上用 StarDuo 2.2.9 打包

安装 Windows Steam 版《星露谷物语》**1.6.15.24356**（Steam 构建 16826371）。按电脑系统下载一个含打包助手的工具包，Intel 和 AMD 的 x64 电脑都用这一套。游戏文件留在本机，常规打包可离线完成，无需 Mac 或 Xcode。

| 电脑系统 | 下载 2.2.9 工具包（构建 274） |
| --- | --- |
| Windows 11 x64 | [Windows 11 离线工具包](https://github.com/Poshandka/StarDuo/releases/download/v2.2.9/StarDuo-2.2.9-Windows-x64.zip) |
| Windows 10 x64 | [Windows 10 兼容工具包](https://github.com/Poshandka/StarDuo/releases/download/v2.2.9/StarDuo-2.2.9-Windows10-x64.zip) |

## 用打包助手生成完整 IPA 或桌面版

1. 将整个 ZIP 解压到一个新的可写文件夹。保留 `tools`、`desktop`、`VERSION` 和 `ios-host.zip` 等文件，直接双击最外层的 **`StarDuo Builder.exe`**。请勿只复制 EXE 或在压缩包里运行。
2. 在 Steam 游戏库里右键《星露谷物语》，点「属性 → 已安装文件 → 浏览」。把含有 `Stardew Valley.dll` 和 `Content` 的游戏文件夹拖入助手，或点「选择」。已自动填入正确目录时可直接继续。
3. 给 iPhone 或 iPad 打包就保留「完整 IPA」，想在这台电脑上玩就选「Windows 桌面版」。确认「保存到」，默认是工具包内的 `output`。另选位置时，避开游戏目录和工具包的 `desktop` 子目录。
4. 点右下角的绿色生成按钮。完成后点「打开所在文件夹」。重名文件会自动编号，旧文件保留。

| 选择 | 成品 | 使用方法 |
| --- | --- | --- |
| 完整 IPA | `Stardew-2.2.9.ipa` | 内含游戏资源，需自行签名后安装到 iOS 或 iPadOS 18.0 及以上设备。 |
| Windows 桌面版 | `Stardew-2.2.9-Windows-x64.zip` | 完整解压后双击 `Stardew\Stardew.exe`，保留旁边的文件。 |

从源码制作的工具包如仅有 `Start-IPA.cmd`，双击它会通过系统的 .NET Framework 4.x 编译并打开同一个助手。若报告模板或校验错误，请重新完整解压同一版本的工具包，避免混用新旧文件。

## 用命令行生成完整 IPA（可选）

在解压后含有 `starduo.cmd` 的文件夹里打开 PowerShell，把引号中的路径换成自己的 Steam 游戏目录。

```powershell
.\starduo.cmd "D:\SteamLibrary\steamapps\common\Stardew Valley"
```

成品在工具包内的 **output\Stardew-2.2.9.ipa**。重复运行会保留上次的文件，依次生成 `Stardew-2.2.9 (2).ipa`、`Stardew-2.2.9 (3).ipa`。可以在命令末尾加 `--output "D:\Output\Farm.ipa"` 指定一个新的文件名。

工具包自带 x64 运行环境和对应的 iOS 模板。这个步骤可以断网完成，无需安装 .NET、Xcode 或连接 Mac。工具核对游戏程序、素材和成品，成功后显示完整路径和 SHA-256。用自己的签名方式安装到 iPhone 或 iPad，最低系统版本为 18.0。

如果提示游戏版本或素材不匹配，请检查 Steam 里的游戏版本，再使用「验证游戏文件的完整性」。额外放入 Content 的非游戏文件也会影响校验。存档和个人 Mod 文件夹由玩家自己保管，游戏内可以再导入兼容 Mod。

工具包会从你的 Steam 游戏生成副屏百科、桌面图标和存档读写组件。这些内容只进入你自己生成的 IPA。想从源码重建离线工具包时可参考 [Mac 构建指南](https://github.com/Poshandka/StarDuo/blob/v2.2.9/docs/BUILD.zh-CN.md)。

### 可选的内置前置 Mod

普通打包命令全程离线。如果要把 Content Patcher 2.9.1、SpaceCore 1.28.4 和 Generic Mod Config Menu 1.16.0 一起装进 IPA，第一次联网时使用下面这条命令。

```powershell
.\starduo.cmd "D:\SteamLibrary\steamapps\common\Stardew Valley" --with-frameworks
```

工具从固定的公开地址下载这三个前置并核对 SHA-256。原始 ZIP 保存在工具包内的 `framework-cache`。此后用普通命令即可离线复用，也可以将这个缓存一起复制到离线电脑上。三个前置在 App 内默认关闭，会随需要它们的 Mod 启用。

### 在 iPhone 或 iPad 上导入 Mod 和 Steam 存档

更新前请先备份存档和 Mod。使用新版工具包重新生成完整 IPA，沿用原签名和 App 标识覆盖安装，保留原应用。

打开一次 Stardew，在「文件 → 我的 iPhone 或我的 iPad → Stardew」即可看到两个文件夹。将整个农场文件夹复制到 `Saves`，再从游戏标题页点「加载」。将 Mod ZIP 或解压后的文件夹复制到 `Mods`，回到 App 即会自动导入。在模组管理中勾选后，下次启动游戏时加载。

- 启动游戏前打开「Mod管理 → 导入/更新」。可以选 ZIP 或解压后的 Mod 文件夹，也可以打开上级目录，勾选多个包后导入。更新时仅替换相同标识、版本号明确更高的正式版本，保留勾选状态和根目录的 `config.json`。通过「文件」自动导入时会跳过已装的 Mod。请另行备份自定义文件。[更新详情](https://github.com/Poshandka/StarDuo/blob/v2.2.9/README.md#mod-update)
- 在「存档中心」点「导入农场文件夹」，进入 `角色名_数字` 目录后点「打开」。如果只传了两个文件，点「从存档文件导入」，同时勾选主存档和 `SaveGameInfo`。传来的是 ZIP 时先解压。导入成功后，从游戏标题页点「加载」。


## Windows 10 x64 提示 CET 错误

如果运行 `starduo.cmd` 立即显示 `Your Windows doesn't fully support CET`，可以使用[Windows 10 x64 兼容工具包](https://github.com/Poshandka/StarDuo/releases/download/v2.2.9/StarDuo-2.2.9-Windows10-x64.zip)。将它解压到一个新文件夹，先运行 `.\starduo.cmd --help`。看到 `Usage` 后，再运行上面的 Steam 目录命令。

兼容版采用微软提供的应用级 CET 选项。与常规工具包相比，IPA 打包器少一层硬件栈保护，作用范围仅限本地进程。具体兼容性仍取决于 Windows 10 的系统构建号。[微软的 CET 兼容说明](https://learn.microsoft.com/en-us/dotnet/core/compatibility/interop/9.0/cet-support)

在同一离线包里加上 `--desktop` 即可制作 Windows 桌面游戏。这个入口用包内的 Python 打包，生成的 `Stardew.exe` 使用 Steam 游戏自带的 .NET 6 运行环境。

## 用命令行生成 Windows 桌面版（可选）

在源码目录或离线工具包内运行以下命令。源码会从固定来源获取构建工具，离线工具包已备好这些组件。完成后解压整个 `output\Stardew-2.2.9-Windows-x64.zip`，双击 `Stardew\Stardew.exe`。

```powershell
.\starduo.cmd --desktop "D:\SteamLibrary\steamapps\common\Stardew Valley"
```

离线工具包里的桌面打包命令也支持 `--with-frameworks`，与 IPA 共用同一个前置缓存。用源码直接制作桌面版时会自动准备这三个前置。

电脑按 F8 查看六位配对码，在同一局域网内用 iPhone 上的 Stardew 选择这台电脑即可连接。Windows 如询问网络权限，允许游戏在当前的专用网络通信。

### iOS 的 BCL 预编译档

在 Mac 上运行 `python3 starduo.py "/你的/Steam/游戏目录" --windows-kit --aot-profile bcl` 可以重新生成工具包。把新工具包交给 Windows 用户后，原有的一条命令继续有效。已有工具包的原生宿主在 Mac 生成时就选定了档位。默认是 `game`，`bcl` 目前只额外预编译 `System.Linq` 和 `System.Collections`，两档都保留用户游戏和 Mod 的解释执行。完整 `all` 档仅用于 Mac 上为自己构建的 IPA。
