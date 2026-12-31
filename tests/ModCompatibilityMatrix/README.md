# PC Mod 兼容测试

这是一套仅供测试的导入校验器、SMAPI 观察模组和结果核对工具。它们不随游戏打包。使用自有 Steam 游戏、可信 Mod 和独立农场副本。所有包含 Mod、存档、游戏文件、设备信息或日志的目录都放在仓库之外。

## 1　准备输入

游戏按仓库根目录 README 中的正式入口构建。输入来自同一游戏版本，保留模组需要的资源、翻译和前置。源码自行编译的样本与作者发行包分开登记，不能用前者的结果保证后者。每个测试文件夹只放一个实际 Mod，根目录含 manifest.json。私有 cases.json 是一个数组。

```json
[
  {"Id":"Author.Mod","Version":"1.0.0","Folder":"/path/to/one/unpacked/mod"}
]
```

Id 和 Version 应与实际清单一致。该输入文件只给测试机使用。核对来源、版本和目录后再执行。探针不计入样本，前置不重复计数。请按作者实际发行单元识别必须同时安装的配套内容包，清单里不一定声明了所有隐式依赖。

## 2　导入和静态核对

使用 Python 3.11 或更高版本。下列命令从仓库根目录执行。WORK 为外部私有工作目录，DOTNET 为项目工具链的 dotnet 路径。使用已有离线包源时加入项目使用的还原参数。如果单独复制本工具，在构建 Import 时追加 -p:StarDuoRoot 指向本地同版工程根目录。

```sh
T=tests/ModCompatibilityMatrix
"$DOTNET" build "$T/Import/Import.csproj" -c Release --artifacts-path "$WORK/bin"
"$DOTNET" "$WORK/bin/bin/Import/release/Import.dll" "$WORK/cases.json" "$WORK/imports"
```

每项都创建独立库。实际调用 StarDuo.ModLibrary 导入带 desktop/Mods 目录的 ZIP，核对每个文件的 SHA-256，重导并检查启用链接。import.jsonl 保存结果。该步骤不会运行第三方代码。存在失败项时进程返回非零值，明细仍保留。导入成功只代表这个文件结构可处理，不说明 PC、Android 或 iOS 的运行时相容。

## 3　过夜和冷读档

GAME 是本机受支持 Steam 目录中包含游戏程序集的目录。SMAPI 为同版本 SMAPI 输出目录，包含 SMAPI.Toolkit.CoreInterfaces 和 0Harmony。观察模组单独编译，不放入发行包。

```sh
"$DOTNET" build "$T/Probe/StarSceneCheck.csproj" -c Release --artifacts-path "$WORK/bin" -p:Game="$GAME" -p:Smapi="$SMAPI"
```

将 plan.json 写成分组名到 ID 列表的映射，例如 `{"firstbatch":["Author.Mod"]}`。每个组名使用 6 到 16 个小写英文字母，同一项在一份计划里仅列一次。按需每组只列一个待测 Mod，必要前置从导入目录中自动补入。隐式配套包需明确列出。复测用新组名和新计划，保留失败记录。

在已经启动的专用 iOS 模拟器中使用已初始化的隔离配置。要求 Library/Caches/StarDuoModDependencyValidation 中有正确的 Game、Game/Content 和一份可丢弃的 Saves 农场，进入时需在农舍内，有一个可用背包格。先退出游戏。模拟器、缓存和结果目录应位于同一 APFS 卷。只在无个人数据的测试环境中执行审阅过的包，模拟器不是恶意代码隔离边界。

```sh
python3 "$T/simulator.py" --set "$DEVICE_SET" --device "$SIMULATOR_ID" --bundle "$TEST_BUNDLE" \
  --imports "$WORK/imports" --plan "$WORK/plan.json" --sessions "$WORK/observations" \
  --probe "$WORK/bin/bin/StarSceneCheck/release/StarSceneCheck.dll" --run-trusted
python3 "$T/matrix.py" --imports "$WORK/imports" --plan "$WORK/plan.json" \
  --sessions "$WORK/observations" --result "$WORK/result.json"
python3 -B -m unittest discover -s "$T" -p 'test_*.py'
```

