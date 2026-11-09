# StarDuo

简体中文 · [English](README.en.md) · [构建与安装](docs/BUILD.zh-CN.md)

StarDuo 是面向 **iPhone、iPad、Duo 布局及 Apple 芯片 Mac** 的《星露谷物语》增强项目，基于 [nxnative](https://github.com/seedds/nxnative)。竖屏上方是游戏，下方是可触控的副屏；横屏可以铺满游戏画面。双屏交互受 [SV3DS](https://github.com/gonzalo-araoz/SV3DS-releases) 启发。

**StarDuo 1.0** 对应应用构建 **1.6.44**，支持 Switch 游戏更新 **1.6.15.13**。[版本说明](RELEASES/1.0.md)

| 功能 | 说明 |
| --- | --- |
| 竖屏副屏 | 上下各占一半，按键在两侧。可浏览背包、地图、日历、社交和任务；对话、箱子和工作台会按场景显示。 |
| 道具整理 | 副屏支持拖拽、拆分、合并、整理及存取，按游戏规则处理。打开独立副屏工具时仍可在主屏移动。 |
| 主屏触控 | 点按寻路、交互和选择合适的随身工具；捏合缩放。可调虚拟摇杆的慢走区。 |
| 离线百科 | 按物品查来源、用途、配方和任务关联；从背包或社交页可打开相关条目。构建时生成并装进应用更新。 |
| 局域网联机 | 同版 StarDuo Mac 和 iOS 构建可从游戏的本地联机菜单开房、加入。已在同一台 Mac 的原生宿主与 iOS 模拟器之间验证。 |

## 机型与系统要求

| 平台 | 系统要求 | 芯片或机型 |
| --- | --- | --- |
| iPhone | iOS 26.0 或更新版本 | 支持 Metal 4 的机型，例如搭载 A14 仿生的 iPhone 12。 |
| iPad | iPadOS 26.0 或更新版本 | 支持 Metal 4 的机型，例如 iPad（第 10 代）、iPad Air（第 4 代）、iPad mini（第 6 代）或搭载 M1 的 iPad Pro。 |
| Apple 芯片 Mac | macOS 27.0 或更新版本 | 构建基线为 Apple M1。机型需支持 macOS 27。 |
| Duo 展开布局 | Apple 芯片 Mac 上的 iOS 模拟器 | 已验证展开内屏竖屏下的双屏布局和离线百科。 |

表中的 iPhone 和 iPad 机型是 Metal 4 的硬件示例。实体 iPhone 和 iPad 的安装与运行、两台实体设备之间的 Wi-Fi 联机和锁屏恢复仍待实测。Mac 宿主在 M4 Mac 上完成本地编译验证。[Apple Metal 兼容机型](https://support.apple.com/zh-cn/102894) · [macOS 27 兼容机型](https://support.apple.com/en-us/127255)

## 本地构建

在 Apple 芯片 Mac 上使用构建指南列出的工具。此次验证使用 Xcode 27.2。用有权使用的游戏输入在本机生成未签名 iOS IPA 或 Mac 应用。iOS 可分开生成首次初始化的 Resources 包和后续 Update 包。[中文构建指南](docs/BUILD.zh-CN.md)

## 项目声明

StarDuo 是独立维护的玩家项目，和 ConcernedApe、任天堂没有官方关系。这里提到游戏和平台的名字，是为了说明项目适配什么。游戏内容和商标归各自的权利人。

GitHub 上只发项目源码、构建工具、说明和校验文件。游戏本体、固件、密钥、从游戏里提取的素材、改过的游戏程序、用游戏数据生成的百科、存档和安装包，都请留在本地。请不要在项目里分享或索取游戏文件、密钥和未经授权的下载链接。

请用自己有权使用的游戏文件在本地构建。开源许可只适用于本项目相应的代码和组件。分享游戏内容或绕过技术保护前，请先确认游戏许可和适用法律是否允许。[许可证与组件声明](LICENSES.txt)

如果你认为仓库里的内容侵犯了你的版权或商标权，可以向 GitHub 反馈，并附上对应文件或发布页面的链接。[GitHub 版权与商标反馈](https://docs.github.com/en/site-policy/content-removal-policies/submitting-content-removal-requests)
