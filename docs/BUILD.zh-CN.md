# StarDuo 构建与安装

[中文首页](../README.md) · [English source guide](../PUBLIC-SOURCE.md)

## 版本和准备

StarDuo **1.0** 对应应用构建 **1.6.44**，游戏内容来自 Switch **1.6.15.13**（`v1310720`，基础 Title ID `0100E65002BB8000`）。游戏内容、密钥和构建输出放在源码目录之外。适配器依赖这个游戏构建的内存结构。

在 Apple Silicon Mac 上准备 Xcode（验证使用 27.2）、XcodeGen、Python 3.14、.NET SDK 10、Zstandard、SPIRV-Cross，以及 Node.js 22 或更新版本。Python 构建依赖为 `lz4 capstone fonttools`；可在源码目录外创建虚拟环境。按 [Xcode 的组件设置](https://developer.apple.com/documentation/xcode/downloading-and-installing-additional-xcode-components)安装 Metal 工具链，确认 Xcode 已选中。iOS 工程面向 iPhone 和 iPad，最低目标为 iOS 26；本次 Mac 宿主编译使用 Apple M1 指令基线和 macOS 27.0 部署目标。

```sh
python3 -m venv /external/starduo-venv
source /external/starduo-venv/bin/activate
python3 -m pip install lz4 capstone fonttools==4.67.0
```

## 提取与本地百科

在源码根目录运行。将 `/external/game-packages` 换成包含自己游戏基础包和对应更新的目录，密钥文件也用自己的。第一步提取资源、重写游戏模块并准备 Mac 着色器；生成物在游戏目录下。若 .NET 主机找不到运行时，将 `DOTNET_ROOT` 设为本机 .NET 安装根目录。

```sh
python3 scripts/build_ipa_from_nsp.py /external/game-packages \
  -k /external/keys/prod.keys --package v1310720 --platform mac \
  --keep-extracted --language zh-Hans

git clone https://github.com/lybell-art/xnb-js.git /external/xnb-js
git -C /external/xnb-js checkout 2e533abf07934de4ef5c75c19b8a0e6a3dc5abf9
node scripts/build_stardew_wiki.mjs \
  /external/game-packages/0100E65002BB8000_build/extract/v1310720/RomFS/Content \
  /external/xnb-js /external/stardew-wiki.json
```

生成器读取固定版本 xnb-js 中已有的 `dist` 模块。百科资料来自你的游戏目录，游戏中的物品、配方和任务互相关联；动态、随机或未解析的条件会影响覆盖。首次本地生成以后，百科在应用内可离线查看，无须导入。公开源码没有生成结果。

## iPhone、iPad 和 Duo

先用生成好的目录构建通用未签名 iOS IPA，再拆成 Resources 和 Update。在上一节的同一虚拟环境下执行：

```sh
DM_APP_VERSION=1.6.15 DM_STARDEW_WIKI=/external/stardew-wiki.json \
python3 scripts/build_ipa_from_nsp.py /external/game-packages \
  -k /external/keys/prod.keys --package v1310720 --platform ios \
  --keep-extracted --language zh-Hans --gpu none --no-show-fps \
  --app-name StarDuo --bundle-id org.nxnative.stardew.duo \
  -o /external/StarDuo-Full.ipa

python3 scripts/split_stardew_ipa.py /external/StarDuo-Full.ipa \
  --output /external/StarDuo-Packages
```

分包工具将应用构建号设为 `APP_BUILD` 中的 1.6.44。Resources 包包含程序和资源初始化器，Update 包包含程序和百科，复用同一资源描述。首次安装 Resources，打开并完成初始化；之后覆盖安装匹配的 Update。保持相同的侧载签名身份和应用标识，先备份存档。薄更新不能初始化新安装。更换游戏或着色器版本时重新生成对应的 Resources。

设备 IPA 与模拟器产物不可互换。上面的命令构建设备 IPA；公开包不附模拟器游戏应用。模拟器编译和游戏回归的验证范围见[源码说明](../PUBLIC-SOURCE.md#validation)。

## Mac 与局域网

```sh
MACOSX_DEPLOYMENT_TARGET=27.0 \
python3 scripts/build_ipa_from_nsp.py /external/game-packages \
  -k /external/keys/prod.keys --package v1310720 --platform mac-app \
  --keep-extracted --language zh-Hans --gpu none --app-name StarDuo \
  --env-file packaging/lan.env -o /external/StarDuo.app
```

Mac 命令通过 `packaging/lan.env` 开启局域网。iOS 也需要在打包命令中加上 `--env-file packaging/lan.env` 并允许系统的本地网络权限。双方使用相同的游戏构建和兼容的 StarDuo 版本，从原游戏标题菜单选「合作 → 本地联机」。已有单人存档需要有空的小屋才可作为房主打开；Mac 使用原生宿主，iOS 副屏界面不在 Mac 启动器中。断线或锁屏后从本地联机菜单重新加入；房主重新开房时以最后成功保存的进度为准。

局域网已在本机 Mac 和 iOS 模拟器完成双向开房与加入。实体设备 Wi-Fi、长期会话与锁屏恢复仍需实测；官方 PC、Mac、移动版及实体 Switch 的联机不在兼容范围内。

## 无游戏资源的开发检查

在 Apple Silicon Mac 上可以直接编译宿主和无签名的合成 iOS 应用：

```sh
make -C dm/host GAME=0100E65002BB8000 dmhost
GAME=0100E65002BB8000 python3 dm/ios/tools/build_smoke.py --output /external/starduo-smoke
python3 -m unittest dm.tools.tests.test_docs dm.ios.tests.test_companion
```

[开发文档](development.md)有宿主和图形回归方法。反馈问题时附项目版本、应用构建、系统和复现步骤；先移除日志中的个人路径、设备标识和网络地址。