脚本只调用指定设备集中的 simctl。每组使用副本，结束时恢复原隔离目录。系统异常中断时先退出测试进程，按 observations/recovery.json 核实目录归属，再恢复隔离目录，保留所有副本。不要将脚本指向日常游戏设备。若输入设备集不在默认磁盘，务必传入对应的 --set。

## 4　判读

- 探针确认游戏偏好、SMAPI 数据和存档目录都在隔离配置中。只给测试副本指定独立的根目录，由 SMAPI 自行解析当前存档，避免掩盖 Json Assets、SVE 在载入时的路径错误。日志从同一隔离目录的 Data/StardewValley/ErrorLogs 读取。此测试仍需另行验证日常导档流程。
- 触发 Game1.NewDay(0)，需按顺序观察 Saving、Saved、DayStarted。冷读档要求不同进程、不同 SMAPI 会话、原农场 ID、递增一天、正确的角色标记和 17 个木材的标记、数量及品质。单个流程中断时，不把整组归因给某个 Mod。
- 基础通过要求两次核对注册表、版本、宿主加载状态和可归属的错误。其他 Mod 的日志单独保留。sessionErrors 是组内错误日志的行数，不能当作失败 Mod 数。检查 content-pack 或 loaded 的同时检查回调异常和内容补丁警告。游戏进程的资源报错只有在路径完整匹配本批次该项的包目录时才归到该项。不同导入批次的包目录标识可能变化，要使用运行时对应的 --imports。
- 只有由 MatrixProbe 调用的对应具体断言在两个进程均命中，才会记录 checked。没有断言的项目保持待测。每个命中只说明该规则或数据符合预期，不能替代对应玩法的完整验收。
- 首轮分组用来发现故障。再单独运行、补全前置或二分筛查。分别保留组合、设备类别、SMAPI 文件摘要、游戏版本和输入包摘要。模拟器的结果不能外推成真机通过率。

## 5　功能对照和复测

使用相同的探针、游戏版本、农场副本、前置和设置。计划中保留 `controlfarm` 给对照组，只加载必要前置，例如 `{"controlfarm":["Pathoschild.ContentPatcher"]}`。正式组换一个分组名。分别保存两次游戏进程的观察数据，汇总时再传入 `--control "$WORK/controls/controlfarm"`。不要将对照组加入正式样本数。

功能覆盖范围见 Probe/FeatureChecks.cs。当前断言检查实际加载的游戏数据或游戏方法返回值。对照中没有目标 Mod、两次均为 miss，且加载组两次均为 hit，才记为 observedDelta。confirmedDelta 另需核对运行记录和输入。任意一侧缺数据或抛错都不能算差异确认。内容包部署在单独进程时只带自己的前置。多个代码 Mod 同时打开时，即使断言命中也应保留组合标记。

如果多项共享可选前置，模拟器运行计划可以在各组重复列出前置。传给 matrix.py 的计数计划应只保留每组实际要统计的样本 ID。每个 ID 仅计一次。正式组与复测组分开记录，以便保留最初的异常。

### 隔离农场的两次功能检查

使用以 `trial` 开头的组名，例如 `trialtools`。在过夜前和新进程读档后分别执行一次检查。同一版本探针的 `controlfarm` 同步执行对照断言。此模式会临时操作菜单、物品、地图和规则，只能用于可丢弃的独立测试农场。常规组名保留原有的被动检查方式。不要把此探针放进个人游戏目录。

- `trialorchard` 增加常用整组 Mod 的接口、数据和规则检查。对照组可以为空，此时缺少相应 API 本身会使接口断言返回 miss。即使部署差异已确认，这类测试也只证明被调规则有效，不能推出用鼠标、触控或手柄完成了操作。
- `trialchildcheck`（孩子转 NPC）、`trialcommunity`（社区中心）、`trialcaskcheck`（熟成桶）、`trialtrackcheck`（矿车）沿用各自的前置与场景。若没有执行同场景的对照检查，只记双进程结果。过夜和读档检查的是农场、日期、角色与带标记木材，未专门断言的 Mod 私有数据不在保证范围内。
- 一个 Mod 可以有多个检查点。只在全部断言两次都命中时才记该项通过。对照必须有明确的两次 miss。只确认挂钩存在、无输出或出现异常均不足以证明效果。
- 运行计划写入所有实际部署 ID，包括每个组的依赖和配套包。计数计划去掉 `controlfarm`，每组只列需计数的唯一目标。两份计划均不得使用个人存档路径。下面的命令把同一组中额外加载的前置也纳入比对，避免将多包组合误算为单包结果。

