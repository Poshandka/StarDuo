# StarDuo 打包助手 · Mac

双击 `StarDuo Builder.app`，将 Steam 游戏目录拖到窗口中，或点击「选择」。在 Steam 里打开《星露谷物语》的「属性 → 已安装文件 → 浏览」即可找到目录。也可以选游戏的 .app 或 Contents。看到「已验证」后确认保存位置，点击「生成完整 IPA」。成功后点「在访达中显示」。

- **完整 IPA** 包含本机游戏资源，适合首次安装，需另行签名。
- **Mac 桌面版** 输出 ZIP，将整个文件解压后打开 Stardew.app。

支持 macOS Steam 1.6.15.24356。Mac 需本机安装原生 Python 3.12 或以上版本与匹配的 Xcode、iPhoneOS SDK。详见[构建指南](../../docs/BUILD.zh-CN.md)。助手会检查 Homebrew、/usr/local/bin 和 Python.org 的常用安装位置。首次运行需要下载公开依赖。游戏和生成的安装包都留在本机。

默认保存在下载目录。重复生成时自动编号。缓存默认放在用户资源库的 Caches/StarDuoBuilder。点击「构建缓存」可选择外接盘上的文件夹，助手会在其中建立 StarDuoBuilder 子目录。请把保存位置和缓存设在游戏目录以外。首次构建建议预留至少 15 GB 空间。完成后记住游戏、保存和缓存目录。构建记录可能带有本机路径，请勿直接公开。

## 维护者

在已审查的 Git 工作区执行以下命令，输出位置必须尚不存在。

```sh
python3 scripts/build_mac_builder.py "/path/to/StarDuo Builder.app"
python3 -IB tests/test_builder_gui.py
```

构建脚本将 Git 已跟踪的源码按工作区内容写入 Source.zip，新增的打包依赖需先纳入版本控制。助手每次解包到独立工作区，复用 starduo.py 执行校验和构建。打包助手本身使用本地临时签名，未做开发者 ID 公证。发布前请检查源码归档、许可证、双架构可执行文件与签名。
