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