#### 工具栏、名称令牌、工具升级与扩展玩法

将第 3 节模拟器命令的计划设为 `"$T/trialplay.json"`。它包含一个空白对照和六个试验组。使用同一次导入的 44 个包。核对时使用下列命令，3 个前置或配套包不重复计入 41 个目标。

```sh
python3 "$T/matrix.py" --imports "$WORK/imports" \
  --plan "$T/trialplay.count.json" --loaded-plan "$T/trialplay.json" \
  --sessions "$WORK/observations" --control "$WORK/observations/controlfarm" \
  --result "$WORK/trialplay-results.json"
```

请用中文环境、没有马和宠物的初始农场副本，清空戒指槽，保留工具和空背包格。观察模组在游戏实际的 30 tick 边界执行这些测试，直接调用部分 Mod 处理函数并传入临时游戏对象。该方式能验证指定逻辑，无法证明硬件按键事件、后台切换或完整剧情。对照不含目标模组与配套包，按组验证差异。不得据此推算所有 PC Mod 的通过率。

- Calcifer 的两个作者工程共用同一 ID 与版本。检查清单内的入口，物品分类测试需要 `Calcifer.dll`。若误选了 `EarlyCommunityUpgrades.dll`，只能得到服务检查结果。
- 这份 Gluttony Ring 的代码入口为空。配套包生成的六枚戒指可以核对图标和穿脱。仅有 `-assets-only` 或 `-services-only` 结尾的断言会保留记录并标记 `supportOnly`，不会计入代码玩法通过。
- 工具栏、NPC Tokens 和 Instant Tool Upgrades 的修复匹配特定程序集。更换编译产物需重新确认 MVID，匹配版本号不能替代确认二进制。

#### 自定义计划

```sh
python3 "$T/matrix.py" --imports "$WORK/imports" \
  --plan "$WORK/count.json" --loaded-plan "$WORK/deploy.json" \
  --sessions "$WORK/observations" --control "$WORK/observations/controlfarm" \
  --result "$WORK/verified.json"
```

若不同组使用的探针发生变化，要分别重跑各自的对照组。复测保留原始结果和修改理由，按唯一 ID 汇总，不能把重试次数加入样本数。

## 6　批量逐项测试

如要为整个输入库准备一项一组的运行计划，可以使用下列命令。前两条只检查文件和计划。为限制范围，可以给 individual.py 加一个或多个 --only 参数，值为 Mod 的 UniqueID。若某个 Mod 需要清单未注明的额外前置，可以通过 --companions 指定一个 JSON 文件，文件内容如 `{"Author.Mod":["Author.Helper"]}`。

```sh
python3 -B "$T/individual.py" --imports "$WORK/imports" --out "$WORK/profiles"
python3 -B "$T/suite.py" --imports "$WORK/imports" --profiles "$WORK/profiles"
```

在已经启动、符合第 3 节条件的测试模拟器上执行以下命令。每次使用新的输出目录。在开启整库测试前，建议先在单个已审查的 Mod 上走完相同流程。运行耗时取决于分组数和进程重启速度。

```sh
python3 -B "$T/suite.py" --imports "$WORK/imports" --profiles "$WORK/profiles" \
  --set "$DEVICE_SET" --device "$SIMULATOR_ID" --bundle "$TEST_BUNDLE" \
  --probe "$WORK/bin/bin/StarSceneCheck/release/StarSceneCheck.dll" \
  --out "$WORK/individual-results" --run-trusted
```

程序会在执行前核对原始 ZIP 和导入后每个文件的相对路径与 SHA-256。不同前置组合分别运行一遍只带前置的农场，随后逐个加入目标。每个样本都用原始副本启动游戏、过夜并用新进程重读。在输出目录的每个 profile 下保存独立结果，全部结束后写出总 report.json。因程序异常中断时，先检查 recovery.json 并核对原测试目录已恢复，再用 --only 和新输出目录重新测试未完成的样本。

