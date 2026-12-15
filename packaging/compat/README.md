# 可选的内容包适配

以下工具按需单独使用，均不随 IPA 自动启用。游戏和 Mod 文件都由使用者在本地提供。

## 高级酒桶

需要 Custom Cask Mod 1.6.3、Advanced Casks Mod 2.0.1 的 CP 包及 CCM 包。请保留作者发行包中的其他前置与内容。SMAPI 使用与主工程一致的本机输出，包含 StardewModdingAPI.dll 和 SMAPI.Toolkit.CoreInterfaces.dll。

```sh
"$DOTNET" build packaging/compat/CaskStart -c Release --artifacts-path "$WORK/artifacts" -p:Smapi="$SMAPI"
```

将输出中的 manifest.json 和 CaskStart.dll 放入同一个独立目录，在 Mod 管理器中导入该目录。快速载入可能早于原框架第 120 次更新，兼容项在游戏启动事件的低优先级阶段提前调用原框架的内容包注册方法。框架自己的重载逻辑继续运行。其他版本不启用这个处理。取消勾选兼容项并重新启动即可恢复。

## Integrated Minecarts 4.6.0 与 Tsunami 1.0.0

仅针对已验证的小镇全水域地图。需要使用解压后的两个内容包，输出路径须不存在。脚本核对地图、入口文件与相关补丁的摘要。如果不匹配，请保留原包，另行核对版本和配置。

```sh
python3 packaging/compat/flooded_town.py "$CARTS" "$TSUNAMI" "$WORK/Minecarts-copy"
```

输出是同一 ID 的独立矿车包副本。保留原目录和配置，用副本替代测试库中的矿车包。两包同时加载时跳过已被水淹没的小镇和社区中心站，避免目的地落在水中。单独启用矿车时使用原有条件。关闭 Tsunami 后重启会恢复这些站。其他地图及组合需要另外测试。更新任一包时恢复原版并重新核对。

## Slim Hutch 1.1.0 与暴食戒指 1.0.0

这两个独立扩展需自行准备相应原包。构建时使用本机 Steam 游戏目录和已生成的 SMAPI 引用目录，后者需包含 StardewModdingAPI.dll、SMAPI.Toolkit.CoreInterfaces.dll、0Harmony.dll。

```sh
for addon in SlimHutchFix GluttonyCompanion
do
  "$DOTNET" build "packaging/compat/$addon" -c Release --artifacts-path "$WORK/$addon" -p:Game="$GAME" -p:Smapi="$SMAPI"
done
```

分别将扩展生成的 manifest.json 和同名 DLL 放进独立文件夹，在 Mod 管理里与原包一起导入、启用，重启后生效。取消勾选扩展并重启即可停用。无需改动原包。

- **SlimHutchFix** 只对 Wellbott.SlimHutch 1.1.0 的已核对贴图补一列透明像素，让图片覆盖 112×112 的绘制区域。星露谷 1.6 已有 7×4 占地和 (3,3) 入口，扩展不改建筑数据或已建房屋。其他尺寸或不同不透明像素的替换图不会被处理。
- **GluttonyCompanion** 是独立设计的可选玩法。作者公开的 AlphaMeece.GluttonyRing 1.0.0 代码入口为空。仅支持已核对的作者 DLL 和对应源码构建样本，需要 AlphaMeece.CP.GluttonyRing 1.0.0 及 Content Patcher。其他 DLL 版本保留原行为。只支持单人模式和未合成的戒指。
- 在皮埃尔店里用 500 金购买初始戒指，戴上后通过正常进食喂养。正食用值的普通食物按物品 ID 去重，星之果实和剧情进食不计。累计吃过 1、3、6、10、15 种后分别提升 1 至 5 点攻击。不会额外扣食物。两手都戴时先喂未满级的左手，增益取高值。进度写在戒指的 modData 里，摘下移除加成，戴回恢复。停用扩展不会清除进度。移除提供物品的原包前请先备份存档。

## Serene Greenhouse

本地构建 241 在准备游戏程序集时为祝尼魔的三参数构造函数接通 Harmony 后置补丁。无需单独安装 StarDuo 修正包。原模组和配套内容包仍需同时启用。
