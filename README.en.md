# StarDuo 2.2.8

Build 257 · [Release notes in Chinese](RELEASES/2.2.8.md) · [GitHub release](https://github.com/Poshandka/StarDuo/releases/tag/v2.2.8)

[Project source ZIP](https://github.com/Poshandka/StarDuo/releases/download/v2.2.8/StarDuo-2.2.8-source.zip) · [Windows x64 offline kit](https://github.com/Poshandka/StarDuo/releases/download/v2.2.8/StarDuo-2.2.8-Windows-x64.zip) · [Windows 10 x64 compatibility kit](https://github.com/Poshandka/StarDuo/releases/download/v2.2.8/StarDuo-2.2.8-Windows10-x64.zip) · [简体中文](README.md) · [2.2.8 release notes](RELEASES/2.2.8.md) · [Mac build guide (Chinese)](docs/BUILD.zh-CN.md) · [Windows guide (Chinese)](docs/WINDOWS.zh-CN.md) · [Version 1.0](https://github.com/Poshandka/StarDuo/releases/tag/v1.0)

Play Stardew Valley on an iPad or unfolded Duo in portrait with the farm on top, a touch screen below and controls on either side of it. A standard iPhone can play the game in landscape or serve as a second screen for an iPad, Mac or Windows PC on the same local network.

StarDuo 2.2.8 uses the **Steam 1.6.15.24356** PC game core. Build a complete unsigned IPA or a desktop game on your own computer using your copy of the game. The mobile app appears as **Stardew**. [Current source build number](APP_BUILD)

**New in 2.2.8**　Shorter pauses on entering the beach and town with DynamicShader, separate Move Items controls for Let's Move It, and imports from the Cinderbox desktop Mods folder. Both Windows kits have been updated.

StarDuo includes external keyboard support on iPhone and iPad, plus mouse and trackpad support on iPad. Use Esc to close menus or hover over an item to see its description. [Keyboard and mouse](#keyboard-and-mouse) · [Frame rate and companion settings (Chinese)](docs/PERFORMANCE-228.zh-CN.md)

The script optimization setting (游戏 → 提前优化脚本) defaults to automatic. When Mods and SDV-Radiance are enabled at app startup, the runtime optimizes scripts on first use to reduce mid-game stalls. Startup may take longer. Choose always on or off to override. Quit and reopen the app after changing this option or Mod selection.

iPhone and iPad builds produced from source on Mac use concurrent major garbage collection to reduce long pauses with many Mods. To compare with the previous collector, prefix the build command with `EnableSGenConc=false`. Existing offline Windows templates are unchanged.

## Build a complete IPA

In your Steam library, right-click Stardew Valley and choose **Properties → Installed Files → Browse**. Replace the quoted example path in the command for your platform with the folder Steam opens.

### Intel and Apple silicon Macs

Install a native Python 3.12 or later. On Intel, install **Xcode 26.3 Universal** with the iPhoneOS 26.2 SDK. On Apple silicon, use **Xcode 27.2 or 27.3** with its matching iPhoneOS SDK. Open Xcode once to finish setup. Download and extract the project source ZIP, then open Terminal in the folder containing `starduo.py`. Both architectures compile the game core and second-screen interface locally. [Apple developer downloads](https://developer.apple.com/download/all/)

```sh
python3 starduo.py "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley"
```

The result is `~/Downloads/Stardew-2.2.8.ipa`, including the game assets. Sign it before installing. The first build downloads public dependencies and later builds reuse the cache. If the device already has separately imported game assets, add `--update-only` on the Mac to build a smaller update and install it with the same signing identity and app identifier. Devices using assets bundled inside the app can be updated with another complete IPA. [Mac build and icon instructions (Chinese)](docs/BUILD.zh-CN.md)

<a id="windows-11-x64"></a>

### Windows x64

For a CET startup error on older Windows 10 x64, use the Windows 10 compatibility kit linked above. Verification on a Windows 10 device is pending.

For build 257, download the **Windows x64 offline kit** for 2.2.8. It includes the tools to build an IPA from your own supported Windows Steam installation. [Download the kit](https://github.com/Poshandka/StarDuo/releases/download/v2.2.8/StarDuo-2.2.8-Windows-x64.zip) · [Rebuild the kit from source](docs/BUILD.zh-CN.md)

Extract the complete kit and open PowerShell in the folder containing `starduo.cmd`.

```powershell
.\starduo.cmd "D:\SteamLibrary\steamapps\common\Stardew Valley"
```

The result is `output\Stardew-2.2.8.ipa`. The kit includes the x64 runtime and matching iOS template. It checks 11 game program files and 3,561 assets and can run entirely offline. Repeated runs keep earlier outputs. Sign the IPA before installing it on a device. [Windows instructions (Chinese)](docs/WINDOWS.zh-CN.md)

## Build the desktop game

Both desktop games can be built directly from source. Replace the example path with the Steam game folder for your platform. On Windows, a source build downloads its tools on first use. The matching offline kit can also build the desktop game.

| Platform | Run in the project directory | Extract and open |
| --- | --- | --- |
| Intel or Apple silicon Mac | `python3 starduo.py --desktop "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley"` | `Stardew-2.2.8-Mac.zip` in Downloads → `Stardew.app` |
| Windows 11 x64 | `.\starduo.cmd --desktop "D:\SteamLibrary\steamapps\common\Stardew Valley"` | `output\Stardew-2.2.8-Windows-x64.zip` → `Stardew\Stardew.exe` |

The desktop game uses SMAPI to load the iPhone companion. Keep the extracted game folder together.

## Keyboard and mouse

Use WASD to move, E or Esc to toggle the menu, and the number row through minus and equals to select a tool. On a keyboard without Esc, press Command and period. On iPad, left-click to use a tool, right-click to interact, hover to see details and scroll to change tools or move through menus. Touch the screen or use a controller to switch back. Keyboard and pointer settings are under 操作. Restart the game after changing them.

Click to transfer items in ordinary chests, or drag to the opposite inventory. Green indicates available space, red indicates a full destination. Drag back to the original slot to cancel. Leaving a shop row stops repeat purchases even if you move back immediately. With menu power saving on, iPad pointer activity restores the configured frame rate within thermal limits. After about one idle second, menus return to 30 FPS. In single-player, an untouched stock inventory or shop with a mouse pointer and no companion screen draws at 20 FPS after 10 seconds. The simulation keeps its normal pace.

Tap a ladder to approach it and go down one floor. Shafts still ask for confirmation. Verified builds of DynamicShader 1.1.0 and SDV-Radiance 2.5.1 use the original lighting in the Mines, Skull Cavern and both entrance halls. Your configured effects resume outside.

With DynamicShader perspective and terrain enabled, StarDuo levels the Oasis storefront and the sand by the door in the Desert and at the Desert Festival. The player camera adjusts at map edges and frames the scene a little tighter when a wide view would expose the edge of the map. Your zoom, perspective strength, depth of field and shadow settings stay unchanged. The “Keep Field of View” setting uses the mod’s own camera. The corrections require a matching shop layout and tiles.

## Playing with two screens

| Feature | How it works |
| --- | --- |
| Touch controls | Tap the ground to run there, a villager to talk, or a tree or rock to select the appropriate tool. With a placeable item such as a chest selected, tap its destination tile to place it. With food or a drink selected, tap your farmer to open the confirmation prompt. Pinch to zoom. The control settings let you resize the left stick’s inner walking zone. |
| App settings | Build 202 uses Simplified Chinese for the settings interface. The game language is selected separately. The frame-rate counter defaults to off and can be enabled under 游戏 → 显示帧率. |
| Controller layout | Starting with build 201, touch controls, the second screen, and controllers connected to an iPhone or iPad default to the Xbox layout (A below, B right, X left, Y above). Existing custom controller bindings carry over. Open **手柄按键映射** (controller button mapping) in app settings or the in-game controls menu to reassign or unbind a button, or restore the Xbox defaults. Choosing an assigned button swaps the two bindings. Changes take effect immediately and persist after a restart. If the controller is paired to an iPhone acting as the second screen, open its connection menu in the lower left. |
| Backpack and chests | Keep the backpack open while moving your farmer with the stick. Drag items to swap slots, split a stack in half, merge matching stacks or organize the inventory. Open a chest to transfer items, fill existing stacks or sort its contents on the second screen. |
| Map, calendar and dialogue | Look up the map, calendar, social page, quest journal and skills. Tap empty space during a conversation to advance one line. Tap a specific answer when choices appear. After checking the map, return to the same line of dialogue. |
| Crafting and offline guide | Open crafting from the backpack to see learned recipes, check ingredients and craft an item. Look up a selected item’s sources, uses, recipes and related quests, or open a villager’s entry from the social page. The builder generates the guide from your local game data and bundles it with the app for offline use. |
| Landscape toolbar | The game fills the landscape view. On-screen controls can be hidden manually. On a standard iPhone, the toolbar stays in its original position at 1.2× size. Tap to select a slot, drag to reorder, or drag an item out to drop it. On iPad, the toolbar scales to the available space and its bottom edge lines up with the energy bar when docked below the game. The date, money, health and energy displays sit near the right edge. |
| Mobile mods | From build 208, open **Mod管理** in settings to view your installed mods, then tap **导入Mod** at the top left. From build 209 this opens Files directly. Select a ZIP, or enter an extracted mod folder and tap Open. To mix types, tap Open in their containing folder, check the ZIPs and folders you want or select all, then tap Import. Keep each mod’s `manifest.json` and its files together. Batch imports keep the versions and selections of existing mods and report how many were added. Builds 206 and 207 have a direct 导入模组 button in settings. With mods enabled (off by default), SMAPI 4.5.2 loads selected mods the next time the game starts. You can manage selections, remove mods and check load results or missing dependencies here and under More on the second screen. |
| Bundled frameworks | The Mac source build prepares Content Patcher 2.9.1, SpaceCore 1.28.4 and Generic Mod Config Menu 1.16.0. On Windows, add `--with-frameworks` to the first build to download these optional packages for subsequent offline builds. Freshly seeded frameworks start disabled. Importing or enabling a mod selects its required dependencies and content-pack framework, including transitive dependencies. Optional dependencies can be enabled manually. Additional frameworks can be imported. |
| iPad game UI | From build 209, inventory, shops, quests, the HUD and mods that use the game's menus have a slightly smaller default size. The reduction reaches 10% in full-screen landscape and tapers in portrait split view and small windows. You can adjust UI scale in the game options independently of world zoom. |
| Touch shortcuts | Import and enable VirtualKeyboard 1.1.0 in the app settings. After restarting, tap the keyboard at the top left to show or hide your shortcuts. The game remembers your choice. iPad uses larger icons and letter keys. Tap Add to bind a key, or Edit to move and delete keys. With Chests Anywhere, tap the background outside the chest and inventory panels to close storage. [Author’s download page](https://github.com/SourceZh/VirtualKeyboard/releases/tag/V1.1.0) |

### Moving objects

Import and enable [Let's Move It #20943](https://www.nexusmods.com/stardewvalley/mods/20943) 0.7.1, then restart. Use the 2.2.8 Windows kit for these controls.

- **Touch** — In a single-player game, open Control settings → Move items → Start moving. The second screen also has More → Move items. Both shortcuts appear when the mod loads. Drag an item and release on a green tile. You can also tap the item, tap its destination to preview, then tap that destination again to place. Turn on repeat to select another object right away.
- **Box selection** — Drag a rectangle or tap two opposite corners. Move the selection by dragging it or by tapping the destination twice. Check the preview first. Selections can cover up to 2,048 tiles.
- **Copy** — Keeps the original. The Mod decides which properties are copied. Use move to keep chest contents or a running machine intact. A copy of an ordinary machine that requires extra supplies, such as a furnace, stays empty so its output is never fed back in as a new input. Use selection history to pick a previously selected area on the same map.
- **Controller** — Press both sticks together to enter or exit. Move with the left stick or D-pad. Press A to pick or place, B to cancel, LB to toggle box selection, RB to toggle copy, Y to toggle repeat and X to undo.
- **Undo** — In Move items, Undo last move restores the previous positions of one or more ordinary objects, chests or machines on the same map. Each item must still be at its destination and its original tile must be available. Copies cannot be undone.
- **iPad keyboard and mouse** — With the Mod defaults, hold left Option or Alt and left-click to select. Release the modifier and left-click to place. Esc cancels. Right Option toggles the selection history.

Touch and controller support single-player moves on the same map. These controls never force a placement or move characters. The initial settings follow the Mod. Temporary switches leave the desktop configuration unchanged.

### Checking mods and recovering from startup failures

The mod manager flags missing dependencies, some missing files and known conflicts. Conditional or token-based assets are checked by the game at runtime. A clean list does not guarantee compatibility.

In build 242, batch imports show version differences for duplicate IDs and keep installed files and selections. If two active Content Patcher packs unconditionally load the same whole asset, the manager flags a possible conflict. Try each separately and restart to compare.

Selecting Skill Rings 2.2.10, Boomerangs 2.2, Diagonal Sprinkler 1.0.0 or Craftable Diagonal Floors 0.9.1 also selects the matching content pack if installed. Import missing companions from the author's release. Opening the app alone keeps your selections for these packs.

If one selected mod has a clear load failure and still matches the recorded version, recovery offers a shortcut to review and disable it. The failure may be unrelated to the interruption. You can undo the last disable action while the catalog and selections are unchanged.

If startup fails, open the mod details in diagnostics and recovery. Choose Disable to review dependent mods before confirming. The files stay on your device and the change takes effect on restart. Back up your farm and test on a copy before disabling mods that add items or maps.

### Importing desktop mods from Cinderbox

Choose the `StardewValley/desktop/Mods` folder from [Cinderbox](https://github.com/Ekyso/Cinderbox/wiki) or a ZIP containing those extracted PC mods. When importing a profile backup, Stardew skips game files, saves, the mobile profile and Android components. Existing IDs keep their installed version and selection. Restart and check the actual load state in Mod management. APK files and Android libraries cannot run on iOS. Use the separate save importer for a farm from `desktop/Saves`.

## Manage saves and mods in Files

Starting with build 206, open Stardew once, then go to **Files → On My iPad (or On My iPhone) → Stardew**.

- **Saves** contains your actual overnight saves. Paste the entire unzipped `FarmerName_number` folder, then open **Load** on the game title screen. Existing farms and future overnight saves appear here too. If names conflict on the first upgrade, the farm already in use stays active and the incoming copy is kept in the sibling `存档冲突` folder.
- **Mods** accepts ZIPs and unpacked mod folders. Return to Stardew or open the mod manager to import them. Results appear in `Mods/导入结果.txt`. After import, the original moves into `Mods/已导入` and can be removed. Enable or remove installed mods in the manager. Enabled mods load on the next game launch.

### Import a Steam or App Store farm through the Save Center

1. Sleep in the original game to save overnight. For Steam, copy the farmer folder ending in an underscore and a number into Files on your iPhone or iPad. Extract it first if you received a ZIP. App Store farms are under **On My iPhone** or **On My iPad → Stardew Valley**.
2. Open **Stardew → 存档中心 (Save Center)**, choose **导入农场文件夹** (labeled **导入原版存档** in build 204 and earlier), enter the farmer folder and tap **Open**. From build 204, you can also choose **从存档文件导入 (Import save files)** and select both the main file (named after the folder) and `SaveGameInfo` from the same save.
3. Return to the Stardew home screen, choose **立即开始 (Start)**, then **Load** on the game title screen and select your farm.

The import copies your last overnight save. The original stays in place. If the destination already has a farm with the same folder name, it keeps that farm and shows a message. The importer accepts compatible saves through game content version 1.6.15.

## Pairing a second screen or playing co-op

**Use an iPhone as a second screen.** Connect both devices to the same local network. Enter the game on the iPad, or press **F8** in the Mac or Windows game to display the pairing code. On the iPhone, open Stardew, choose **Second screen**, select the host and enter the six-digit code when prompted. Choose the saved host on later visits. Both screens control the same farmer.

**Play on a farm together.** Each player launches the game. One hosts a farm through the game’s co-op menu and the other joins with a separate farmer. An earlier PC-core build was checked with a Mac host app and a Duo simulator taking turns hosting. Both ends saw two players. Farm co-op between the 2.2.8 Mac app and a physical iOS device, including rejoining after locking the device, still awaits verification.

## Devices and verification

| Device | Requirements and layout |
| --- | --- |
| iPhone | The app targets iOS 18.0 or later. Standard iPhones use landscape for both the game and second-screen mode. |
| iPad | The app targets iPadOS 18.0 or later. Landscape uses the whole screen. Portrait divides it equally between the game and the touch panel. An iPad can also host an iPhone second screen. |
| iPhone Duo | Uses the same IPA. The unfolded device supports the half-and-half portrait layout and landscape. The unfolded layout has been checked in a Duo simulator. |
| Mac | Intel Macs build the IPA with Xcode 26.3 Universal on Sequoia 15.6 or later in the 15.x series, or on Tahoe 26.x. Apple silicon Macs use Xcode 27.2 or 27.3. The desktop app targets macOS 12.0 or later. Running the Steam x64 game on Apple silicon requires Rosetta. |
| Windows | Windows 11 x64 on Intel or AMD. Build the Windows game from source or generate an IPA using the matching offline kit. |

The iPhone 12 and iPad (10th generation) are examples that meet the OS requirement. Apple lists other compatible models in its support guides. [iOS 18 models](https://support.apple.com/en-us/104985) · [iPadOS 18 models](https://support.apple.com/en-us/104986)

Earlier builds were paired using a physical iPad as the host and an iPhone 17 as its second screen. Windows IPA packaging was previously run under x64 emulation on Windows 11 ARM64. Testing on physical Intel and AMD PCs is pending. The build 178 Mac x64 tools were exercised under Rosetta with Xcode 27.2 linking the IPA. An end-to-end build on a physical Intel Mac with Xcode 26.3 is still unverified.

## Credits and project scope

StarDuo’s Apple host and parts of its touch interface use code from nxnative. SV3DS inspired the dual-screen interaction. [nxnative](https://github.com/seedds/nxnative) · [SV3DS](https://github.com/gonzalo-araoz/SV3DS-releases)

StarDuo is an independent fan project with no official affiliation with ConcernedApe, Nintendo or Valve. The game, its assets and trademarks belong to their respective owners. The open-source licenses cover the corresponding project code and components. Redistributing game assets or modified game binaries requires separate rights to do so. [Component licenses and notices](LICENSES.txt)

GitHub hosts the adaptation source, build instructions, checksums and Windows offline kit. Use Steam game files you have the right to use and build your packages locally. Keep game files, extracted assets, the generated guide, saves, pairing data and signing certificates on your computer. Please do not share or request game files, keys or unauthorized download links in this repository.

If a file or release page appears to infringe your copyright or trademark, identify the content and include the page link in a report to GitHub. [GitHub copyright and trademark reporting](https://docs.github.com/en/site-policy/content-removal-policies/submitting-content-removal-requests)
