# 读档地图边界检查

使用本机受支持的 Steam 1.6.15.24356。将 `game` 设为包含原版 `Stardew Valley.dll`、`StardewValley.GameData.dll`、`MonoGame.Framework.dll` 和 `xTile.dll` 的目录。Mac 版为游戏目录下的 `Contents/MacOS`。将 `out` 设为源码外的新目录，`dotnet_x64` 指向 x64 .NET 10 运行时。在仓库根目录用 .NET 10 SDK 编译。Apple 芯片 Mac 运行 x64 程序需要 Rosetta。

```sh
dotnet build tests/MapCompatibilityChecks -c Release \
  "-p:GameInputDir=$game" "-p:StarDuoPrivateBuildRoot=$out"
"$dotnet_x64" "$out/bin/MapCompatibilityChecks/Release/net10.0/MapCompatibilityChecks.dll" "$game"
```

测试直接编译宿主的地图检测与修复代码。在内存中用游戏类和 xTile 地图构造小农场，检查农舍入口和占地、人物站立点、建筑附加占地、异常隔离及地图恢复。用游戏更新组件和 HUD 消息队列核对中英文摘要、恢复期间等待、对话结束后提示、同档去重、重新读档和换档清除。测试不读取个人存档，也不启动图形界面。完整读档和屏幕显示另验。

## 一键修复专项

同一条命令还会验证修复。距离搜索用穷举排序对照空地图、边角、同距离和极端坐标。建筑和人物专项用带地板、墙、水、门、建筑及物品的合成地图，验证碰撞框、附加占地、原位置部分重叠、房屋出口、回调失败、无处放置与同次修复的对象竞争。备份专项在临时目录生成成对存档和日间检查点，检查重复备份、空目录、文件损坏、错档和缺件保护。符号链接用例只在非 Windows 系统上运行。

游戏内提问、保存和重新读档的验证范围见 [SD-206](../../docs/TESTING.md#sd-206-越界一键修复)。手工复测请使用独立测试目录及存档副本，先核对备份中的文件，再测试保存和恢复。

## 切图后的落点

同一命令还会驱动游戏更新组件，模拟农舍比目标地图更宽、重复出门、淡入未结束、对话和控制冻结、落在水里、四面封闭、负一像素、同地图传送、同名不同实例和联机。分别检查台阶完整和被地图截断的门廊。检查镜头跟随、正常行走不触发、无落点时只提醒一次，并核对建筑、村民和物品没有被移动。实际切图和存档副本的对照见 [SD-216](../../docs/TESTING.md#sd-216-切图后的安全落点)。
