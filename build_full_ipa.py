#!/usr/bin/env python3
"""Build one complete IPA from a supported local Steam game and prepared dependencies.

Dependency bootstrapping is deliberately explicit: this command validates the real
game preparation/build/package chain, not a fresh-machine installation workflow.
"""

import argparse
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time

from package_full_ipa import digest, package
from scripts.local_toolchain import mac_toolchain


ROOT = Path(__file__).resolve().parent
SUPPORTED_SHA256 = '8937c582cad1c1127017944778c4102467bf299aea44869491f28ab0ec84cd73'
RUNTIME_NAMES = ('BmFont.dll', 'GalaxyCSharp.dll', 'Lidgren.Network.dll', 'StardewValley.GameData.dll',
                 'Steamworks.NET.dll', 'System.Data.HashFunction.Core.dll',
                 'System.Data.HashFunction.Interfaces.dll', 'System.Data.HashFunction.xxHash.dll', 'xTile.dll')


def find_game(requested):
    root = requested.resolve()
    candidates = [root / 'MacOS', root / 'Contents/MacOS', root]
    candidates += [p / 'Contents/MacOS' for p in sorted(root.glob('*.app'))]
    for game in candidates:
        content = game.parent / 'Resources/Content'
        if (game / 'Stardew Valley.dll').is_file() and (content / 'Maps/Farm.xnb').is_file():
            return game, content.resolve()
    raise ValueError('Select a supported macOS Steam installation, its .app, or its Contents directory')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--game', type=Path, required=True)
    parser.add_argument('--dependencies', type=Path, required=True, help='Prepared pinned build dependencies; not a generated IPA')
    parser.add_argument('--work-dir', type=Path, required=True, help='A new private directory outside the source checkout')
    parser.add_argument('--output', type=Path)
    parser.add_argument('--dotnet', type=Path)
    parser.add_argument('--ui-source', type=Path, help='Reconstructed shared UI source')
    parser.add_argument('--launcher-assets', type=Path, help='Original launcher icon, asset catalog, settings and translations')
    parser.add_argument('--monogame-assembly', type=Path, help='Patched framework with current hosted input support')
    parser.add_argument('--version', default=(ROOT/'VERSION').read_text().strip())
    parser.add_argument('--build-number', type=int, default=int((ROOT/'APP_BUILD').read_text()))
    parser.add_argument('--build-simulator', action='store_true', help='Also compile a matching simulator app for validation')
    target = parser.add_mutually_exclusive_group()
    target.add_argument('--standalone', action='store_true', help='Build the universal on-device Steam and local import app without the game payload')
    target.add_argument('--windows-kit', action='store_true', help='Produce a Windows x64 kit with a portable device host')
    parser.add_argument('--windows10-compat', action='store_true', help='Use the Windows 10 compatibility launcher with --windows-kit')
    target.add_argument('--update-only', action='store_true', help='Reuse the game resources already installed on the device')
    parser.add_argument('--aot-profile', choices=('game','bcl','all'), help='iOS compilation profile (default: bcl for portable kits, game otherwise)')
    args = parser.parse_args()
    if args.aot_profile is None:
        args.aot_profile = 'bcl' if args.windows_kit or args.standalone else 'game'
    if args.standalone and args.aot_profile != 'bcl':
        parser.error('The on-device target requires the bcl profile.')
    if args.windows_kit and args.aot_profile == 'all':
        parser.error('Portable Windows kits support --aot-profile game or bcl')
    if args.windows10_compat and not args.windows_kit:
        parser.error('--windows10-compat requires --windows-kit')
    if args.windows_kit and args.build_simulator:
        parser.error('The Windows kit requires a device host.')
    from scripts.build_identity import STAMP, build_stamp, validate_identity, validate_info
    import plistlib
    identity = build_stamp('template' if args.windows_kit else 'mac-source')
    if (args.version, str(args.build_number)) != (identity['version'], identity['build']):
        parser.error('Release and build must match VERSION and APP_BUILD.')
    deps, work = args.dependencies.resolve(), args.work_dir.resolve()
    ui = (args.ui_source or deps/'ui').resolve()
    game, content = find_game(args.game)
    if work.exists() or work.is_relative_to(ROOT) or work.is_relative_to(game.parent) or work.is_relative_to(deps) or deps.is_relative_to(work):
        raise ValueError('Use a new private work directory outside the source, game, and dependency directories')
    platform = 'Windows10' if args.windows10_compat else 'Windows'
    filename = f'StarDuo-{args.version}-{platform}-x64.zip' if args.windows_kit else f'StarDuo-PC-{args.version}-Full-Universal-unsigned.ipa'
    if args.standalone:
        filename=f'Stardew-{args.version}-Standalone.ipa'
    if args.update_only:
        filename=f'Stardew-{args.version}-Update-unsigned.ipa'
    output = (args.output or work / 'Delivery' / filename).resolve()
    if output.exists() or output.is_relative_to(ROOT) or output.is_relative_to(game.parent):
        raise ValueError('Use a new output path outside the source and Steam installation')
    original_hash = digest(game / 'Stardew Valley.dll')
    if original_hash != SUPPORTED_SHA256:
        raise ValueError('Unsupported game core. This build currently validates macOS Steam 1.6.15.24356 only')
    host = mac_toolchain()
    dotnet = (args.dotnet or deps / 'toolchain' / ('dotnet-' + host.dotnet) / 'dotnet').resolve()
    launcher_assets = (args.launcher_assets or deps / 'RuntimeBundle/LauncherAssets').resolve()
    framework = (args.monogame_assembly or deps / 'ConcernedApe-MonoGame-88e9a3dfbf24/Artifacts/MonoGame.Framework/iOS/Release/MonoGame.Framework.dll').resolve()
    required = [dotnet, ui / 'dm/ios/Sources/zh-Hans.lproj/Companion.strings',
                launcher_assets / 'Assets.car', launcher_assets / 'AppIcon60x60@2x.png',
                launcher_assets / 'AppIcon76x76@2x~ipad.png', launcher_assets / 'dm/launcher.json',
                framework, deps/'RuntimeBundle/stardew-wiki.json',
                deps / 'ANGLE-a92df08/libEGL.xcframework', deps / 'ANGLE-a92df08/libGLESv2.xcframework',
                deps / 'RuntimeBundle/GameRuntime/StardewModdingAPI.dll',
                deps / 'RuntimeBundle/GameRuntime/smapi-internal/0Harmony.dll']
    missing = [str(p) for p in required if not p.exists()]
    if missing:
        raise FileNotFoundError('Prepared dependencies are missing:\n' + '\n'.join(missing))
    framework_bytes = framework.read_bytes()
    if b'get_HostedVibrationSupported' not in framework_bytes:
        raise ValueError('The selected iOS MonoGame build needs the controller vibration changes in patches/monogame-ios.patch.')
    if b'get_HostedPendingInputCount' not in framework_bytes or b'HostedStateFilter' not in framework_bytes:
        raise ValueError('Rebuild MonoGame with the current patch, or select it with --monogame-assembly. The older input queue delays joystick movement.')
    work.mkdir(parents=True)
    logs = work / 'Logs'
    logs.mkdir()
    env = {**os.environ, 'StarDuoIosSdkVersion': host.ios,
           'DOTNET_ROOT': str(dotnet.parent), 'STARDUO_DOTNET_ROOT': str(dotnet.parent),
           'DOTNET_CLI_TELEMETRY_OPTOUT': '1', 'DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE': 'true'}
    report = {'buildIdentity': identity, 'aotProfile': args.aot_profile, 'startedUtc': datetime.now(timezone.utc).isoformat(), 'gameDirectory': str(game),
              'steamOriginalSHA256': original_hash, 'preparedDependencies': str(deps),
              'frameworkAssembly': str(framework), 'frameworkSHA256': digest(framework),
              'freshMachineBootstrapTested': False, 'physicalDeviceTested': False, 'steps': []}
    report_path = work / 'full-build-verification.json'

    def run(name, command):
        print(json.dumps({'step': name, 'status': 'running'}), flush=True)
        started = time.monotonic()
        log = logs / (name + '.log')
        with log.open('w') as stream:
            result = subprocess.run([str(x) for x in command], cwd=ROOT, env=env, stdout=stream, stderr=subprocess.STDOUT)
        report['steps'].append({'step': name, 'exitCode': result.returncode,
                                'seconds': round(time.monotonic() - started, 2), 'log': str(log)})
        report_path.write_text(json.dumps(report, indent=2) + '\n')
        if result.returncode:
            raise RuntimeError(f'{name} failed; see {log}')
        print(json.dumps(report['steps'][-1]), flush=True)

    try:
        inputs = work / 'GameInputs'
        inputs.mkdir()
        for name in (*RUNTIME_NAMES, 'Stardew Valley.dll', 'MonoGame.Framework.dll', 'TextCopy.dll'):
            shutil.copy2(game / name, inputs / name)
        tools = work / 'Tools'
        run('build-preparation-tool', [dotnet, 'build', ROOT / 'AssemblyPreparation/AssemblyPreparation.csproj',
            '-c', 'Release', '--nologo', '-p:StarDuoPrivateBuildRoot=' + str(tools)])
        preparation = tools / 'bin/AssemblyPreparation/Release/net10.0/AssemblyPreparation.dll'
        prepared = work / 'PreparedGame'
        prepared.mkdir()
        instrumented = prepared / 'instrumented.dll'
        run('prepare-original-game', [dotnet, preparation, 'instrument', inputs / 'Stardew Valley.dll', instrumented])
        report['debrisSites'] = json.loads((logs / 'prepare-original-game.log').read_text())['debrisSites']
        serializers = work / 'Serializers'
        run('generate-save-serializers', [sys.executable, ROOT / 'prepare_xml_startup.py', '--game-inputs', inputs, '--output', serializers])
        xml_serializers = serializers / 'bin/Release/net10.0/StarDuo.GameXmlSerializers.dll'
        if not (args.windows_kit or args.standalone):
            shutil.copy2(xml_serializers, prepared)
        run('wire-save-serializers', [dotnet, preparation, 'prepared-xml', instrumented, prepared / 'Stardew Valley.dll'])
        prepared_framework = prepared / 'MonoGame.Framework.dll'
        run('prepare-rendering-framework', [dotnet, preparation, 'render-hooks', framework, prepared_framework])
        report['audioSites'] = json.loads((logs / 'prepare-rendering-framework.log').read_text())['audioSites']
        # Both host references and the installed runtime use this private staging copy.
        run('prepare-garden-pot-rules', [dotnet, preparation, 'data-hooks', game / 'StardewValley.GameData.dll',
                                          inputs / 'StardewValley.GameData.dll'])
        # Both the on-device verifier and the offline assistants run
        # portable-tile-hooks on the owner's xTile. Neither can assume a
        # source-paired helper. Mobile optionally detects IPlainTile at runtime.
        pair_tiles = (not (args.windows_kit or args.standalone) and os.environ.get('STARDUO_STOCK_TMX') != '1'
                      and os.environ.get('STARDUO_EAGER_TMX') != '1')
        tile_mode = 'tmx-tile-hooks' if pair_tiles else 'render-hooks'
        run('prepare-tile-rendering', [dotnet, preparation, tile_mode, game / 'xTile.dll', inputs / 'xTile.dll'])
        run('extract-public-signing-identity', [dotnet, preparation, 'public-key', inputs / 'TextCopy.dll', inputs / 'TextCopy.publickey'])
        prepared_hash = digest(prepared / 'Stardew Valley.dll')
        (prepared / 'CompiledCore.json').write_text(json.dumps({'preparedSHA256': prepared_hash}, indent=2))
        runtime = work / 'RuntimeBundle'
        runtime_source = deps / 'RuntimeBundle'
        game_runtime = runtime / 'GameRuntime'
        game_runtime.mkdir(parents=True)
        shutil.copytree(runtime_source/'GameRuntime/smapi-internal', game_runtime/'smapi-internal')
        tmx = runtime_source/'GameRuntime/smapi-internal/TMXTile.dll'
        if tmx.is_file() and os.environ.get('STARDUO_STOCK_TMX') != '1':
            lookup = 'mobile-tmx-lookup' if args.standalone and os.environ.get('STARDUO_EAGER_TMX') != '1' else 'tmx-lookup'
            run('prepare-tmx-static-lookup', [dotnet, preparation, lookup, tmx,
                game_runtime/'smapi-internal/TMXTile.dll', *([inputs / 'xTile.dll'] if pair_tiles else [])])
        smapi_input = inputs/'StardewModdingAPI.dll'
        shutil.copy2(runtime_source/'GameRuntime/StardewModdingAPI.dll', smapi_input)
        run('prepare-smapi-content-hooks', [dotnet, preparation, 'smapi-hooks', smapi_input,
            game_runtime/'StardewModdingAPI.dll'])
        from Mobile import build as mobile
        report['steamCloudSource'] = mobile.MADEIRA
        if args.standalone:
            steam_source = mobile.stage(work, content, framework, prepared_framework, preparation, dotnet, run)
            report['mobile'] = {'steamSource': mobile.MADEIRA, 'embeddedContent': False,
                                'contentIndex': digest(work/'Mobile/Content.sha256')}
        else:
            (work/'Mobile').mkdir(exist_ok=True)
            steam_source = mobile.stage_steam(work/'Mobile')
            shutil.copy2(xml_serializers, game_runtime)
        shutil.copy2(runtime_source/'stardew-wiki.json', runtime)
        for name in ('ModSeed.zip', 'ModSeed-GMCM.zip'):
            if (runtime_source/name).is_file():
                shutil.copy2(runtime_source/name, runtime/name)
        shutil.copytree(launcher_assets, runtime / 'LauncherAssets', dirs_exist_ok=True)
        records = []
        if not (args.windows_kit or args.standalone):
            for name in RUNTIME_NAMES:
                shutil.copy2(inputs / name, runtime / 'GameRuntime' / name)
            shutil.copy2(prepared / 'Stardew Valley.dll', runtime / 'GameRuntime/Stardew Valley.dll')
            run('extract-source-symbols', [dotnet, preparation, 'source-symbols', inputs / 'Stardew Valley.dll',
                game_runtime / 'SourceSymbols/Stardew Valley.pe'])
        if not (args.windows_kit or args.standalone or args.update_only):
            for source in sorted(content.rglob('*')):
                relative = source.relative_to(content)
                if any(part.startswith('.') for part in relative.parts):
                    continue
                if source.is_symlink():
                    raise ValueError(f'Unexpected resource symlink: {relative}')
                if not source.is_file():
                    continue
                target = runtime / 'GameRuntime/Content' / relative
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(source, target)
                checksum = digest(source)
                if digest(target) != checksum:
                    raise ValueError(f'Resource copy verification failed: {relative}')
                records.append({'path': 'Content/' + relative.as_posix(), 'bytes': source.stat().st_size, 'sha256': checksum})
            manifest = {'format': 'starduo-full-ipa', 'gameVersion': '1.6.15.24356',
                        'originalGameSHA256': original_hash, 'preparedGameSHA256': prepared_hash,
                        'resourcesSeparate': False, 'contentFiles': records}
            (runtime / 'StarDuoFullPackage.json').write_text(json.dumps(manifest, indent=2) + '\n')
        report['contentFileCount'] = len(records)
        report['preparedGameSHA256'] = prepared_hash
        print(json.dumps({'step': 'stage-steam-content', 'files': len(records), 'separateArchivesCreated': 0}), flush=True)
        # Existing AOT cache validation invokes this metadata-only tool with --no-build.
        run('build-metadata-tool', [dotnet, 'build', ROOT / 'GameApiInspect/GameApiInspect.csproj', '--nologo'])
        apps = {}
        rids = ['ios-arm64'] + (['iossimulator-' + host.arch] if args.build_simulator else [])
        for rid in rids:
            native_command = [sys.executable, ROOT / 'build_native_ui.py', '--dependencies', deps,
                '--ui-source', ui, '--output-root', work / 'NativeUI']
            if rid == 'ios-arm64':
                native_command.append('--device')
                if not args.windows_kit:
                    native_command.append('--mono-gc-trace')
            run('build-native-ui-' + rid, native_command)
            build_root = work / 'Builds' / rid
            verb = 'build' if rid.startswith('iossimulator-') else 'publish'
            # On the portable BCL profile LLVM optimizes only the public AOT modules
            # (including MonoGame's rendering kernels). The owner's game stays IL.
            optimize_device_core = rid == 'ios-arm64' and (not args.windows_kit or args.aot_profile == 'bcl')
            report.setdefault('llvmByRuntime', {})[rid] = optimize_device_core
            command = [dotnet, verb, ROOT / 'PcCoreHost/PcCoreHost.csproj', '-c', 'Release', '-r', rid,
                '--nologo', '-p:StarDuoAotProfile=' + args.aot_profile, '-p:PrecompilePcCore=true', '-p:UseStarDuoNativeUI=true', '-p:BundlePrivateRuntime=true',
                *(['-p:PortablePcHost=true'] if args.windows_kit else []),
                '-p:ApplicationDisplayVersion=' + args.version,
                '-p:ApplicationVersion=' + str(args.build_number),
                '-p:StarDuoPrivateBuildRoot=' + str(build_root), '-p:PcPrivateInputs=' + str(work),
                '-p:StarDuoAssemblyPreparation=' + str(preparation),
                '-p:StarDuoDependencyRoot=' + str(deps), '-p:StarDuoUISourceRoot=' + str(ui),
                '-p:StarDuoMonoGameAssembly=' + str(prepared_framework),
                '-p:StarDuoNativeUIRoot=' + str(work / 'NativeUI'),
                '-p:AssemblyOriginatorKeyFile=' + str(inputs / 'TextCopy.publickey'),
                '-p:EnableCodeSigning=false', '-p:CodesignKey=', '-p:CodesignProvision=',
                '-p:TrimmerRemoveSymbols=true', '-p:DebugType=none', '-p:DebugSymbols=false',
                '-p:MtouchUseLlvm=' + ('true' if optimize_device_core else 'false'),
                '-p:BuildIpa=false', '-p:ArchiveOnBuild=false']
            sdk = 'iphoneos' if rid == 'ios-arm64' else 'iphonesimulator'
            if args.standalone:
                command += mobile.arguments(work, framework, sdk, steam_source, run)
            else:
                run('steam-cloud-' + sdk, ['/bin/bash', mobile.ROOT/'native.sh', sdk, steam_source, work/'Mobile', 'cloud'])
            run('compile-' + rid, command)
            target_framework = 'net10.0-ios' + host.ios
            app = build_root / 'bin/PcCoreHost/Release' / target_framework / rid / 'PcCoreHost.app'
            # Both hosts ship the same pinned protocol implementation.
            notices = app/'SteamNotices'
            notices.mkdir(exist_ok=True)
            for name in ('LICENSE', 'LICENSE-BCD.md', 'LICENSE-EXCEPTION.md', 'THIRD-PARTY-NOTICES.md'):
                shutil.copy2(steam_source/name, notices/name)
            shutil.copytree(steam_source/'LICENSES', notices/'LICENSES', dirs_exist_ok=True)
            aot_arch = 'x86_64' if rid == 'iossimulator-x64' else 'arm64'
            if args.standalone:
                mobile.strip_build_inputs(app, work, framework, prepared_framework)
            if not (args.windows_kit or args.standalone) and not (app / ('StarDuo.GameXmlSerializers.aotdata.' + aot_arch)).is_file():
                raise RuntimeError('The generated save serializers were not included in the iOS AOT build.')
            run('remove-local-symbol-paths-' + rid, [dotnet, ROOT / 'GameApiInspect/bin/Debug/net10.0/GameApiInspect.dll',
                '--relative-debug-paths', app, build_root])
            run('verify-aot-' + rid, [sys.executable, ROOT / 'verify_aot_dependencies.py', app,
                '--report', work / ('aot-' + rid + '.json')])
            if rid == 'ios-arm64':
                validate_identity(identity, identity['method'])
                validate_info(plistlib.loads((app/'Info.plist').read_bytes()), identity)
                if args.standalone:
                    identity['resources'] = 'on-device'
                    profiles = mobile.embedded_sgen_profiles(app / 'PcCoreHost')
                    report['standaloneSgenProfiles'] = profiles
                    report['standaloneSgenMajor'] = mobile.sgen_major(profiles)
                (app/STAMP).write_text(json.dumps(identity, sort_keys=True)+'\n')
            apps[rid] = str(app)
        report['apps'] = apps
        if args.windows_kit:
            run('windows-x64-kit', [sys.executable, ROOT/'scripts/windows_kit.py', '--app', apps['ios-arm64'],
                '--dotnet', dotnet, '--work-dir', work/'WindowsKit', '--output', output,
                *(['--windows10-compat'] if args.windows10_compat else [])])
        else:
            print(json.dumps({'step': 'package-single-ipa', 'status': 'running'}), flush=True)
            report['package'] = package(Path(apps['ios-arm64']), output, work / 'Packaging',
                local_paths=[ROOT, work, deps, game.parent, launcher_assets, dotnet.parent],
                update_core_sha256=prepared_hash if args.update_only else None, standalone=args.standalone)
        # Re-read every source asset after the build to detect source changes.
        report['steamInputsUnchanged'] = digest(game / 'Stardew Valley.dll') == original_hash and all(
            digest(content / r['path'].removeprefix('Content/')) == r['sha256'] for r in records)
        if not report['steamInputsUnchanged']:
            raise ValueError('Steam inputs changed during the build')
        report['status'] = 'passed'
        report['ipaOutputCount'] = 0 if args.windows_kit else 1
    except BaseException as error:
        report['status'] = 'failed'
        report['error'] = str(error)
        raise
    finally:
        report['finishedUtc'] = datetime.now(timezone.utc).isoformat()
        report_path.write_text(json.dumps(report, indent=2) + '\n')
    product = 'windowsKit' if args.windows_kit else 'ipa'
    print(json.dumps({'status': report['status'], 'report': str(report_path), product: str(output)}, indent=2), flush=True)


if __name__ == '__main__':
    main()
