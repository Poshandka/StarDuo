# StarDuo 2.0

[简体中文](README.md) · [2.0 release notes](RELEASES/2.0.md) · [Mac build guide (Chinese)](docs/BUILD.zh-CN.md) · [Windows guide (Chinese)](docs/WINDOWS.zh-CN.md) · [Version 1.0](https://github.com/Poshandka/StarDuo/releases/tag/v1.0)

Play Stardew Valley on an iPad or unfolded Duo in portrait with the farm on top, a touch screen below and controls on either side of it. A standard iPhone can play the game in landscape or serve as a second screen for an iPad, Mac or Windows PC on the same local network.

StarDuo 2.0 uses the **Steam 1.6.15.24356** PC game core. Build a complete unsigned IPA or a desktop game on your own computer using your copy of the game. The mobile app appears as **Stardew, build 144**.

## Playing with two screens

| Feature | How it works |
| --- | --- |
| Touch controls | Tap the ground to run there, tap a villager to talk, or tap a tree or rock to use an appropriate tool from your inventory. Pinch to zoom. The control settings let you resize the left stick’s inner walking zone. |
| Backpack and chests | Keep the backpack open while moving your farmer with the stick. Drag items to swap slots, split a stack in half, merge matching stacks or organize the inventory. Open a chest to transfer items, fill existing stacks or sort its contents on the second screen. |
| Map, calendar and dialogue | Look up the map, calendar, social page, quest journal and skills. Tap empty space during a conversation to advance one line. Tap a specific answer when choices appear. After checking the map, return to the same line of dialogue. |
| Crafting and offline guide | Open crafting from the backpack to see learned recipes, check ingredients and craft an item. Look up a selected item’s sources, uses, recipes and related quests, or open a villager’s entry from the social page. The builder generates the guide from your local game data and bundles it with the app for offline use. |
| Landscape toolbar | The game fills the landscape view. On-screen controls can be hidden manually. On a standard iPhone, the toolbar stays in its original position at 1.2× size. Tap to select a slot, drag to reorder, or drag an item out to drop it. The date, money, health and energy displays sit near the right edge. |
| Mobile mods | SMAPI 4.5.2 is off by default. Turn it on in the app settings to use compatible mod ZIPs. Open Mods under More on the second screen to enable, disable or remove a mod and see missing dependencies. Restart the game to check which mods actually loaded. |

## Pairing a second screen or playing co-op

**Use an iPhone as a second screen.** Connect both devices to the same local network. Enter the game on the iPad, or press **F8** in the Mac or Windows game to display the pairing code. On the iPhone, open Stardew, choose **Second screen**, select the host and enter the six-digit code when prompted. Choose the saved host on later visits. Both screens control the same farmer.

**Play on a farm together.** Each player launches the game. One hosts a farm through the game’s co-op menu and the other joins with a separate farmer. An earlier PC-core build was checked with a Mac host app and a Duo simulator taking turns hosting. Both ends saw two players. Farm co-op between the build 144 Mac app and a physical iOS device, including rejoining after locking the device, still awaits verification.

## Devices and verification

| Device | Requirements and layout |
| --- | --- |
| iPhone | The app targets iOS 18.0 or later. Standard iPhones use landscape for both the game and second-screen mode. |
| iPad | The app targets iPadOS 18.0 or later. Landscape uses the whole screen. Portrait divides it equally between the game and the touch panel. An iPad can also host an iPhone second screen. |
| iPhone Duo | Uses the same IPA. The unfolded device supports the half-and-half portrait layout and landscape. The unfolded layout has been checked in a Duo simulator. |
| Mac | Build on an Apple silicon Mac. The desktop app declares macOS 12.0 as its minimum. Rosetta is required to run the Steam x64 game on Apple silicon. Building an IPA also requires a system that can run Xcode 27.2. |
| Windows | Windows 11 x64 on Intel or AMD. Build the Windows game from source or generate an IPA using the matching offline kit. |

The iPhone 12 and iPad (10th generation) are examples that meet the OS requirement. Apple lists other compatible models in its support guides. [iOS 18 models](https://support.apple.com/en-us/104985) · [iPadOS 18 models](https://support.apple.com/en-us/104986)

Earlier builds were paired using a physical iPad as the host and an iPhone 17 as its second screen. The build 144 iOS device update was compiled and its package checked. The latest landscape toolbar and status display positions still await a device check. Windows IPA packaging was previously run under x64 emulation on Windows 11 ARM64. Testing on physical Intel and AMD PCs is pending.

## Build a complete IPA

### Apple silicon Mac

Install Xcode 27.2 with the iPhoneOS 27.2 SDK and Python 3.12 or later. Download and extract the source. Open Terminal in the project directory and replace the quoted path with your macOS Steam game folder.

```sh
python3 starduo.py "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley"
```

The result is `~/Downloads/Stardew-2.0.ipa`, including the game assets. Sign it before installing. The first build downloads public dependencies and later builds reuse the cache. If the device already has separately imported game assets, add `--update-only` on the Mac to build a smaller update and install it with the same signing identity and app identifier. Devices using assets bundled inside the app can be updated with another complete IPA. [Mac build and icon instructions (Chinese)](docs/BUILD.zh-CN.md)

### Windows 11 x64

**Building an IPA on Windows requires the build 144 Windows x64 offline kit.** GitHub provides the source and build instructions. A maintainer can create the kit on a configured Apple silicon Mac with the matching macOS Steam game using `python3 starduo.py --windows-kit "/path/to/Stardew Valley"`. [Offline kit build instructions (Chinese)](docs/BUILD.zh-CN.md)

Extract the complete kit, open PowerShell in its directory and replace the path with your Windows Steam game folder.

```powershell
.\starduo.cmd "D:\SteamLibrary\steamapps\common\Stardew Valley"
```

The result is `output\Stardew-2.0.ipa`. The kit includes the x64 runtime and matching iOS template. It checks 11 game program files and 3,561 assets and can run entirely offline. Repeated runs keep earlier outputs. Sign the IPA before installing it on a device. [Windows instructions (Chinese)](docs/WINDOWS.zh-CN.md)

## Build the desktop game

Both desktop games can be built directly from source. Replace the example path with the Steam game folder for your platform. On Windows, a source build downloads its tools on first use. The matching offline kit can also build the desktop game.

| Platform | Run in the project directory | Extract and open |
| --- | --- | --- |
| Apple silicon Mac | `python3 starduo.py --desktop "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley"` | `Stardew-2.0-Mac.zip` in Downloads → `Stardew.app` |
| Windows 11 x64 | `.\starduo.cmd --desktop "D:\SteamLibrary\steamapps\common\Stardew Valley"` | `output\Stardew-2.0-Windows-x64.zip` → `Stardew\Stardew.exe` |

The desktop game uses SMAPI to load the iPhone companion. Keep the extracted game folder together.

## Credits and project scope

StarDuo’s Apple host and parts of its touch interface use code from nxnative. SV3DS inspired the dual-screen interaction. [nxnative](https://github.com/seedds/nxnative) · [SV3DS](https://github.com/gonzalo-araoz/SV3DS-releases)

StarDuo is an independent fan project with no official affiliation with ConcernedApe, Nintendo or Valve. The game, its assets and trademarks belong to their respective owners. The open-source licenses cover the corresponding project code and components. Redistributing game assets or modified game binaries requires separate rights to do so. [Component licenses and notices](LICENSES.txt)

GitHub hosts the adaptation source, build instructions and checksums. Use Steam game files you have the right to use and build your packages locally. Keep game files, extracted assets, the generated guide, saves, pairing data and signing certificates on your computer. Please do not share or request game files, keys or unauthorized download links in this repository.

If a file or release page appears to infringe your copyright or trademark, identify the content and include the page link in a report to GitHub. [GitHub copyright and trademark reporting](https://docs.github.com/en/site-policy/content-removal-policies/submitting-content-removal-requests)
