# 从本地回归到设备验收

在仓库根目录运行。请先将 `out` 设为源码目录外、可写且有空间的私有目录。每次检查使用一个**新子目录**。在有挂载要求的电脑上先核实磁盘。使用 Python 3.12+，Mac 上需要命令行开发工具。完整离线检查还需要 .NET 10、已缓存的 NuGet 包和对应 targeting packs。优先复用 [构建环境](BUILD.zh-CN.md)，可显式指定 `--dotnet` 和环境变量 `NUGET_PACKAGES`。缺少依赖会保留失败日志。

```sh
python3 tools/regress.py --out "$out/core"
```

默认串行执行 Python 自动发现以及 DesktopModChecks、ModRecoveryChecks、HostedModPathChecks、FrameBudgetChecks、WindowsContentChecks。帧率场景逐一从新进程运行。只跑 Python 时加 `--suite quick`。输出 `summary.json` 和逐项日志，失败返回非零。摘要含版本、构建、源码指纹、提交、每项耗时、跳过原因对应的测试名和日志摘要。未提交工作可试跑，但没有可归档的干净提交。

## 每轮运行哪些检查

| 层级 | 适用范围 | 通过要求 |
| --- | --- | --- |
| L1 | 每个变更 | 确认分支、版本和改动范围。执行 `git diff --check`、Python 快检。提交后执行 `python3 tools/workflow.py check` |
| L2 | 集成前 | 完整 core 和本改动的失败复现用例。记录跳过的测试，补测对应路径 |
| L3 | 游戏、Mod、打包或发布 | 用受支持的本地 Steam 输入，验证真实补丁和模板、两端打包结构与生成的 IPA。按变更补地图、事件、图像等专项。用隔离副本验证导入、读档、过夜和恢复 |
| L4 | 用户可感知变化 | 对应真机实际入口，覆盖输入、转场、前后台、存档和 Mod。性能结论需要 [固定路线](PERFORMANCE.md)；平台未覆盖时列出缺口 |

### 含私有样本的复测

默认隔离 `STARDUO_*` 变量。未带私有输入时会跳过 Steam 图标和 PortableBuilder 后端用例，幼猪贴图仅测合成数据。正式助手归档需用 `--with-local-inputs`，此模式要求以下五项均存在。只在本机设置。

| 环境变量 | 输入 |
| --- | --- |
| `STARDUO_ICON_NODE` | 当前固定 Node 的可执行文件 |
| `STARDUO_ICON_XNB` | 由正式入口校验并解压的 XNB 读取器目录，含 dist |
| `STARDUO_ICON_CONTENT` | 本机受支持的 Steam Content |
| `STARDUO_TEST_BUILDER` | 本次源码编译的 PortableBuilder 输出 StarDuo.Builder.dll |
| `STARDUO_EMS_CP_DIR` | 未改动的 Em’s Farm Animals 1.4 内容包根目录，含 data/pig.json |

```sh
python3 tools/regress.py --with-local-inputs --out "$out/full"
```

[图像专项](../tests/ImageOverlayChecks/README.md)用真实程序集和内存像素对照，GPU 仍需真机验证。[Mod 矩阵](../tests/ModCompatibilityMatrix/README.md)另跑。上表的 core 不会启动游戏、自动安装、修改设备或发布。

## SD-101 启动语言与大型扩展包

1. 使用同一存档的隔离副本。从启动页实际点选语言，不传语言环境变量。先关闭 Mod 检查中英文标题和读档。再用只带观察器的副本记录原版对话。
2. 在另一副本启用 SVE 1.15.11、里奇赛德 2.5.17 和对应前置。核对实际装载清单。在标题页、可移动时、小镇和返回农舍后分别记录游戏和 SMAPI 语言。退出并重开，不重新选语言，再从英文切回中文。启动器和副屏本身的界面语言单独记录。
3. 分别测试有中文文件、缺中文文件和手动导入同版补译。记录各组件加载的译文键和缺失数。抽查原版 Abigail、SVE 的 Sophia 及里奇赛德的 Alissa、Shiro 的首句对话。按语言包原文比对游戏实际读出的对话，缺译时游戏语言应保持中文，缺少译文的字段应回退到默认文本。
4. 用文件摘要和库状态核对旧文件、启用状态及用户自定义译文。检查重复导入、自动扫描、入口不符、版本或默认文本不同的情况。运行 core 中的 ModRecoveryChecks。真机还要用系统「文件」导入、点选存档、与人物对话并测试后台恢复。模拟器探针仅证明读到的内容，无法检查所有对话的断行和显示。

## 292 的针对性回归

- 在启动器分别点选中、英文，跨标题、读档、进出房间、重新启动，记录游戏与剧情文本。另测缺翻译包。
- 同一地图逐格对照翻转、动画、独立瓦片和稠密地图；同一日程对照节点、同级顺序、路径和回调。检查实际调用次数，同时测有无第三方补丁的回退。
- 验证幼猪原包、已有不同大小写目标、已修改源图和 JSON、旧安装恢复。不能覆盖自定义资源。
- 同一组合重复启动，分开记录启动到首帧、读档、世界初始化和角色可移动时间。读档加速不能推断游戏中不会卡顿。
