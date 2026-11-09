# Working on StarDuo

- Start with the [build guide](docs/BUILD.zh-CN.md), [public source notes](PUBLIC-SOURCE.md) and [Stardew profile](dm/games/0100E65002BB8000/README.md). The [development guide](docs/development.md) and [subsystem references](docs/reference/README.md) describe the shared nxnative host.
- Use `GAME=0100E65002BB8000` for the Mac and iOS build. The metadata under `tests/fixtures` is for asset-free regression tests. Normal builds discover only the Stardew profile.
- Gate all guest offsets and patches on a verified build ID. Keep guest menu actions on the guest thread and keep rendering and input geometry in agreement.
- Keep game files, keys, private saves, generated catalogs, shader libraries, signing material and local validation records outside the source tree. Do not print key values. Preserve component licenses.
- Run the relevant local checks documented in [development](docs/development.md#continuous-integration) and use the unsigned synthetic iOS build to verify source packaging. It exercises the link without opening or running game data.
