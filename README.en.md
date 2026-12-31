# StarDuo 2.5.0 (local development)

[Build 338](APP_BUILD) · Public release 2.4.0 (322) · [Release notes in Chinese](RELEASES/2.4.0.md) · [Download the standalone app and builders](https://github.com/Poshandka/StarDuo/releases/tag/v2.4.0) · [简体中文](README.md)

[Development workflow (Chinese)](CONTRIBUTING.md) · [Known issues](KNOWN_ISSUES.md) · [Change log](CHANGELOG.md)

Play Stardew Valley on an iPad or unfolded Duo in portrait with the farm on top, a touch screen below and controls on either side of it. A standard iPhone can play in landscape or serve as a second screen for an iPad, Mac or Windows PC on the same local network.

**2.4.0** brings the standalone app and the desktop builders into one project. Back up saves, Mods and settings before updating. Keep the original app identifier and signing identity. Each installation has its own data container.

## On-device setup

After installing the standalone app, download your purchased game through Steam or import your complete Windows Steam folder in Files. Verified files can be reused offline. [Download the unsigned standalone IPA](https://github.com/Poshandka/StarDuo/releases/download/v2.4.0/StarDuo-2.4.0-Standalone.ipa) and [check its SHA-256](RELEASES/standalone/2.4.0.json) before signing it for iOS or iPadOS 18 or later. It includes SMAPI and the project icon. Game files, the game-derived wiki and optional mods are excluded. Import any required frameworks separately. To build the standalone IPA from source on a Mac, use the Mac command below with `--standalone`, then sign the app. The graphical builders package your local Steam files.

## Graphical builder

Install **Stardew Valley 1.6.15.24356 from Steam**. Download one package for your computer. If you use version 2.3 or earlier, keep a backup and install this release manually once.

| Computer | Download 2.4.0 | First launch |
| --- | --- | --- |
| macOS 15 or later (Apple silicon or Intel) | [Universal Mac DMG](https://github.com/Poshandka/StarDuo/releases/download/v2.4.0/StarDuo-2.4.0-Mac-Universal.dmg) | Drag `StarDuo Builder.app` to Applications |
| Windows 10 or 11 x64 (Intel or AMD) | [Windows ZIP](https://github.com/Poshandka/StarDuo/releases/download/v2.4.0/StarDuo-2.4.0-Windows-x64.zip) | Extract the entire ZIP and open `StarDuo Builder.exe` |

- **Mac**　Choose **完整 IPA** (complete IPA) or **Mac 桌面版** (Mac desktop). Allow 4 GB of space while the app unpacks the tools for your processor. [Mac guide in Chinese](docs/BUILD.zh-CN.md)
- **Windows**　Extract to a new writable folder. Keep the original ZIP and all files next to the EXE. The builder selects the Windows 10 or 11 launcher automatically. [Windows guide in Chinese](docs/WINDOWS.zh-CN.md)

### First launch on Mac

1. Download the Mac DMG from the table above. [Check its SHA-256](docs/BUILD.zh-CN.md#mac-first-open) before opening it.
2. Once verified, open the DMG, drag the app to Applications, eject the disk and launch the app from Applications. Double-click the pixel book for an illustrated guide in Chinese.
3. The app is ad hoc signed and has no Apple notarization. If macOS only says it cannot verify the developer or check for malicious software, proceed only if you trust the source. Dismiss the alert, check the app name under **System Settings → Privacy & Security**, then choose **Open Anyway** as described in [Apple's guide](https://support.apple.com/en-us/102445).
4. **Stop if verification fails or macOS reports damage, malware or a risk of harm to your Mac.** Check the source and release again. Leave system security protections enabled.

**Builder updates**　Click the version or **检查更新** (Check for Updates) and confirm the download. The new Mac updater uses the DMG to replace and restart the app. Windows continues to use the ZIP. Users of the original Mac releases through 2.3.1 need to install a DMG-aware builder manually once. Rebuild the IPA to update an installed game.

![StarDuo Builder on Mac with the full IPA option selected](docs/StarDuo-Builder.png)

### Choose a game folder and build

1. In your Steam library, right-click Stardew Valley and select **Properties → Installed Files → Browse**.
2. Drag in the game folder or click **选择** (Choose). If the builder found your game, check the path. On Mac you can also select the game’s `.app` or `Contents`. On Windows select the folder containing both `Stardew Valley.dll` and `Content`.
3. Choose **完整 IPA** for iPhone or iPad. To play on your computer, select **Mac 桌面版** or **Windows 桌面版**.
4. **For your first offline build, leave optional frameworks unchecked.** To include Content Patcher, SpaceCore or GMCM, select them and click **一键补齐** to download and verify missing packages while online. The builder checks dependencies automatically. Cached packages work offline. Unchecked packages stay out of the build. Open **环境详情** (Environment Details) to check again or change the build cache on Mac.
5. Set **保存到** (Save to) outside the game folder, then click the green build button. The default is Downloads on Mac and the kit’s `output` folder on Windows. Repeated builds get numbered names. Click **在访达中显示** (Show in Finder) or **打开所在文件夹** (Open containing folder) to find the result.

**Include PC mods**　Choose the game folder and click **PC Mod** to search, select individual mods or select all available mods. Only extracted folders in `Mods` are scanned. Selection is opt-in. The check covers manifests, versions and dependencies. Confirm runtime compatibility in the game. New mods retain their PC configuration. A matching mod already on the device keeps its version, settings and enabled state. Keep builds with personal settings private.

**Local development build (SD-200, unreleased)**　Click anywhere on the **存档** (Saves), **Mod** or **前置框架** (Frameworks) row to change what the builder includes. A yellow skip notice lets you continue with the available items. Click it to see what will be left out. If a required component is missing, click the red notice for details before building.

**Steam asset problems on Windows**　If **游戏素材检查** appears during a build, copy the list or open the game folder. Follow the suggested fixes, click **重新检查** and build again. The scan leaves game files untouched.

**iPhone and iPad**　`Stardew-2.4.0.ipa` includes the game assets. Sign it yourself before installing on iOS or iPadOS 18.0 or later. The app appears as **Stardew**. For an in-place upgrade, back up your saves and mods, then install over the existing app with the same signing identity and app identifier. Check enabled mods and dependencies in [Mod management](#mod-update).

**Desktop**　Extract the entire output ZIP and open `Stardew.app` on Mac or `Stardew\Stardew.exe` on Windows. Keep the game folder together. The desktop game uses SMAPI to load the iPhone companion.

**Home Screen icon**　Both platforms use the same local Steam artwork to generate the title icon. To use a custom icon, place the same `AppIcon.png` in [the appropriate location on each computer](docs/BUILD.zh-CN.md#app-icon) and rebuild the IPA.

## Verify a build made by an AI assistant

Use a clean Git clone of [the official main branch](https://github.com/Poshandka/StarDuo/tree/main) and follow [AGENTS.md](AGENTS.md). Add `--require-latest` to the Mac source command. For an offline builder, run `python3 scripts/check_latest.py --installer "<path to the ZIP or DMG>"` from that clone before extracting it. The check compares the latest release and the [published checksums](RELEASES/2.4.0.json). It requires a network connection, Git and Python 3.12 or later. The offline builders still work independently.

Check the finished IPA before and after signing with `python3 scripts/check_latest.py --ipa "<path to the IPA>" --method windows-offline`. Use `mac-offline` for the Mac builder or `mac-source` for a Mac source build. The bottom of the app settings shows the version, build, method, source fingerprint and, when available, commit. You can share those lines for troubleshooting without sending your IPA, saves or signing credentials.

## Optional command line

Skip this section if you used the graphical builder. Replace the quoted path in each command with the folder Steam opened.

### Build a complete IPA

#### Intel and Apple silicon Macs

Install native Python 3.12 or later and [the matching Xcode](docs/BUILD.zh-CN.md#source-build). [Download the current main source ZIP](https://github.com/Poshandka/StarDuo/archive/refs/heads/main.zip), extract it and open Terminal in the folder containing `starduo.py`.

```sh
python3 starduo.py "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley"
```

The result is `~/Downloads/Stardew-2.4.0.ipa`. If that file already exists, use `-o` with a new path. Only use the Mac command-line option `--update-only` on devices with separately imported game assets. Use another full IPA to update devices that use bundled assets. [Mac build and icon instructions in Chinese](docs/BUILD.zh-CN.md)

<a id="windows-11-x64"></a>

#### Windows x64

Download and extract the Windows kit from the table above. Building an IPA on Windows requires the matching template in that kit. Open PowerShell in the folder containing `starduo.cmd`.

```powershell
.\starduo.cmd "D:\SteamLibrary\steamapps\common\Stardew Valley"
```

The result is `output\Stardew-2.4.0.ipa`. The kit checks 11 game program files and 3,561 assets. Repeated runs keep earlier outputs. [Windows instructions in Chinese](docs/WINDOWS.zh-CN.md)

### Build the desktop game

Both desktop games can be built directly from source. Replace the example path with the Steam game folder for your platform. On Windows, a source build downloads its tools on first use. The matching offline kit can also build the desktop game.

| Platform | Run in the project directory | Extract and open |
| --- | --- | --- |
| Intel or Apple silicon Mac | `python3 starduo.py --desktop "$HOME/Library/Application Support/Steam/steamapps/common/Stardew Valley"` | `Stardew-2.4.0-Mac.zip` in Downloads → `Stardew.app` |
| Windows x64 | `.\starduo.cmd --desktop "D:\SteamLibrary\steamapps\common\Stardew Valley"` | `output\Stardew-2.4.0-Windows-x64.zip` → `Stardew\Stardew.exe` |

## Game settings

StarDuo includes external keyboard support on iPhone and iPad, plus mouse and trackpad support on iPad. Use Esc to close menus or hover over an item to see its description. [Keyboard and mouse](#keyboard-and-mouse) · [Frame rate and companion settings (Chinese)](docs/PERFORMANCE-228.zh-CN.md)

The script optimization setting (游戏 → 提前优化脚本) defaults to automatic. When Mods and SDV-Radiance are enabled at app startup, the runtime optimizes scripts on first use to reduce mid-game stalls. Startup may take longer. Choose always on or off to override. Quit and reopen the app after changing this option or Mod selection.

iPhone and iPad builds produced from source on Mac use concurrent major garbage collection to reduce long pauses with many Mods. To compare with the previous collector, prefix the build command with `EnableSGenConc=false`. This setting has no effect on existing Mac and Windows offline templates.

## Keyboard and mouse

In the standalone app, open **设置与模组** (Settings and Mods) first. In the packaged app, use the launcher.

- The updated launcher groups saves, controls and mods under **常用功能** (Shortcuts). **继续上次进度** (Continue) shows the local time of the latest checkpoint when available. Older checkpoints without timestamps still work.
- Tap **Mod 管理** (Manage mods) to open the list. The switch on the right controls loading mods on the next launch. If several mods change the farmhouse kitchen, use **厨房外观** (Kitchen style) at the bottom of the list to select which one takes priority. Restart the game to apply the change.
- Find the iPhone second screen under **操作** (Input) and diagnostic reports under **其他 → 日志与反馈** (Other → Logs and feedback).
- Open **按键设置** (Controls) to switch between **触控布局** (Touch layout) and **手柄映射** (Controller mapping). Switching tabs keeps both layout drafts until you save or discard them. Controller changes take effect immediately and survive discarding the touch layout.
- Swipe up from empty space in either layout preview to reach the settings below. **取消** (Cancel) closes the editor and discards both drafts immediately. Tapping outside the sheet on iPad asks for confirmation only if the layout has changed. Choose **继续编辑** to keep editing.
- Drag a group of buttons in the preview to move it. If groups overlap, use **选择按键** (Select buttons) to pick one. **复位** (Reset) restores only the selected group. **重置当前布局** (Reset this layout) restores all settings for the current orientation. In landscape, LS and RS now sit below the shoulder buttons by default. Custom positions are preserved.
- Open **操作 → 键鼠选项 → 键盘映射** (Input → Keyboard and mouse → Keyboard mapping) to remap keys, even while keyboard support is off. On iPad the mouse button swap has its own switch and is unaffected by a keyboard reset.

Use WASD to move, E or Esc to toggle the menu, and the number row through minus and equals to select a tool. On a keyboard without Esc, press Command and period. On iPad, left-click to use a tool, right-click to interact, hover to see details and scroll to change tools or move through menus. Touch the screen or use a controller to switch back. Keyboard and pointer settings are under 操作. Restart the game after changing them.

Click to transfer items in ordinary chests, or drag to the opposite inventory. Green indicates available space, red indicates a full destination. Drag back to the original slot to cancel. Leaving a shop row stops repeat purchases even if you move back immediately. With menu power saving on, iPad pointer activity restores the configured frame rate within thermal limits. After about one idle second, menus return to 30 FPS. In single-player, an untouched stock inventory or shop with a mouse pointer and no companion screen draws at 20 FPS after 10 seconds. The simulation keeps its normal pace.

Tap a ladder to approach it and go down one floor. Shafts still ask for confirmation. Verified builds of DynamicShader 1.1.0 and SDV-Radiance 2.5.1 use the original lighting in the Mines, Skull Cavern and both entrance halls. Your configured effects resume outside.

With DynamicShader perspective and terrain enabled, StarDuo levels the Oasis storefront and the sand by the door in the Desert and at the Desert Festival. The player camera adjusts at map edges and frames the scene a little tighter when a wide view would expose the edge of the map. Your zoom, perspective strength, depth of field and shadow settings stay unchanged. The “Keep Field of View” setting uses the mod’s own camera. The corrections require a matching shop layout and tiles.

## Playing with two screens

| Feature | How it works |
| --- | --- |
| Touch controls | Tap the ground to run there, a villager to talk, or a tree or rock to select the appropriate tool. With a placeable item such as a chest selected, tap its destination tile to place it. With food or a drink selected, tap your farmer to open the confirmation prompt. Pinch to zoom. The control settings let you resize the left stick’s inner walking zone. |
| App settings | Build 202 uses Simplified Chinese for the settings interface. The game language is selected separately. The frame-rate counter defaults to off and can be enabled under 游戏 → 画面与帧率 → 显示帧率 in the 2.5.0 test build or 游戏 → 显示帧率 in 2.4.0. |
| Controller layout | Starting with build 201, touch controls, the second screen, and controllers connected to an iPhone or iPad default to the Xbox layout (A below, B right, X left, Y above). Existing custom controller bindings carry over. Open **按键设置 → 手柄映射** in the launcher or **手柄按键映射** in the in-game controls menu to reassign or unbind a button, or restore the Xbox defaults. Choosing an assigned button swaps the two bindings. Changes take effect immediately and persist after a restart. If the controller is paired to an iPhone acting as the second screen, open its connection menu in the lower left. |
| Backpack and chests | Keep the backpack open while moving your farmer with the stick. Drag items to swap slots, split a stack in half, merge matching stacks or organize the inventory. Open a chest to transfer items, fill existing stacks or sort its contents on the second screen. |
| Map, calendar and dialogue | Look up the map, calendar, social page, quest journal and skills. Tap empty space during a conversation to advance one line. Tap a specific answer when choices appear. After checking the map, return to the same line of dialogue. |
| Crafting and offline guide | Open crafting from the backpack to see learned recipes, check ingredients and craft an item. Look up a selected item’s sources, uses, recipes and related quests, or open a villager’s entry from the social page. The builder generates the guide from your local game data and bundles it with the app for offline use. |
| Landscape toolbar | The game fills the landscape view. On-screen controls can be hidden manually. On a standard iPhone, the toolbar stays in its original position at 1.2× size. Tap to select a slot, drag to reorder, or drag an item out to drop it. On iPad, the toolbar scales to the available space and its bottom edge lines up with the energy bar when docked below the game. The date, money, health and energy displays sit near the right edge. |
| Mobile mods | Open **Mod管理** in settings. Selected mods come first. Search by name, unique ID or Nexus number. Turn on mods in settings and restart to load your selection. [Importing and updating](#mod-update) |
| Bundled frameworks | Both builders let you choose Content Patcher 2.9.1, SpaceCore 1.28.4 and Generic Mod Config Menu 1.16.0. The Windows command accepts `--with-frameworks` to include all three. The Mac source command selects all three by default. Freshly seeded frameworks start disabled. Importing or enabling a mod selects its required dependencies and content-pack framework, including transitive dependencies. Optional dependencies can be enabled manually. Additional frameworks can be imported. |
| iPad game UI | From build 209, inventory, shops, quests, the HUD and mods that use the game's menus have a slightly smaller default size. The reduction reaches 10% in full-screen landscape and tapers in portrait split view and small windows. You can adjust UI scale in the game options independently of world zoom. |
| Touch shortcuts | Import and enable VirtualKeyboard 1.1.0 in the app settings. After restarting, tap the keyboard at the top left to show or hide your shortcuts. The game remembers your choice. iPad uses larger icons and letter keys. Tap Add to bind a key, or Edit to move and delete keys. With Chests Anywhere, tap the background outside the chest and inventory panels to close storage. [Author’s download page](https://github.com/SourceZh/VirtualKeyboard/releases/tag/V1.1.0) |

### Moving objects

Import and enable [Let's Move It #20943](https://www.nexusmods.com/stardewvalley/mods/20943) 0.7.1, then restart. Use the 2.4.0 Windows kit for these controls.

- **Touch** — In a single-player game, open Control settings → Move items → Start moving. The second screen also has More → Move items. Both shortcuts appear when the mod loads. Drag an item and release on a green tile. You can also tap the item, tap its destination to preview, then tap that destination again to place. Turn on repeat to select another object right away.
- **Box selection** — Drag a rectangle or tap two opposite corners. Move the selection by dragging it or by tapping the destination twice. Check the preview first. Selections can cover up to 2,048 tiles.
- **Copy** — Keeps the original. The Mod decides which properties are copied. Use move to keep chest contents or a running machine intact. A copy of an ordinary machine that requires extra supplies, such as a furnace, stays empty so its output is never fed back in as a new input. Use selection history to pick a previously selected area on the same map.
- **Controller** — Press both sticks together to enter or exit. Move with the left stick or D-pad. Press A to pick or place, B to cancel, LB to toggle box selection, RB to toggle copy, Y to toggle repeat and X to undo.
- **Undo** — In Move items, Undo last move restores the previous positions of one or more ordinary objects, chests or machines on the same map. Each item must still be at its destination and its original tile must be available. Copies cannot be undone.
- **iPad keyboard and mouse** — With the Mod defaults, hold left Option or Alt and left-click to select. Release the modifier and left-click to place. Esc cancels. Right Option toggles the selection history.

Touch and controller support single-player moves on the same map. These controls never force a placement or move characters. The initial settings follow the Mod. Temporary switches leave the desktop configuration unchanged.

### Checking mods and recovering from startup failures

The mod manager flags missing dependencies, some missing files and known conflicts. Conditional or token-based assets are checked by the game at runtime. A clean list does not guarantee compatibility.

If two active Content Patcher packs unconditionally load the same whole asset, the manager flags a possible conflict. Try each separately and restart to compare.

Selecting Skill Rings 2.2.10, Boomerangs 2.2, Diagonal Sprinkler 1.0.0 or Craftable Diagonal Floors 0.9.1 also selects the matching content pack if installed. Import missing companions from the author's release. Opening the app alone keeps your selections for these packs.

If one selected mod has a clear load failure and still matches the recorded version, recovery offers a shortcut to review and disable it. The failure may be unrelated to the interruption. You can undo the last disable action while the catalog and selections are unchanged.

The manual startup diagnostics button has been removed from Mod Management. If startup fails, open the mod details on the automatic recovery screen. Choose Disable to review dependent mods before confirming. The files stay on your device and the change takes effect on restart. Back up your farm and test on a copy before disabling mods that add items or maps.

<a id="mod-update"></a>

### Importing and updating mods

Use an IPA built with 2.4.0. Open **Mod管理** before starting the game.

**Batch imports from build 287 onward.** After Files returns your selection, Stardew shows progress and the current file. A read that makes no progress for 30 seconds is skipped. Tap **取消导入** to stop and keep completed imports, then **重试** to choose failed or unfinished items. Find the latest report in **Files → Stardew → Mod导入诊断.txt**. If Files is still waiting for a cloud download, save the files locally first.

1. Before starting the game, open **Mod管理 → 可更新**. An arrow points from the installed version to the newer numeric release SMAPI reported. Expand a mod with a Nexus ID to visit its Files page and download the desired version.
2. Tap **导入/更新**. Select a ZIP or enter the extracted folder containing `manifest.json` and tap Open. To mix types, open the parent folder and select the items together.
3. Check the summary. A matching `UniqueID` with a newer numeric release replaces the previous package. Equal and older versions are normally skipped. [Three specific mods](RELEASES/2.3.3.md) can supply missing files without replacing the installed code. Pending deletions and ambiguous or prerelease versions are skipped. **批量操作 → 仅导入未安装的 Mod** only adds missing mods.
4. The previous selection, root `config.json` and Fashion Sense’s `Data/Outfits.json` carry over. Dependencies and conflicts still apply. Back up other custom files and saves separately. Verify the load status after startup.

Only numeric updates reported by SMAPI during the current or previous session are listed. An empty list can also mean a mod was disabled, the check was offline or it has not finished yet. The manager makes no extra network requests. You can still import a newer release manually.

In-game imports and automatic Files imports still skip existing IDs. If the update option is missing after playing, save and fully restart the app. Fashion Sense #9969 has targeted support for the verified 7.5.0 and 7.6.0 assemblies. Install a matching appearance pack such as Grian Fashion to add styles.

### Importing desktop mods from Cinderbox

Choose the `StardewValley/desktop/Mods` folder from [Cinderbox](https://github.com/Ekyso/Cinderbox/wiki) or a ZIP containing those extracted PC mods. When importing a profile backup, Stardew skips game files, saves, the mobile profile and Android components. To keep all installed versions, use **批量操作 → 仅导入未安装的 Mod**. Restart and check the actual load state in Mod management. APK files and Android libraries cannot run on iOS. Use the separate save importer for a farm from `desktop/Saves`.

## Manage saves and mods in Files

Starting with build 206, open Stardew once, then go to **Files → On My iPad (or On My iPhone) → Stardew**.

- **Saves** contains your actual overnight saves. Paste the entire unzipped `FarmerName_number` folder, then open **Load** on the game title screen. Existing farms and future overnight saves appear here too. If names conflict on the first upgrade, the farm already in use stays active and the incoming copy is kept in the sibling `存档冲突` folder.
- **Mods** accepts ZIPs and unpacked mod folders. Return to Stardew or open the mod manager to import them. Results appear in `Mods/导入结果.txt`. After import, the original moves into `Mods/已导入` and can be removed. Enable or remove installed mods in the manager. Enabled mods load on the next game launch.

### Steam Cloud saves in local test build 2.5.0 (338)

- Open **存档中心 → Steam 云存档** in a newly packaged iOS app, or verify the game files in the standalone app and tap the cloud to the left of the question mark in the bottom-right corner. Close the game on your computer and wait for Steam to finish syncing. Compare one farm, confirm a transfer or enable uploads after overnight saves for this session.
- In builds with SD-203, select a farm marked **可修复** to preview a missing `SaveGameInfo` reconstructed from the Steam save. Check the date and gold before confirming each farm. Only the missing file is uploaded. After verifying both files from Steam, the app downloads a local copy if the slot is empty.
- Steam transfers only the main farm save and `SaveGameInfo`. For modded farms, tap **Mod 管理** to install the required mods or select them in the desktop builder. The switch on the same row controls whether selected mods load next time. Check mod versions, settings and enabled mods on both devices before loading the farm.

See the [sync and recovery guide in Chinese](docs/STEAM-CLOUD.md). Public build 2.4.0 supports manual import below.

### Import a Steam or App Store farm through the Save Center

1. Sleep in the original game to save overnight. For Steam, copy the farmer folder ending in an underscore and a number into Files on your iPhone or iPad. Extract it first if you received a ZIP. App Store farms are under **On My iPhone** or **On My iPad → Stardew Valley**.
2. Go to **Stardew → 存档中心 (Save Center)** and tap **导入存档 (Import Save)**, labeled **导入农场文件夹** in the public 2.4.0 release. Enter one farmer folder and tap **Open**. The folder should contain the main save file, named after the folder, and `SaveGameInfo`.
3. Return to the Stardew home screen, choose **立即开始 (Start)**, then **Load** on the game title screen and select your farm.

The import copies your last overnight save. The original stays in place. If the destination already has a farm with the same folder name, it keeps that farm and shows a message. The importer accepts compatible saves through game content version 1.6.15.

### Map boundary checks and repair on load (development branch SD-206)

After a save or checkpoint loads, StarDuo checks the loaded maps for out-of-bounds farmhouses, doors, buildings and characters. The warning gives a count and one example per category, with the map dimensions. Tile coordinates start at zero, so column 80 is outside an 80-tile-wide map.

- **Leave unchanged** keeps everything in place. If a map mod is missing, restore the original mod and its settings before reloading.
- **Back up and repair** copies and verifies the local save first. If the backup fails, nothing moves. Otherwise the farmhouse, other buildings and characters move in that order to the nearest available tiles on their own maps. Objects without a safe destination stay in place. Check the results, then save as usual. Repair does not immediately overwrite the save.

Each backup has its own folder under `MapRepairBackups` beside `Saves`. On iPhone or iPad, open the Stardew folder in Files. To restore an overnight save, exit the game, move the current farm folder somewhere safe, then copy the entire farm folder from the backup's `Saves` directory into the game's `Saves`. A resumed checkpoint is also backed up in its own `Checkpoint` folder.

Multiplayer sessions only show warnings. Map-defined entrances without a movable building and buildings under construction or upgrade need separate attention. The check does not test path connectivity or change map mods or NPC schedules.

## Pairing a second screen or playing co-op

**Use an iPhone as a second screen.** Connect both devices to the same local network. Enter the game on the iPad, or press **F8** in the Mac or Windows game to display the pairing code. On the iPhone, open Stardew, choose **Second screen**, select the host and enter the six-digit code when prompted. Choose the saved host on later visits. Both screens control the same farmer.

**Play on a farm together.** Each player launches the game. One hosts a farm through the game’s co-op menu and the other joins with a separate farmer. An earlier PC-core build was checked with a Mac host app and a Duo simulator taking turns hosting. Both ends saw two players. Farm co-op between the 2.4.0 Mac app and a physical iOS device, including rejoining after locking the device, still awaits verification.

## Devices and verification

| Device | Requirements and layout |
| --- | --- |
| iPhone | The app targets iOS 18.0 or later. Standard iPhones use landscape for both the game and second-screen mode. |
| iPad | The app targets iPadOS 18.0 or later. Landscape uses the whole screen. Portrait divides it equally between the game and the touch panel. An iPad can also host an iPhone second screen. |
| iPhone Duo | Uses the same IPA. The unfolded device supports the half-and-half portrait layout and landscape. The unfolded layout has been checked in a Duo simulator. |
| Mac | The universal builder runs on macOS 15 or later on Intel and Apple silicon. Only source IPA builds require [a matching Xcode](docs/BUILD.zh-CN.md#source-build). The desktop app targets macOS 12.0 or later. Running the Steam x64 game on Apple silicon requires Rosetta. |
| Windows | Windows 10 or 11 x64 on Intel or AMD. The same kit builds a Windows desktop game and an IPA. |

The iPhone 12 and iPad (10th generation) are examples that meet the OS requirement. Apple lists other compatible models in its support guides. [iOS 18 models](https://support.apple.com/en-us/104985) · [iPadOS 18 models](https://support.apple.com/en-us/104986)

Earlier builds were paired using a physical iPad as the host and an iPhone 17 as its second screen. Windows IPA packaging was previously run under x64 emulation on Windows 11 ARM64. Testing on physical Intel and AMD PCs is pending. The build 178 Mac x64 tools were exercised under Rosetta with Xcode 27.2 linking the IPA. An end-to-end build on a physical Intel Mac with Xcode 26.3 is still unverified.

## Credits and project scope

StarDuo’s Apple host and parts of its touch interface use code from nxnative. SV3DS inspired the dual-screen interaction. [nxnative](https://github.com/seedds/nxnative) · [SV3DS](https://github.com/gonzalo-araoz/SV3DS-releases)

StarDuo is an independent fan project with no official affiliation with ConcernedApe, Nintendo or Valve. The game, its assets and trademarks belong to their respective owners. The open-source licenses cover the corresponding project code and components. Redistributing game assets or modified game binaries requires separate rights to do so. [Component licenses and notices](LICENSES.txt)

GitHub hosts the adaptation source, build instructions, checksums, offline builders for Mac and Windows. Use Steam game files you have the right to use and build your packages locally. Keep game files, extracted assets, the generated guide, saves, pairing data and signing certificates on your computer. Please do not share or request game files, keys or unauthorized download links in this repository.

If a file or release page appears to infringe your copyright or trademark, identify the content and include the page link in a report to GitHub. [GitHub copyright and trademark reporting](https://docs.github.com/en/site-policy/content-removal-policies/submitting-content-removal-requests)