- 记录 inputMatch 时检查原始存档、游戏、SMAPI、探针、版本、前置清单与程序集、进程启动记录、实际注册表。若会话报错、丢失或输入不同，保留观测结果且不作严格确认。
- confirmedDelta 要求同条件下出现目标效果。多项同组时要排除同组影响。只有输入对照只增加这一项时，isolatedDelta 才能为真。
- 每个游戏功能需要自己的检查场景。没有检查表达式时只考察基础运行和存档，不能用这些结果推算全部功能通过率。发布包、从源码构建的版本、真机、模拟器应分别统计。

## 指定故障点复核

沿用 simulator.py 的隔离存档和标准过夜流程。在私有 plan 中使用下列组名才会启用这些检查。每次运行仍需核对两个进程的注册表、真实版本、加载错误、内容补丁告警、保存与读回结果。配套包和目标样本应分开登记。新增配套或替换资源后保留两套摘要和两次结果。

| 组名 | 输入与判定 |
| --- | --- |
| trialfashion | 使用 `{"trialfashion":["PeacefulEnd.FashionSense","Fishbloc.GrianFashion"]}` 单独运行。两次都核实上衣和鞋子的非透明像素。首次通过 Fashion Sense API 换上 Fisherman 上衣和 MCC P23 - Shoes，经过至少两次 Rendered 回调和过夜分别核对穿搭 ID。新进程先读回两件穿搭，再在内存中恢复原搭配。测试副本保留过夜结果。 |
| travel 或该前缀加小写字母 | 在空戒指槽的标准测试农场中启用 UI Info Suite 2 2.3.7、Visible Fish 0.4.2 及必需依赖。渲染阶段打开背包，等候按钮出现，切换设置页。若启用 Wear More Rings 7.9.0，用默认六槽，点击第六槽戴上、取下再戴上磁力戒指，验证加成、过夜和重启读档。分别经小镇和山区两次进入星之酒馆（Saloon）和莱纳斯帐篷（Tent），检查地图渲染帧和实际生成的鱼群。若启用 SVE 1.15.11，再查秘密森林雕像的图块及贴图。 |
| travellong 或该前缀加小写字母 | 同样的农场和 Mod，建议预留至少 5 分钟。五轮共切图 72 次，进酒馆和帐篷各 10 次。将角色放在门旁，按当前地图触发门动作或碰撞传送，若入口失效则失败。首轮室内停留至少 152 帧，后续至少 48 帧。可按日志中 `warp` 至 `cache` 的毫秒时间戳对齐外部的进程内存采样。`heap` 是到站时托管堆的 MiB 数，`storedBytes` 是实际压缩存储及独立修改量，`sharedBytes` 是避免重复存储的字节数。 |
| traveldoor 或该前缀加小写字母 | 使用与 travellong 相同的入口，三轮共切图 44 次，两处各进出 6 次。室内首轮至少 152 帧，此后至少 100 帧，退回室外至少 62 帧。用 `warp`、`room land` 和 `room stay` 的时间戳区分进屋、出门和停留。回家过夜一次，可加 Custom Bush 和测试包复查过夜产出与重启采收。详见[进出房屋内存](../../docs/TESTING.md#sd-191-进出房屋内存)。 |
| travelday 或该前缀加小写字母 | 同一隔离农场内连续过夜 3 次，每天切图 16 次，分别经门口进入帐篷和酒馆各 2 次。记录 `edge` 事件的时间戳、托管堆和累计分配量，次日绘制至少 115 帧后复查旧地图绑定。可加 Custom Bush 1.5.2 与 CustomBushFixture，核对种植、过夜和新进程读档采收。 |
| traveldayserial | 在 travelday 基础上启用下方 SpaceCore 自定义物品测试。须同时满足两组场景的农场和 Mod 前提。 |
| bushverify 或该前缀加小写字母 | 单独导入本目录的 `CustomBushFixture`，计划选 `StarDuoQA.BushPack` 及 GMCM，使用 Custom Bush 1.5.2 与 Content Patcher。核对 12 个补丁，实种自定义树苗与原版茶苗，检查空花盆的预判和放置。次日及冷读检查自定义标记、产物，摇落后检查掉落和采收状态。仅用标准测试农场。 |
| loopverify | Better Pigs、Conversation Topic Utilities、Passable Farm Animals、Bundles Open Sooner。重启后查四处补丁调用，执行产出倍率、碰撞与对话辅助方法，临时完成一个收集包检查布告栏，随后恢复原值 |
| menuverify | Better Fish Ponds、Fish Pond Aquaponics、Bigger Storage、Hats On Animals、Pending Secret Notes、Prismatic Dinosaur、Tune Bobbers。分别检查菜单后置入口、60 格与 36 格的连续切换、帽子按钮、怪物名称和浮标系数 |
| gameverify | Elevator Bell Remover、Sounds Patcher、Garden Pot Options、AutoToolSelect、Item Every Second、MineOnDay1。包含短音效解码、切换种植选项、切换工具和一组实际掉落 |
| caskverify | 高级酒桶及配套。核对两种机器的输出规则和装入效果 |
| cartwet、cartdry | 两个独立组分别启用和停用 Tsunami。核对水面、到站列表和小镇站瓦片的交互属性 |
| jojaoriginal、jojasame | 作者发行包和相同版本资源补齐后的源码包分开运行。重启后加载 JPad 纹理并调用公开的购物菜单 API |
| littleverify | LittleNPCs 和专用测试对话包。在没有子女的测试农场副本中创建一名儿童，检查转换、两条约定的对话以及重启后状态。只有首次进程创建儿童 |
| centerverify | 挑战社区中心及作者的 Pure Vanilla 配套内容。用中文初始农场检查 31 份收集包的规则、可选字段与原有本地化名称，第一次至少有一项实际变化 |

检查结果写入该独立会话的 feature 记录。只在重新读档时运行的断言不计入需要两次命中的 checked 字段。入口和注册检查不能证明所有游戏效果或操作正确。适配件的适用范围见 [可选内容包适配](../../packaging/compat/README.md)。

### 读档和过夜的内存对照

在 `travelday` 和 `traveldoor` 中，`BeforeLoad` 是调用游戏读档前的时间点，`FirstHouse` 是进入可测状态后的第 60 个更新，`cache Farm` 是农场绘制后的检查点。分别对齐进程的物理占用采样，逐日比较 `edge steady` 前半秒的中位数。另记全程峰值。托管堆、累计分配、RSS 与物理占用各自统计，不能相加。

探针在 `SaveLoaded` 和每次过夜前以弱引用记录已加载地图。活动集合包括建筑内部和临时地点，只读取已加载的字段。`stillbound` 是曾记录、当前不再活动且仍被显示字典引用的地图数。`outside` 还包括未记录的其他地图，可能供 Mod 自行绘制，不能据此直接释放。两版使用相同的探针、Mod、配置和原始测试农场，新进程回读检验农场、日期、人物和物品。

### SpaceCore 存档的专项检查

用相同的独立测试农场分别跑 `serialsolo`（SpaceCore）、`serialpair`（SpaceCore 与 PyTK Lite）和 `savetogether`（完整组合）。每次使用新的测试目录。测试探针在两个进程都通过 SpaceCore 的公开 API 注册同一个自定义物品。先运行 `write` 加组名，等待过夜写盘，退出后再运行 `reload` 加组名。

两次都需要看到 `serializer custom=True building=True npc=True keg=True sidecar=True` 和对应阶段的 `ready finished`。同时核对加载状态和错误日志。此检查覆盖自定义物品类型、字段、数量、品质、已有建筑和阿比盖尔的附加数据、酿酒桶及其产物，不涵盖所有第三方自定义建筑和 NPC 类型。不得对日常农场运行。

### 温室、史莱姆屋与暴食戒指的独立对照

三组都使用单人初始农场的副本、同版 Content Patcher 和同一份观察模组。每组指定未使用过的会话名，先 `write`，再以新进程 `reload`。观察模组依赖下面的分组前缀。每对首轮与重启记录都要核对实际启用项、程序集、存档日期和具体检查结果。两个可选扩展的适用版本见 [适配说明](../../packaging/compat/README.md)。

| 分组前缀（对照 / 实验） | 实验组差异 | 预期 |
| --- | --- | --- |
| `cpbasegreen` / `cpserene` | 加入保留祝尼魔构造函数后置补丁的 Serene Greenhouse 前置和内容包 | 50×50 地图、出口与图块集生效。临时加入三个扩建进度标记并逐个校验地图变化，随后恢复。农舍保持默认颜色，温室里两个祝尼魔遵从模组色表。 |
| `cpbasehutch` / `cpslim` | 加入 Slim Hutch 和 SlimHutchFix | 实际建造与重载后校验占地、阻挡、入口、室内返回点和精灵范围。两组都应为 7×4。只把已建建筑的原画和透明补边作为外观变化的证据。 |
| `cpbasering` / `cpgrowring` | 两组都装空入口的原代码包及其 CP 物品包，实验组再加 GluttonyCompanion | 核对商店、正常进食回调、去重、装备加成与保存。仅对独立扩展评分，原代码包仍是资源验证。 |

进度标记检查不覆盖温室扩建任务流程。进食测试直接调游戏的开始和结束方法，商店测试调用菜单点击方法，两者都不覆盖物理触屏手势。

`trialfashion` 的 `fashion-textures` 和 `outfit-roundtrip` 都应在写档与冷启动阶段记录为 `hit`。比较不同版本时分开导入并使用独立结果目录。此项只验证贴图数据、穿搭选择和存档读取，镜子操作和画面层次仍须另外检查。

## 可选的 iOS 停顿对照

使用源码构建的 iOS 设备版、隔离农场和本目录观察模组。在已有的
`STARDUO_ISOLATED_DEVICE_TEST=mods-missing` 启动环境中再指定
`STARDUO_GC_TRACE=1`，写档、重启读档各用一个新进程和对应的测试令牌。
观察模组等角色可操作后预热 3 秒，记录 240 秒，随后再做原有功能和过夜测试。
每阶段为启动和存读档另留时间，短超时的启动脚本需要相应延长。
普通启动不注册回收回调。设备测试目录中导出的二进制文件保留在私有工作区。

```sh
python3 -B tests/gc_trace_summary.py "$TRACE_FILE" --slow-ms 33.33 --top 12
python3 -B tests/test_gc_trace_summary.py
```

分析前先核对帧数、时间覆盖、截断及序号缺口。6 到 9 的暂停和恢复区间已经包含
7 到 8 的完全暂停区间。0 和 5 仅用于标记收集代别，不能把并发回收全程算成暂停。
间隔来自相邻的 SMAPI Rendered 时间戳。回调各阶段为墙钟耗时，不能推导 GPU 时间。
测试记录缺失、截断或未覆盖老年代回收时，不能据此断言没有暂停。

### 空闲地点的变动检测回归

用独立 iOS 测试存档运行 `writewatchverify`，再以同一存档运行 `reloadwatchverify`。第二次启动时应记录 `Location watchers passed`。探针在未注册的临时房间内检查增删、箱内堆叠原地变化、掉落物和连续两次空快照。这个房间不会写入存档。

### 332 室内地图、家具、事件及对话回归

先用 README 的正式入口生成支持游戏适配器 4 的本地应用。编译这里的 Probe，在隔离目录放入一份未升级农舍的单人测试档和[本轮对应版本](../../docs/MODS-332.md)的 8 项及其前置、冲突对象。不要引用玩家的正式存档目录。由现有测试宿主运行 `writepackcompat`，保存并停进程后再用相同目录运行 `reloadpackcompat`。重复整组测试要新建隔离目录。测试角色应在农舍中，可以移动，背包至少留一格。

核对 8 个目标都出现在注册记录中。预期有 9 个独立的 `feature … hit`，其中 BETAS 的商店与击杀各一次。缺少目标没有检查结果，不能算通过。应同时核对 SMAPI 报错、`Saving`、`Saved`、新一天及重读后的日期、角色和物品标记。商店检查覆盖三个构造入口的挂钩和一次真实建店。音效仅核对四个资源路径，地图仅核对第一阶段尺寸、图块表和出口。长时间转场、肉眼验图和声音听测需要单独进行。
