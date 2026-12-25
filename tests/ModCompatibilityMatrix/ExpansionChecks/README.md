# 换肤与里奇赛德村回归

使用本地 Steam 游戏程序集、SMAPI 4.5.2 及两份原始 Mod DLL。测试用 Mono.Cecil 读取、在内存里改写后再读回，不启动 Mod 或写入输入目录。输出和日志放在仓库外。Apple 芯片的 Mac 如遇标为 x64 的纯托管 GameData，测试会在内存里按 AnyCPU 加载它，并核对 MVID。Steam 目录和打包产物保持原样。

- `GAME` 和 `SMAPI` 分别指向游戏与 SMAPI 程序集目录。
- `AT_DLL` 为 Alternative Textures 8.1.1 的 AlternativeTextures.dll。
- `RSV_DLL` 为 Ridgeside Village 2.5.18 旧开发包的 RidgesideVillage.dll。具体 MVID 见 ExpansionCompatibility.cs。已修正的作者重编译版本不应命中。
- `WORK` 为测试专用输出目录。

```sh
dotnet build tests/ModCompatibilityMatrix/ExpansionChecks -c Release --artifacts-path "$WORK"
dotnet "$WORK/bin/ExpansionChecks/release/ExpansionChecks.dll" "$GAME" "$SMAPI" "$AT_DLL" "$RSV_DLL"
```

检查错误 ID、版本、MVID、重复改写、ResourceClump 的参数类型、任务资源路径和头像配置读取。游戏内回归另用独立存档执行以下步骤。

1. 启用换肤框架和含熔炉的贴图包。用油漆桶点熔炉，检查初始键盘隐藏、点击搜索可输入，换肤后检查实际贴图。用画笔长按复制再点按应用，验证喷漆罐长按和目录点按能打开选择界面。
2. 保留换肤包，同开 SVE 与 RSV 及其前置。在独立农场满足 Sophia 初遇条件，进蓝月葡萄园并看完对话。进里奇赛德村看完 Lenny 欢迎剧情，检查角色、地图与任务板。有任务时通过接受按钮接单。
3. 回家过夜并完全退出，再读档检查熔炉的贴图与归属、剧情完成标记、未到期任务。检查 SMAPI 没有任务解析失败、肖像样式令牌缺失或补丁报错。无任务日不能替代接单验证。
4. 用作者完整包另测背景音乐与剧情音频。开发仓库未附的音频文件不能靠代码恢复。

另测触屏喷漆罐。长按目标进入选色页，选择外观和半径后按住 B，确认只关闭一层。轻点应用，重新选择同一物品的另一款外观，再点同一格。检查半径、颜色、目录返回、长按不重复触发，以及非换肤菜单、搜索输入和其他程序集的原有操作。

### 2.3.4 文本回归

同一命令也会执行点唱机、室友和两种婚后对白的测试。检查原键已经恢复、其他编辑器提供自定义文本、目标键仍缺失、重复执行以及礼物控制码保留等情形。真机复测请使用独立存档，分别核实 SVE 点唱机曲名、苹果入住后对白、Jio 回家赠礼、Zayne 冬季 14 日的对白回退。不要把合成输入检查计入实机剧情通过数。

复核两首点唱机曲目、花园、畜舍要求和剧情场所的显示名称。已有有效译文时应保持原值，缺少可靠对应关系的地图不自动替换。

缆车站回归用 xTile 构造跨层接缝，检查四季、地图变体、作者已有的投影规则和碰撞层。这里用测试类型记录构造参数。实际 DynamicShader 渲染需另在设备上验证。
