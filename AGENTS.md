Use the one-command entry point in README.md. Keep VERSION and APP_BUILD consistent with the release. Build game-facing code only from a supported local Steam installation. Public downloads are pinned in packaging/dependencies.json and Vendor/lz4/source.json. The shared UI is reconstructed from the published 1.0 base and patches/shared-ui.patch. Preserve upstream notices. Keep game data, personal builds, Mod archives, saves, signing material and validation logs outside the public distribution.

## StarDuo 版本管理（所有会话必须遵守）

StarDuo 的版本号（`VERSION`）和构建号（`APP_BUILD`）由用户指定的主会话统一决定。此规则适用于所有分支、工作区和并行会话，涵盖独立版、打包助手和本地测试包。

- 主会话未明确分配前，保持两个文件不变，任何会话不得自行定号、预留、递增或回退。开发和测试可继续，用任务编号和提交区分测试结果。
- 仅按主会话明确分配的编号和适用范围执行。已有测试包、分支中的编号、版本递增规则和构建工具提示都不能代替主会话的决定。

## 为用户从 GitHub 制作最新版 IPA

- 权威来源是 `https://github.com/Poshandka/StarDuo.git` 的 `main`。先用 `git ls-remote` 核对远端。用新的干净克隆或更新已核对的干净分支，保留用户改动和旧成品。不要用本地同名分支、历史标签、旧版下载或能跑通的旧 IPA 推断最新版。
- 记录提交、VERSION、APP_BUILD 和源码指纹。在源码根目录执行 `python3 scripts/check_latest.py`。若请求最新版时网络不可用、分支不同或工作区有改动，先解决问题，不能宣称已核对最新版。用户明确指定旧版、本地开发版或离线构建时按指定版本处理并注明来源。
- Mac 从源码编译使用 README 的 `python3 starduo.py "<Steam 目录>" --require-latest`。构建前和交付前都会核对官方 main。固定的共享界面和资源读取器按脚本获取，不能把它们所属的旧发布包当作 iOS 模板。
- Windows 制作 IPA 使用当前正式版对应的 Windows ZIP，Mac 离线版使用对应 DMG。下载完整安装包，在干净源码目录执行 `python3 scripts/check_latest.py --installer "<安装包>"`，校验 GitHub 最新发布和附件摘要。Windows 可使用可信的 Python 3.12+。通过后在独立新目录解压或安装，按 README 操作。勿把任何离线组件合并进源码目录，勿复制旧 tools、ios-host.zip 或只改版本号。若主分支领先已发布模板，请报告缺口，禁止自动退回旧模板。
- 用 `python3 scripts/check_latest.py --ipa "<成品路径>" --method mac-source` 核对最终 IPA。离线助手改用 `mac-offline` 或 `windows-offline`。检查 StarDuoBuild.json 与 Info.plist，确认版本、构建、来源、源码指纹和 iPad 四方向。用同一份 IPA 签名，核对签名后成品再安装。保留用户原存档与 Mod，报告实际使用的文件和验证范围。

## 本地开发、验证与版本管理

- 先读 [开发手册](CONTRIBUTING.md)、[任务表](BACKLOG.md) 和 [已知问题](KNOWN_ISSUES.md)。运行 `python3 tools/workflow.py status`，核对真实工作区、提交、版本与未提交文件。优先保留用户工作，已有独立工程继续使用原位置。
- 先把需求写成有复现条件和验收目标的任务，关联编号。每个任务一个短分支和独立提交。`develop` 做集成，`main` 保留正式基线。除非用户明确要求，本地工作不推送、不改网盘、不安装到设备。
- 按 [分层回归](docs/TESTING.md) 从源码外的新输出目录运行 `python3 tools/regress.py --out "$out"`。说明通过、跳过和未测范围。回归、私有输入和证据不随源码上传。
- 新的可交付应用由主会话统一分配递增的构建号。正式冻结、附件、来源、回退和归档遵循 [发布清单](docs/RELEASE.md)。本地检查不能替代最新版在线核验。
