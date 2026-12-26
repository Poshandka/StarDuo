# SMAPI 贴图与路径回归

先按项目 README 用本机 Steam 游戏构建一次。从构建缓存中读取已固定摘要的 SMAPI 源码，用单独的输出目录保存临时源码和测试结果。无需复制或修改 Mod。

```sh
python3 tests/ImageOverlayChecks/check.py \
  --game-input-dir "$game" --dotnet "$dotnet_x64" \
  --smapi-source-zip "$cache/downloads/$(python3 -c 'import json; print(json.load(open("packaging/dependencies.json"))["smapi"][1])')" \
  --artifacts "$out"
```

- `game` 指向 Steam 原版 `MonoGame.Framework.dll` 所在目录。macOS Steam 的程序集为 x64，Apple 芯片 Mac 可以通过 Rosetta 使用 x64 .NET 10。也可将目录指向构建生成的 iOS MonoGame 的 Release 托管程序集，测试仅调用托管颜色和矩形运算。
- 同一批输入分别调用上游 SMAPI 的 `PatchImageImpl` 和应用实际使用的 `HostedImageOverlay.Apply`。覆盖原图偏移、稀疏边缘、内部空洞、全透明、不透明、半透明及透明度阈值，并检查目标区外像素和源图不变。另测自定义纹理、其他像素格式及非主线程回退。
- 比较路径规范化前后输出，覆盖混合分隔符、中文、首尾空白、空字符串和非法字符。测试用内存代替 GPU，不能证明真机时间或显示正确。
- 真机需使用同一份独立存档和模组组合，完全退出后重启。仅在隔离测试模式 `STARDUO_ISOLATED_DEVICE_TEST=mods-expansions` 记录首帧及可操作时的累计计数。可额外设置 `STARDUO_QA_ORIGINAL_OVERLAY=1` 走上游叠加路径，路径规范化优化仍然生效。该对照没有进入新处理函数，所以函数计数为零，不能解读为零回读。
- `visible` 统计实际写入的叠加区，`direct` 统计完全不透明、跳过目标回读的次数。`beforePixels` 按上游只裁去透明行的规则计算，`readPixels` 是实际向目标纹理请求的像素数。源图读取、其他贴图操作和驱动内部传输不在统计范围内。`milliseconds` 是主线程调用总墙钟耗时，GPU 执行时间未知。
