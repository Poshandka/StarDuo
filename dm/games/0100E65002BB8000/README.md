# Stardew Valley (0100E65002BB8000)

StarDuo 1.0 targets Switch update 1.6.15.13 (v1310720, SDK 20.5.27).
MonoGame uses NVN and XACT audio on this build. See the [public source guide](../../../PUBLIC-SOURCE.md)
for build inputs, setup and validation limits.

## What it needs

The [profile](game.tsv) describes a 4 GB guest address layout without Horizon
virtual address memory, the verified NSO build IDs and the XACT wave-bank
marker. The NVN translation pipeline handles 65 shader variants from the
MonoGame effects in the game module and one compressed XNB effect. Game files
and generated shader libraries are external build inputs.

## Local Stardew Duo adaptation (2026-11-05)

[The build-gated module](stardew_duo.cpp) reads verified live guest state.
It can decode the game's original menu, item, map and font data from the
player's RomFS. Other game builds cannot use the verified addresses. UI actions
requiring the original game code go through a checked main-thread queue.

### Pixel menu and live-frame borders (2026-11-05)

The upper screen uses the original expanded camera viewport; the render path
does not mirror or blur the scene to fill the edges. Small maps can still show
their original surrounding void. Native fade opacity covers the expanded scene
while loading and during location changes.

### Interactive companion expansion (2026-11-05)

The companion reads live inventory, skills, calendar, map, quests and villagers.
It uses original drawing and action handlers where supported. Direct world
edits such as furniture tools and helper actions are restricted to single play.

### Simulator gameplay (2026-11-05)

The native host runs the game in an arm64 iOS Simulator. The simulator uses
the classic Metal path; its shader resources differ from those of the device
IPA. Game files and a disposable farm were used for local gameplay validation.

## Local native-port multiplayer (2026-11-05)

Set DM_LDN=1 on both clients, then use Co-op → Local communication.
The opt-in transport uses Bonjour discovery and the original local co-op flow.
Both peers need the same Switch build and compatible StarDuo transport.
A same-Mac native host and iOS Simulator completed farm admission and
replicated player actions in both directions. The host owns the farm save.
The iOS client leaves cleanly before suspension. After returning, use
the original menu to join again; no automatic reconnection is promised.
Physical-device Wi-Fi and lock/wake behavior remain unverified.

### Passive inventory through the original renderer (2026-11-06)

An independent target can show inventory state without pausing the main game.
The latest companion uses compact tools for common bag and storage actions,
while the main X menu still opens the original expanded menu.

### Full-canvas landscape (2026-11-07)

The game and HUD adapt to the full landscape canvas. Portrait retains a 50/50
split. The HUD uses safe viewport geometry while the world keeps its own
zoom. The startup fade and Collections tab position follow those same bounds.

### Stable companion taps and adjustable stick caps (2026-11-07)

Frames and touch hit regions follow the currently visible companion state.
Controller geometry and gameplay touch use the same transforms.

### Adjustable slow-walk boundary (2026-11-07)

The touch layout editor sets the inner radius of the left stick's slow-walk
region. The visible inner ring and the controller's input curve share it.

### Independent portrait browsing and dialogue (2026-11-07)

Browsing the companion does not pause the main screen. Dialogue uses
game-owned portraits and names. Each press or tap confirms one dialogue step.

### Live journal, crafting and inventory (2026-11-07)

The companion can read tasks, show recipes and work with inventory while the
game continues. Storage operations are checked against the active container and
the latest inventory state. The game's menu retains its own pause rules.

### Compact workbench and world touch

The compact inventory and chest view support drag, split, merge and sort.
Tapping a world tile requests normal movement or an interaction; reachable
actions can choose a suitable tool the player already carries.

### Continuous zoom and companion notebook

Pinch changes the live camera scale without interrupting an active movement
request. The overview map fits its original bounds and shows the local player.

### Companion encyclopedia

The offline catalog is generated from the player's matching Content directory.
The [generator](../../../scripts/build_stardew_wiki.mjs) reads tables through a
pinned xnb-js checkout, indexes item sources and uses, and makes links in both
directions between recipes, items and applicable tasks. The local catalog
opened in the 1.6.44 Duo simulator without an import step. It is embedded
in a local build using DM_STARDEW_WIKI; no data archive is distributed.
