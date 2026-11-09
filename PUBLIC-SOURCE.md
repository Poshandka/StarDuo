# StarDuo public source

[中文首页](README.md) · [中文构建与安装](docs/BUILD.zh-CN.md) · [English README](README.en.md)

## Scope

StarDuo 1.0 targets the Switch update 1.6.15.13 (`v1310720`, base title ID
`0100E65002BB8000`), with iOS app build 1.6.44. It extends
[nxnative at b7a5cd4](https://github.com/seedds/nxnative/tree/b7a5cd43453722d448e07407d88a9c05ed294492)
with the [Stardew adapter](dm/games/0100E65002BB8000/README.md). Only this game
profile is installed. Published shared Eden code and small regression fixtures
remain for the host and tool tests. The portrait layout takes inspiration from
[SV3DS](https://github.com/gonzalo-araoz/SV3DS-releases) without incorporating its software.

## Build on Apple Silicon

Use Xcode and the Metal toolchain, XcodeGen, Python 3.14 with `lz4`, `capstone` and
`fonttools`, .NET SDK 10, Zstandard, SPIRV-Cross and Node.js 22 or newer. Use your
own matching Switch base game, update and keys. This build was verified with
Xcode 27.2. The iOS project targets iOS 26 or later; the reviewed Mac host was
compiled with an Apple M1 baseline and a macOS 27.0 deployment target.

```sh
python3 scripts/build_ipa_from_nsp.py /external/game-packages \
  -k /external/keys/prod.keys --package v1310720 --platform mac \
  --keep-extracted --language zh-Hans
git clone https://github.com/lybell-art/xnb-js.git /external/xnb-js
git -C /external/xnb-js checkout 2e533abf07934de4ef5c75c19b8a0e6a3dc5abf9
node scripts/build_stardew_wiki.mjs \
  /external/game-packages/0100E65002BB8000_build/extract/v1310720/RomFS/Content \
  /external/xnb-js /external/stardew-wiki.json
DM_APP_VERSION=1.6.15 DM_STARDEW_WIKI=/external/stardew-wiki.json \
python3 scripts/build_ipa_from_nsp.py /external/game-packages \
  -k /external/keys/prod.keys --package v1310720 --platform ios \
  --keep-extracted --language zh-Hans --gpu none --no-show-fps \
  --app-name StarDuo --bundle-id org.nxnative.stardew.duo \
  -o /external/StarDuo-Full.ipa
python3 scripts/split_stardew_ipa.py /external/StarDuo-Full.ipa \
  --output /external/StarDuo-Packages
```

The split command stamps the application build from `APP_BUILD` and produces
unsigned device IPAs. Open the Resources app first and allow installation to
complete, then install Update over it using the same app identifier and signing
identity. The offline Chinese catalog is in the app and updates, so it needs no
user import. Resource descriptions match across rebuilds with identical inputs,
including the toolchain and source fonts. Build again if the resource set changes.

For Mac, run the same pipeline with `--platform mac-app --app-name StarDuo
--gpu none -o /external/StarDuo.app`. Use `--env-file packaging/lan.env` when
packaging both sides to opt in to local multiplayer. On iOS allow Local Network
access. Host or join in the original game's local co-op menu. The Swift
companion is an iOS feature; the Mac native host shares the local transport.
See [development](docs/development.md) for the lower-level build and tests.

## Validation

Asset-free checks cover the Mac host, the unsigned iOS project, guest state,
input, LAN, resources and the companion model. The historical 1.6.44 build
opened the bundled catalog in the Duo simulator without importing any files.
Matching Mac and iOS Simulator builds were previously tested hosting and
joining in both directions on one Mac, including manual rejoining after
suspension. Two physical devices over Wi-Fi and physical lock/wake recovery
remain unverified. Nintendo online, retail Switch LAN and interoperability with
other editions of Stardew Valley are outside this transport.

## Licenses and excluded material

The original nxnative [MIT license](LICENSE) and third-party terms remain in
the tree. Companion-enabled builds are under GPL-3.0-or-later, subject to the
preserved component licenses; see [LICENSES.txt](LICENSES.txt) and
[release notices](RELEASE-NOTICES.txt). The separately obtained xnb-js is a
build-time input with its own LGPL terms.

The archive excludes game packages and executables, extracted assets, shader
caches, the generated catalog, private captures, saves, console keys, signing
configuration and local Git history. The pinned public shader translator and
its corresponding source are retained.
