# StarDuo 模块索引

| 入口 | 责任与主要边界 | 最短验证 |
| --- | --- | --- |
| `starduo.py`、`build_full_ipa.py`、`scripts/` | 本地 Steam 输入、依赖摘要、离线模板、打包与来源校验 | Python 回归、真实打包 |
| `PortableBuilder/`、`packaging/windows-gui/`、`packaging/mac-builder/` | 两端助手、素材检查、选择 PC Mod、离线组件 | 离线套件、WindowsContentChecks、两端操作 |
| `AssemblyPreparation/`、`patches/` | 对受支持程序集和固定上游源码做适配。改写仅在结构匹配时生效 | 对固定依赖检查补丁、计数和原版差分 |
| `StarDuo.ModLibrary/`、`ModManagement/` | 导入、依赖、配置、安装和恢复 | DesktopModChecks、ModRecoveryChecks |
| `StarDuo.ModRuntime/` | 运行时方法适配、补丁回退、路径和日程 | HostedModPathChecks、实际依赖组合 |
| `PcCoreHost/`、`packaging/monogame/`、`NativeUI/` | 游戏宿主、输入、绘制、声音、帧率与副屏 | FrameBudgetChecks、专项测试、真机 |
| `desktop/` | 桌面宿主和伴侣端 | Mac、Windows 分别加载和配对 |
| `tools/`、`tests/` | 本地流程和验证，不参与游戏源码指纹 | [分层回归](TESTING.md) |

共享界面根据固定来源重建，修改经 `patches/shared-ui.patch`、`build_native_ui.py` 或 `adapt_remote_ui.py`。MonoGame 尽量改 `packaging/monogame/`，上游改动保留补丁。SMAPI 同理。修改依赖时分别验证固定版本、许可证、补丁和设备回退行为。

`scripts/build_identity.py` 列出参与 `sourceId` 的文件。发布包可能额外包含文档，例如 Windows 的说明来自 `docs/WINDOWS.zh-CN.md`。必须另查实际包内文件、版本和校验值。测试数据、个人 Mod、原始游戏资源、签名和归档留在私有工作区。
