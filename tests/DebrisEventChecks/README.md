# 掉落物坐标与暂停事件回归

先按项目首页用自己的 Steam 游戏生成 IPA。将 `ipa` 设为成品路径，`game` 设为含有 Steam 原版 `Stardew Valley.dll` 和 `MonoGame.Framework.dll` 的目录，`out` 设为独立的测试输出目录。`dotnet_x64` 指向 x64 .NET 10 的 `dotnet` 可执行文件。Steam 游戏程序集带有 x64 标记，Apple 芯片 Mac 可以通过 Rosetta 运行此桌面检查。

```sh
mkdir -p "$out/game"
unzip -o -j "$ipa" 'Payload/PcCoreHost.app/GameRuntime/Stardew Valley.dll' \
  'Payload/PcCoreHost.app/GameRuntime/StarDuo.GameXmlSerializers.dll' \
  'Payload/PcCoreHost.app/StarDuo.ModRuntime.dll' -d "$out/game"
"$dotnet_x64" build tests/DebrisEventChecks/DebrisEventChecks.csproj -c Release \
  "-p:GameInputDir=$game" "-p:StarDuoPrivateBuildRoot=$out"
"$dotnet_x64" "$out/bin/DebrisEventChecks/Release/net10.0/DebrisEventChecks.dll" \
  "$out/game" "$game"
```

运行 221 或 222 的对照时在末尾加 `--baseline`。检查会运行实际游戏程序集中的空队列、未到期事件、同一时刻的多个事件、暂停、恢复及回调重入。游戏帧率与声音需要在设备上另测。

## 沙漠与矿洞差分

沿用上面的私有目录和已提取的 IPA 程序集。先运行未改写的 Steam 事件基线，再运行已改写游戏的沙漠与矿洞分支。这里使用游戏类和独立的网络字段，不加载个人存档。

```sh
"$dotnet_x64" build tests/DebrisEventChecks/DebrisEventChecks.csproj -c Release \
  "-p:GameInputDir=$game" "-p:StarDuoPrivateBuildRoot=$out" \
  "-p:PreparedDir=$out/game" -p:CheckDebrisPaths=true
check="$out/bin/DebrisEventChecks/Release/net10.0/DebrisEventChecks.dll"
"$dotnet_x64" "$check" "$game" "$out/game" --baseline
"$dotnet_x64" "$check" "$out/game" "$game"
for path in capacity collector position bounds resting capacity,collector,position,bounds,resting
do
  STARDUO_DEBRIS_DISABLE="$path" "$dotnet_x64" "$check" "$out/game" "$game" || exit 1
done
```

完整检查对照单人候选、原版范围判断、坐标越界、弹跳、插值、暂停、多碎片、物品特例、Mod 保护和同一更新内的空位与堆叠变化。诊断轮检查各开关独立生效。调试启动时可通过环境变量逐个关闭快路径，变量只在进程内读取一次。不要修改 Mod 兼容标志来测性能。

构建报告的 `debrisSites` 是插入的调用点数。真机记录中 `debris.disabledPaths`、命中数和 `nativeReasons` 分别说明诊断开关、实际执行和回退。落地分支只复用当前坐标计算碰撞格，仍会运行后面的碰撞判断。实机掉落物数量、运动、归属、拾取与耗时需要另行对照。
