# 加工品品质继承顺序回归

本测试执行可信的本地 Artisan Products Copy Quality 1.1.1 DLL，读取 Steam 1.6.15 的 Data/Machines 和 Grains Overhull 1.1.11 的加工规则。它在内存中使用 SMAPI 4.5.2 事件对象注册作者的编辑器，按正式加载器的优先级顺序重放 Grains 的规则替换和追加。设定为启用燕麦且未安装 Cornucopia.MoreCrops。不会启动游戏、读取存档或写入 Mod 目录。

`GAME` 指向包含游戏 DLL 的文件夹，`CONTENT` 指向游戏 Content 目录，`SMAPI` 指向包含 StardewModdingAPI.dll 和其依赖的构建目录。可用 `-p:SmapiEntry=...` 指定同版本的另一份 StardewModdingAPI.dll。`JAS` 和 `GRAINS` 指向各自的 manifest.json 所在目录。`WORK` 为私有输出目录。运行时的 .NET 10 架构需匹配游戏程序集，Mac Steam x64 使用 x64 版 dotnet。

```sh
"$DOTNET" build tests/ModCompatibilityMatrix/ArtisanQualityOrder -c Release \
  -p:Game="$GAME" -p:Smapi="$SMAPI" --artifacts-path "$WORK"
"$DOTNET" "$WORK/bin/ArtisanQualityOrder/release/ArtisanQualityOrder.dll" \
  "$JAS" "$GRAINS" "$CONTENT"
```

输出依次为酒桶、罐头瓶、(BC)17 和非目标机器中允许继承品质的输出项数量与总数。测试覆盖原始顺序、延后编辑、从作者配置移除酒桶、重复改写及不匹配的版本、ID 和 MVID。完整 Content Patcher 的条件解析、实际加工成品和存读档仍需在游戏内验证。

另用 Steam 版 `MachineDataUtility.TryGetMachineOutputRule` 检查酒桶选方。预期原始小米、大麦、高粱会选中通用果汁，修复后分别选中各自的啤酒规则并指向 `(O)303`。黑麦、普通蔬菜、水果、其他内容包的标签仍按原规则处理。用例也覆盖配方缺失、自定义输出、果汁条件变化和重复应用。输入物品在内存中构造，谷物标签取自同一内容包的 `Harvestables.json`，加上游戏的蔬菜分类标签。
