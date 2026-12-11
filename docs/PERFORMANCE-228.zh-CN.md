# Build 228 副屏与发热 A/B 测试

用同一台 iPad、同一份存档副本和相同的 Content Patcher、DynamicShader、SDV-Radiance 版本与配置。固定画质、缩放、亮度、刷新率设置、声音输出、充电状态和环境温度。每轮从接近的电量、相同的系统热状态开始。记录开始和结束的电量，保留本机的原始 JSONL。性能记录和存档均属于私人文件。

## 构建与设置

| 组别 | 构建与开关 | 用途 |
| --- | --- | --- |
| A | 2.2.5（构建 223）或本机留存的优化前构建和原设置 | 原始体验基线，使用原记录格式 |
| B | 当前源码，`--aot-profile game`，绘制上限 60，菜单降帧开，副屏异步回读关 | 2.2.6 默认值 |
| C | 与 B 相同的源码，`--aot-profile bcl`，开启「副屏异步回读」 | BCL 预编译与异步读回的组合 |
| B40、B30 | 分别在同一份 B 安装中将「绘制帧率上限」设为 40、30 | 比较均匀度、发热和电量 |

按 README 的 Mac 构建命令指定自己的 Steam 目录。需要私下留存完整构建报告时，可加 `--build-report "/你的输出目录/B-verification.json"`。构建报告包含本机路径。可以在 App 的游戏设置里切换绘制上限、菜单降帧和副屏异步回读。载入存档后设置最长约两秒采样一次。AOT 档位由生成 IPA 的命令决定。记录文件头的 `runtimeStrategy`、`aotProfile` 和 `corlibProbeMs` 可用于核对。探针运行固定工作量，各档耗时可不同。

B 和 C 都显示 2.2.6（228）。A 若使用 2.2.5，须注明两版还包含其他改动，比较单项开关时请使用同一份源码。用文件名或 SHA-256 核对安装包。每轮先退回设备主屏幕，等当前进度保存，再沿用现有签名原位更新，保留 App 文稿和 Mod。在启动页的性能设置启用记录，进入游戏后开始采样。每轮结束后，在 iPad「文件」→「我的 iPad」→ Stardew → performance 中找到本轮的 `StarDuo-*.jsonl`，复制出来并按 A、B、C、B40、B30 命名。

## 每轮路线

1. 将 iPad 竖放并打开本地副屏。记下开始时间、电量、系统版本、三个 Mod 的版本、画质和缩放。保持前台，按相同的顺序进入场景。
2. 小镇走 10 分钟，矿井走 10 分钟。沿相同路线移动、使用同一工具。记录开始与结束的时间点和电量，单列这 20 分钟。
3. 钓鱼 5 次，检查方向、颜色、边缘和触控。快速切换工具 1 分钟，检查选中格与实际使用的工具一致。
4. 合成页和日历各开关 3 次。检查长中文标签、换行、地图自己与村民的小头像。日历打开后立刻切去地图，再返回。留意旧图覆盖新页面、空白持续、倒置、截边。
5. 打开背包、箱子、商店和 NPC 对话。菜单持续 250 毫秒后看请求帧率，关闭时看恢复。再打开钓鱼小游戏、聚焦文本输入框，各自检查显示节奏。B40 在支持相应节奏的 120 Hz 屏上请求 40，其余屏幕请求 30。B30 与 B40 都需核对游戏时钟、移动距离、工具蓄力和钓鱼操作。
6. 保存这次记录。正式对照结束后可另做一次退后台再返回，确认原始记录保留该窗口，汇总会剔除前台不足的窗口。

## 读结果

```sh
python3 scripts/summarize_performance.py "/你的记录/A.jsonl" "/你的记录/B.jsonl" "/你的记录/C.jsonl"
```

