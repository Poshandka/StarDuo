# StarDuo

[简体中文](README.md) · English · [Build and license details](PUBLIC-SOURCE.md)

StarDuo extends [nxnative](https://github.com/seedds/nxnative) for Stardew Valley on iPhone, iPad, the expanded Duo simulator layout and Apple Silicon Mac. The portrait layout puts gameplay above a companion panel and uses side touch controls. Landscape gives the game the full canvas. The stacked layout is inspired by [SV3DS](https://github.com/gonzalo-araoz/SV3DS-releases).

**StarDuo 1.0** corresponds to app build **1.6.44** and Switch update **1.6.15.13**. [Release notes](RELEASES/1.0.md)

- Use the companion for inventory, storage, map, quests, calendar, crafting and dialogue. Independent panels can stay open during play.
- Tap the game to move or interact, select suitable carried tools automatically, and pinch to zoom.
- Build an offline Chinese encyclopedia from your own game files. It links item sources, uses, recipes and relevant quests, and is installed with the app or thin update.
- Host and join local co-op between matching StarDuo Mac and iOS builds. This was verified between the native host and iOS Simulator on one Mac.

## Device and system requirements

| Platform | System | Chip or device |
| --- | --- | --- |
| iPhone | iOS 26.0 or later | A model with Metal 4 support, such as the iPhone 12 with A14 Bionic. |
| iPad | iPadOS 26.0 or later | A model with Metal 4 support, such as the 10th-generation iPad, 4th-generation iPad Air, 6th-generation iPad mini, or an iPad Pro with M1. |
| Apple silicon Mac | macOS 27.0 or later | Apple M1 build baseline. Use an M-series Mac on Apple's system compatibility list. |
| Expanded Duo layout | iOS Simulator on Apple silicon Mac | Verified the portrait companion layout and offline encyclopedia on the expanded inner display. |

The listed iPhone and iPad models are examples that meet the Metal 4 requirement. Installation and gameplay on physical iPhone and iPad hardware, cross-device Wi-Fi play and lock recovery still need testing. The Mac host was built locally on an M4 Mac. [Apple Metal compatibility](https://support.apple.com/en-us/102894) · [macOS 27 compatibility](https://support.apple.com/en-us/127255)

## Build locally

Build on an Apple silicon Mac with the tools in the guide. Xcode 27.2 was used for verification. Use game inputs you are authorized to use. The guide covers unsigned iOS IPAs, local Mac builds, and separate iOS Resources and Update packages. [Build instructions](PUBLIC-SOURCE.md)

## Project notice

StarDuo is an independent fan project with no official ties to ConcernedApe or Nintendo. We use game and platform names to show what StarDuo works with. Game content and trademarks belong to their respective owners.

On GitHub we share the project's source code, build tools, documentation and checksums. Keep the game, firmware, keys, extracted assets, modified game programs, encyclopedia data generated from the game, saves and installers on your own computer. Please do not share or request game files, keys or unauthorized download links in this project.

Build locally with game files you have the right to use. The open-source licenses cover the relevant project code and components. Before sharing game content or bypassing technical protections, check what the game license and applicable law allow. [Licenses and component notices](LICENSES.txt)

If you believe content here infringes your copyright or trademark, you can report it to GitHub. Include a link to the file or release. [GitHub copyright and trademark reports](https://docs.github.com/en/site-policy/content-removal-policies/submitting-content-removal-requests)
