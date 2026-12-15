# 棱彩恐龙 1.0.1 回归

此测试会在内存中改写并执行本地 Mod 的前缀方法。只使用可信的原始文件。测试直接编译当前工程的 HostedPatchCompatibility，不启动游戏、不读取存档，也不写入 Mod 目录。

- `GAME` 指向 Steam 1.6.15 游戏 DLL 所在目录，`SMAPI` 指向含 StardewModdingAPI.dll、0Harmony.dll 和 SMAPI.Toolkit.CoreInterfaces.dll 的 SMAPI 4.5.2 构建目录。需要时用 `-p:SmapiEntry=...` 替换同版本入口 DLL。
- `CODE` 和 `CP` 分别指向作者包中 PrismaticDinosaur 和 [CP] Prismatic Dinosaur 的 manifest.json 所在目录。也可将 `CODE` 换成已适配的 1.0.1 源码构建目录，再运行一次。
- `WORK` 为私有输出目录。`DOTNET` 指向与游戏程序集架构匹配的 .NET 10，Mac Steam x64 使用 x64 版 dotnet。

```sh
"$DOTNET" build tests/ModCompatibilityMatrix/PrismaticDinosaurChecks -c Release \
  -p:Game="$GAME" -p:Smapi="$SMAPI" --artifacts-path "$WORK"
"$DOTNET" "$WORK/bin/PrismaticDinosaurChecks/release/PrismaticDinosaurChecks.dll" \
  "$CODE" "$CP"
```

成功时显示 PASS 和实际 MVID。测试读取作者的怪物、蛋与贴图映射，用内存表模拟内容失效与恢复。仅在测试副本中固定随机值，分别检查命中和未命中、ID／版本／MVID 拒绝条件、缺项告警及回退原版掉落。实际 Content Patcher 加载、完整贴图、游戏中生成和掉蛋仍需真机验证。