| 指标 | 解释 |
| --- | --- |
| 实绘 FPS、P95、长帧 | 对已经递交的游戏帧计时。合并有效窗口的间隔直方图后取 P95，精度为 0.1 ms，读数为桶上界。长帧分别按超过 33.33、50、100 ms 原始计数。记录还保留只有回调、没有绘制的次数。 |
| 前台与缺样 | 同时保留回调中的前台活跃比例和 UIKit 生命周期计时。任一占比低于 95% 的窗口从汇总剔除。检查 `coalescedWindows`、`timelineOverwritten` 和 `intervalOverflow`，缺口影响结论。 |
| 热状态与电量 | 比较首次采到 Fair、Serious 的秒数与 20 分钟耗电百分比。热状态是系统等级。达到保护上限的区段单列。 |
| 游戏主线程与图像 | `syncReadback` 是同步纹理及后备缓冲读取的次数和 CPU 墙钟毫秒。性能验证首次进行方向自检会产生一次同步读取。PBO 发起与完成拷贝分别查看 `ReadbackIssue`、`ReadbackReady`。这些记录不测 GPU 执行时间。 |
| 纹理上传与 GC | `textureUploads.top5` 按成功上传的字节数排名，同时给出次数。调用方是直接调用 SetData 的程序集。GC 三项是各代收集次数的增量。 |
| 操作之后的十帧 | `afterTenDraws` 给出切工具、切对话、生成钓鱼图和文字后的最长显示间隔与错过的目标刷新次数。跨记录窗口继续追踪。重叠事件各自计数，不能相加作全局丢帧数。 |
| 限帧原因 | `userCapCallbacks`、`menuCapCallbacks` 记录决策回调数。结合实际请求、实绘 FPS 和热状态判断。显式限帧期间，自动世界分辨率保持当前档。 |

原始 A 缺少新版的前台比例、完整同步读回计数、GC 分代增量和逐次纹理上传归属。脚本保留 A 的原始窗口，缺失项标为「未采集」。C 同时改变了两个变量。要单测异步回读，可在同一份 B 上关闭菜单降帧，只切换异步开关。要单测 AOT，在 B、C 上使用相同的异步设置。

## 深度与状态文件的独立试验

额外的默认帧缓冲丢弃由布尔型 NSUserDefaults 键 `StarDuo.GLDiscardDepthStencil` 控制。`StarDuo.GLNoDepth` 会请求实际深度和模板都为零的 EGL 配置，平台没有该配置时会记录原因并使用原配置。两项均默认关闭，重启 App 后生效。先只启用一项，在房屋、雨天反射、矿井和菜单检查画面。开启性能记录后，`DefaultDepth` 与控制台会报告首个在默认目标上使用深度或模板的状态及调用程序集。一条命中只说明当次渲染用到了该状态。

固定的 ANGLE Metal 后端在通常的窗口呈现路径上已有深度和模板丢弃逻辑。执行条件包括默认目标、非保留缓冲和已开始的对应渲染通道。显式丢弃能否再减少存储带宽或耗电，需要在相同画质下对照。[窗口呈现](https://github.com/google/angle/blob/a92df08c59a24384c6e924e8da832be2bb3d97e3/src/libANGLE/renderer/metal/SurfaceMtl.mm#L668-L683)、[呈现时的帧缓冲处理](https://github.com/google/angle/blob/a92df08c59a24384c6e924e8da832be2bb3d97e3/src/libANGLE/renderer/metal/ContextMtl.mm#L1844-L1853)、[帧末丢弃](https://github.com/google/angle/blob/a92df08c59a24384c6e924e8da832be2bb3d97e3/src/libANGLE/renderer/metal/FrameBufferMtl.mm#L1045-L1062)、[Metal store action](https://github.com/google/angle/blob/a92df08c59a24384c6e924e8da832be2bb3d97e3/src/libANGLE/renderer/metal/FrameBufferMtl.mm#L1547-L1564)。

`StarDuo.CompactStatus` 为独立的布尔试验开关，也可用环境变量 `STARDUO_COMPACT_STATUS=1`。开启后例行绘制状态约十秒记录一次，采用紧凑 JSON。启动阶段和失败仍走原有的即时写入路径。默认使用原有周期，便于与 A 对照。
