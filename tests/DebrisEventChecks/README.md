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
for path in capacity scan collector position bounds resting tile bag centre count overlay preview bounce capacity,scan,collector,position,bounds,resting,tile,bag,centre,count,overlay,preview,bounce
do
  STARDUO_DEBRIS_DISABLE="$path" "$dotnet_x64" "$check" "$out/game" "$game" || exit 1
done
```

完整检查对照单人候选、原版范围判断、坐标越界、弹跳、插值、暂停、多碎片、物品特例、Mod 保护和同一更新内的空位与堆叠变化。诊断轮检查各开关独立生效。调试启动时可通过环境变量逐个关闭快路径，变量只在进程内读取一次。不要修改 Mod 兼容标志来测性能。

构建报告的 `debrisSites` 是插入的调用点数。真机记录中 `debris.disabledPaths`、命中数和 `nativeReasons` 分别说明诊断开关、实际执行和回退。静止物品会实时检查地板和墙面。关闭 `tile` 只禁用静止地板的简化分支，关闭 `resting` 则连同坐标复用一起关闭。关闭 `collector` 同时停用单人玩家在场检查和拾取者搜索优化。核对日志中的 `clearHits`、`restingHits` 和 `presencePatched`。若在场检查显示 SKIP，请核对实际 Steam 程序集是否匹配此入口限定的 MVID。实机掉落物数量、运动、归属、拾取与耗时需要另行对照。

开启受支持的 SpaceCore 1.28.4 后，可用 `prefixHits` 和 `prefixMisses` 核对物品 ID 前缀比较的复用情况。这两个计数仅涵盖游戏线程上的可缓存比较，背包和堆叠容量始终按当前状态判断。

使用 `STARDUO_DEBRIS_DISABLE=scan` 单独关闭背包查找起点优化。该项只处理已核对的容量规则、满背包和唯一的普通候选物品。原版循环仍检查该格的品质和实时堆叠条件。性能记录中的 `scanStarts` 统计改用候选格作为起点的次数，`skippedSlots` 统计因此跳过的前置格数。测试时在同一次更新内改动堆叠、腾出更早的空格并放入第二个同类物品，确认拾取立即遵循新状态。

## 远处怪物的投射物检查

启用上面的 `CheckDebrisPaths` 后也会核对恐龙的移除判断。对原版 Steam 程序集使用 `--baseline`。对构建 240 的受支持游戏程序集，测试会逐槽比对原始方法和新入口，并临时安装、解除怪物本身和基类的测试钩子。检查不加载个人存档。

```sh
STARDUO_BENCH_MONSTERS=1 "$dotnet_x64" "$check" "$out/game" "$game"
```

这项可选测试预热后各运行 10 万次，输出当前线程每次完整检查的托管分配字节数。桌面 .NET 和设备的执行环境不同，结果只用于核对分配变化。

## 294 的单槽和密集落地声差分

用当前源码生成的游戏程序集跑完整检查。除索引有效和越界的情况，还要看同一物理槽替换内容、清空、多个碎片和中间空洞。`count` 同时关闭更新中的单槽索引优化和快速计数。对照时保留其他开关，比较每步更新和同一显示回调内第 2 步及以后合计用时。

仅关闭重复落地声合并可用 `STARDUO_DEBRIS_DISABLE=bounce`。`debrisSites.bounce` 表示准备阶段插入的调用点数。性能窗口的 `bounceRequests`、`bounceMerged` 分别是落地分支的原始请求数和合并数。`bouncePatched` 表示相关补丁触发兼容回退。`nativeReasons` 里的 `BounceBank` 和 `BounceContext` 分别表示音效库和场景不匹配。用限定区间内的 CueStart 和 CueSubmit 核对请求和实际提交。

可选设置 `STARDUO_TEST_SAAT_DLL` 指向本地已验证的 SAAT.API 1.1.3-unofficial.1-p1xel8ted 程序集，并在测试命令后追加本机游戏运行目录和 smapi-internal 目录。测试会检查原音效库、同对象复用、嵌套包装以及未识别实现的回退。该测试不播放音频。

```sh
STARDUO_TEST_SAAT_DLL="$saat" "$dotnet_x64" "$check" "$out/game" "$game" "$runtime" "$runtime/smapi-internal"
```

## 两种 Steam 原件的改写对照

将 `tool` 指向本次构建的 `AssemblyPreparation.dll`，`mac` 和 `windows` 分别指向两份原版 DLL 所在目录，`work` 指向仓库和游戏目录外的私有临时目录。

```sh
python3 tests/DebrisEventChecks/core_parity.py "$tool" "$mac" "$windows" "$work"
```

脚本检查两种输入的调用点，另在临时副本上保留 MVID 并改变内容，验证不启用专用优化。运行行为仍需分别执行上面的差分。
