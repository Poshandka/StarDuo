# 读档地图边界检查

使用本机受支持的 Steam 1.6.15.24356。将 `game` 设为包含原版 `Stardew Valley.dll`、`StardewValley.GameData.dll`、`MonoGame.Framework.dll` 和 `xTile.dll` 的目录。Mac 版为游戏目录下的 `Contents/MacOS`。将 `out` 设为源码外的新目录，`dotnet_x64` 指向 x64 .NET 10 运行时。在仓库根目录用 .NET 10 SDK 编译。Apple 芯片 Mac 运行 x64 程序需要 Rosetta。

```sh
dotnet build tests/MapCompatibilityChecks -c Release \
  "-p:GameInputDir=$game" "-p:StarDuoPrivateBuildRoot=$out"
"$dotnet_x64" "$out/bin/MapCompatibilityChecks/Release/net10.0/MapCompatibilityChecks.dll" "$game"
```

测试直接编译宿主的 `MapBounds.cs` 和 `MapCompatibility.cs`。在内存中用游戏类和 xTile 地图构造小农场，检查农舍入口和占地、人物站立点、建筑附加占地、异常隔离及地图恢复。用游戏更新组件和 HUD 消息队列核对中英文摘要、恢复期间等待、对话结束后提示、同档去重、重新读档和换档清除。测试不读取个人存档，也不启动图形界面。完整读档和屏幕显示另验。
