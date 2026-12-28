# 树木透明度回归

使用本机 Steam 游戏和 SMAPI 4.5.2 对应的程序集，另备可信的 Transparency Settings 1.2.1。下列命令只在内存中检查原 Mod 和改写后的调用点。输出目录放在源码外。

```sh
dotnet build tests/ModCompatibilityMatrix/TreeTransparencyChecks -c Release \
  -p:Game="$GAME" -p:Smapi="$SMAPI" --artifacts-path "$OUT"
dotnet "$OUT/bin/TreeTransparencyChecks/release/TreeTransparencyChecks.dll" "$MOD/TransparencySettings.dll"
```

测试使用真实 SMAPI 反射实现，通过模拟联机标志检查回退。覆盖未知版本、MVID、调用点变化、重复应用、访问对象复用、其他写入方、树木间隔离以及离开场景后的弱引用释放。

在隔离设备测试环境 `STARDUO_ISOLATED_DEVICE_TEST=mods-missing` 中，可用 `STARDUO_QA_TREE_ALPHA=original` 恢复原路径作对照。正常启动不读取这个试验值。固定存档、Mod、朝向和画质，分别记录农场、森林、背包、地图和返回森林的单步更新与实绘间隔。排除转场、对话和跨场景窗口。联机和画面仍须在游戏内另测。
