# StarDuo 版本冻结与发布清单

[开发手册](../CONTRIBUTING.md) · [回归](TESTING.md) · [正式构建入口](BUILD.zh-CN.md) · [Windows 指南](WINDOWS.zh-CN.md)

## 选定版本

- [ ] 记录计划范围、风险、阻断项、回退点和允许发布的平台。核对 GitHub `main` 及上一个正式标签。正在开发时只比本地记录，不假定已与远端同步。
- [ ] 在 `release/X.Y.Z` 冻结已核对的提交。检查 `VERSION`、`APP_BUILD`、中英文首页、两端指南、包内 README、`RELEASES/X.Y.Z.md`。旧版说明和历史摘要保持原样。运行 `python3 tools/workflow.py check`。
- [ ] 审阅前一正式版以来每个提交的内容和作者信息，防止敏感内容进入历史。只选定明确文件。应用构建依赖变更后重新出包。
- [ ] 运行 `python3 tools/workflow.py check` 时自动核对署名、网站、按钮绑定和图标。改名、换网址或换图需要同步检查四个界面和 `scripts/author_links.py` 的核准值。设置页和首页共用包内的 `Author` 图标。Windows 小尺寸图标也单独校验。
- [ ] 暂存时检查挂载的 Mac 应用和 Windows ZIP。独立版验收及归档检查 IPA。链接检查离线执行，发版前还需从各界面点开 GitHub 和小红书，确认最终落地页，取消或从浏览器返回后界面仍可用。

## 两端构建与验收

- [ ] 用自己的受支持 Steam 游戏和干净工作树执行 README 正式入口。私有构建输入、日志、证书、用户文件、缓存和输出均在仓库外。记录编译档、工具链、Git 提交与源码指纹。
- [ ] Windows 统一 x64 包需含图形助手及常规和兼容入口。核对素材诊断、工具图标、包内版本和模板。Mac 复用同一来源的宿主，检查通用架构、应用签名、离线组件和 DMG。两端分别记录生成的 IPA 与验证平台。
- [ ] 完成 [分层回归](TESTING.md)，对新增风险补专项。检查实际包内是否混入游戏、Mod、签名、日志、私有文件或绝对路径。助手暂存目录只放核验过的两个助手。源代码由版本标签提供。
- [ ] 用现有脚本暂存到仓库外新路径，人工复查两项 SHA-256。仅提交 `RELEASES/X.Y.Z.json` 新记录。公开助手中记录的构建提交可早于校验记录提交，此时源码指纹必须相同。任何涉及打包文档、模板或游戏逻辑的后续改动都要重新核对成品。

```sh
v=$(cat VERSION)
python3 scripts/stage_builder_release.py "$mac" "$windows" "$out/assets" --pins "$out/$v.json"
```

## 独立版附件

另行导出未签名的设备下载版，检查应用标识、构建指纹、运行文件清单和游戏数据排除项。去掉本地生成的百科、Mod 包和图标目录 `Assets.car`，保留 SMAPI 运行时、四个主屏幕 PNG 和两个设备的图标声明。不得上传完整游戏 IPA、个人安装包或签名文件。

**统一桌面图标**　独立版沿用 Mac、Windows 打包助手成品的星空标题，勿再替换成宝箱。两端使用相同的图标输入，发布前核实素材的使用权限。将两份本地验收 IPA 的路径赋给 `macIPA` 和 `windowsIPA`，将去除私有数据的未签名独立包路径赋给 `client`。三个文件应来自同一版本、构建号和源码指纹。在写入新附件摘要前执行以下操作。

```sh
standalone="$out/assets/StarDuo-$v-Standalone.ipa"
python3 tools/workflow.py sync-icons "$client" --mac-ipa "$macIPA" --windows-ipa "$windowsIPA" --out "$standalone"
python3 tools/workflow.py sync-icons "$standalone" --mac-ipa "$macIPA" --windows-ipa "$windowsIPA"
```

第一条只向新文件写入四张图，逐项复核其余内容。第二条只检查。两端图标不同、缺尺寸或旧图集仍在时会停止。两个助手生成的 IPA 留在本地。2.5.0 及以前已发布的附件和校验值保持不变，对历史原件生成的换图副本仅供本地使用。

保留已发布的标签和助手原始校验记录。在 `RELEASES/standalone/X.Y.Z.json` 单独锁定独立附件名称、字节数、SHA-256 和同一构建标识。签名前执行 `python3 tools/workflow.py standalone "<下载的独立版 IPA>"`。检查只接受与记录相同且标记为 `on-device` 的原始文件。有独立记录时，归档用的附件目录应当包含两个助手和已核对的独立客户端。

## 私有归档

完成校验记录提交后，在干净工作树执行以下命令。`out` 指向本轮外部目录，`ipa` 是用于验收的本地文件，按实际入口选择 `mac-offline`、`mac-source` 或 `windows-offline`。

```sh
python3 tools/workflow.py check
python3 tools/regress.py --with-local-inputs --out "$out/core"
python3 tools/workflow.py archive --report "$out/core/summary.json" \
  --assets "$out/assets" --ipa "$ipa" --method mac-offline \
  --mac-ipa "$macIPA" --windows-ipa "$windowsIPA" --out "$out/archive"
```

开发归档可只传 `--report` 和 `--out`。脚本检查干净状态、历史版本次序、报告提交、测试完整性和日志摘要。指定 `--assets` 会拒绝多余附件、错误 SHA-256、缺少私有输入验证或跳过测试。`--ipa` 与 `--method` 配对，记录摘要，IPA 留在原处。归档含所选提交的源码 ZIP 和 `manifest.json`，归档本身不上传。回归日志、真机记录和成品私下按同一版本保留。脚本不能验证人工体验和设备测试结论。

## 公开及回退

- [ ] 仅在用户明确要求发布时，把已验收的正式提交快进到官方 `main` 并附不可变 `vX.Y.Z` 标签。推送前再核对分支和目标，禁止强推。发布说明列出变更、支持系统、打包方式、升级备份、限制和核验入口。
- [ ] 发布两个助手 `StarDuo-X.Y.Z-Mac-Universal.dmg` 与 `StarDuo-X.Y.Z-Windows-x64.zip`。另经确认发布的独立客户端只能是 `StarDuo-X.Y.Z-Standalone.ipa`。检查正式版可见、最新标签、下载文件数、大小和摘要。从新克隆用 `python3 scripts/check_latest.py --installer "<下载件>"` 分别检查，按实际入口复查私有 IPA。保存回执。网盘同步需要独立指示。
- [ ] 将正式版提交同步回本地 `develop`。更新 [变更记录](../CHANGELOG.md) 和 [任务表](../BACKLOG.md)。本地开发工具和未批准的任务分支不跟随发布。
- [ ] 出现问题时保留故障样本与旧成品，核对用户数据备份。不要移标签、静默换包或以卸载应用的方式回退。用上一可用版本和存档副本验证，再发布新的修复版本。
