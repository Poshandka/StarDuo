# 家具与油漆桶兼容检查

使用当前工作区的兼容代码，在内存中改写本地的 Alternative Textures 8.1.1 和 Furniture Framework 3.3.0。测试只读取两个 Mod 程序集，不运行 Mod，不改原始文件和存档。

准备与运行环境架构相符的 .NET 10、受支持的 Steam 游戏程序集目录 `GAME`、含 StardewModdingAPI.dll、Mono.Cecil.dll 和 SMAPI.Toolkit.CoreInterfaces.dll 的本机 SMAPI 构建目录 `SMAPI`。将 `AT_DLL` 和 `FF_DLL` 指向两个原始程序集，用私有目录 `WORK` 接收产物。

```sh
dotnet build tests/ModCompatibilityMatrix/FurnitureAppearanceChecks -c Release \
  -p:Game="$GAME" -p:Smapi="$SMAPI" --artifacts-path "$WORK"
dotnet "$WORK/bin/FurnitureAppearanceChecks/release/FurnitureAppearanceChecks.dll" \
  "$AT_DLL" "$FF_DLL"
```

预期两行 PASS，分别命中 4 和 6 个调用点。另检查未知 MVID 跳过、重复改写、短跳转范围及单图蓝色扶手椅的款式数。游戏内还需用独立存档打开油漆桶、连续翻页、选款、旋转、入座、置物、过夜并重新打开游戏。验证只还原其中一件时，同款的另一件保持原来的外观。
