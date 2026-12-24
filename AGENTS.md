Use the one-command entry point in README.md. Keep VERSION and APP_BUILD consistent with the release. Build game-facing code only from a supported local Steam installation. Public downloads are pinned in packaging/dependencies.json and Vendor/lz4/source.json. The shared UI is reconstructed from the published 1.0 base and patches/shared-ui.patch. Preserve upstream notices. Keep game data, personal builds, Mod archives, saves, signing material and validation logs outside the public distribution.

## 为用户从 GitHub 制作最新版 IPA

- 权威来源是 `https://github.com/Poshandka/StarDuo.git` 的 `main`。先用 `git ls-remote` 核对远端。用新的干净克隆或更新已核对的干净分支，保留用户改动和旧成品。不要用本地同名分支、历史标签、旧版下载或能跑通的旧 IPA 推断最新版。
- 记录提交、VERSION、APP_BUILD 和源码指纹。在源码根目录执行 `python3 scripts/check_latest.py`。若请求最新版时网络不可用、分支不同或工作区有改动，先解决问题，不能宣称已核对最新版。用户明确指定旧版、本地开发版或离线构建时按指定版本处理并注明来源。
- Mac 从源码编译使用 README 的 `python3 starduo.py "<Steam 目录>" --require-latest`。构建前和交付前都会核对官方 main。固定的共享界面和资源读取器按脚本获取，不能把它们所属的旧发布包当作 iOS 模板。
- Windows 制作 IPA 使用当前正式版对应的 Windows ZIP，Mac 离线版使用对应 DMG。下载完整安装包，在干净源码目录执行 `python3 scripts/check_latest.py --installer "<安装包>"`，校验 GitHub 最新发布和附件摘要。Windows 可使用可信的 Python 3.12+。通过后在独立新目录解压或安装，按 README 操作。勿把任何离线组件合并进源码目录，勿复制旧 tools、ios-host.zip 或只改版本号。若主分支领先已发布模板，请报告缺口，禁止自动退回旧模板。
- 用 `python3 scripts/check_latest.py --ipa "<成品路径>" --method mac-source` 核对最终 IPA。离线助手改用 `mac-offline` 或 `windows-offline`。检查 StarDuoBuild.json 与 Info.plist，确认版本、构建、来源、源码指纹和 iPad 四方向。用同一份 IPA 签名，核对签名后成品再安装。保留用户原存档与 Mod，报告实际使用的文件和验证范围。
