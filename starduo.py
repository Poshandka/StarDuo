#!/usr/bin/env python3
"""Build an iOS IPA, desktop game or offline Windows kit from your own Steam installation."""

import argparse
import errno
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT/'scripts'))

from build_full_ipa import RUNTIME_NAMES, SUPPORTED_SHA256, find_game
from scripts.local_toolchain import check_xcode, mac_toolchain, setup
from scripts.public_inputs import IPA_INPUTS, fetch_all, parse_frameworks, sha256, stage_framework_mods, unzip


def run(command, *, cwd, env):
    command = [str(value) for value in command]
    with Path(env['STARDUO_BUILD_LOG']).open('a') as log:
        if env.get('STARDUO_GUI_PROGRESS') == '1' and command[1] == str(ROOT/'build_full_ipa.py'):
            # Retain the full private log. Only forward step records emitted by our packager.
            with subprocess.Popen(command, cwd=cwd, env=env, stdout=subprocess.PIPE,
                                  stderr=subprocess.STDOUT, text=True, errors='replace') as task:
                for line in task.stdout:
                    log.write(line)
                    if line.startswith('{"step":'):
                        print(line, end='', flush=True)
                if task.wait():
                    raise subprocess.CalledProcessError(task.returncode, command)
        else:
            subprocess.run(command, cwd=cwd, env=env, check=True, stdout=log, stderr=subprocess.STDOUT)


def apply_patch(directory, name, env):
    patch = ROOT/'patches'/name
    for line in patch.read_text().splitlines():
        if line.startswith('--- a/'):
            file = directory / line[6:]
            data = file.read_bytes()
            if b'\r\n' in data:
                file.write_bytes(data.replace(b'\r\n', b'\n'))
    run(['git','apply','--whitespace=nowarn',patch], cwd=directory,
        env={**env,'GIT_CEILING_DIRECTORIES':str(directory.parent)})


def prepare_sources(downloads, deps, env):
    ui = deps/'ui'
    wanted = (ROOT/'packaging/ui-files.txt').read_text().splitlines()
    unzip(downloads['ui'],ui,keep=wanted)
    apply_patch(ui, 'shared-ui.patch', env)
    framework = deps/'ConcernedApe-MonoGame-88e9a3dfbf24'
    unzip(downloads['monogame'], framework)
    for name, directory in [('stb-read', 'StbImageSharp'), ('stb-write','StbImageWriteSharp'), ('nvorbis','NVorbis')]:
        unzip(downloads[name],framework/'ThirdParty'/directory)
    apply_patch(framework, 'monogame-ios.patch', env)
    apply_patch(framework, 'monogame-lzx-scratch.patch', env)
    apply_patch(framework, 'monogame-performance.patch', env)
    apply_patch(framework, 'monogame-audio-voices.patch', env)
    apply_patch(framework, 'monogame-audio-reuse.patch', env)
    apply_patch(framework, 'monogame-wavebank.patch', env)
    shutil.copyfile(ROOT/'packaging/monogame/HostedWaveBank.cs', framework/'MonoGame.Framework/Audio/HostedWaveBank.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedVoicePool.cs', framework/'MonoGame.Framework/Audio/HostedVoicePool.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedTimeline.cs', framework/'MonoGame.Framework/HostedTimeline.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedVorbisEffect.cs', framework/'MonoGame.Framework/Audio/HostedVorbisEffect.cs')
    apply_patch(framework, 'monogame-world-target.patch', env)
    apply_patch(framework, 'monogame-readback.patch', env)
    apply_patch(framework, 'monogame-depth.patch', env)
    apply_patch(framework, 'monogame-uploads.patch', env)
    apply_patch(framework, 'monogame-sheet-pixels.patch', env)
    apply_patch(framework, 'monogame-input.patch', env)
    apply_patch(framework, 'monogame-cold-textures.patch', env)
    shutil.copyfile(ROOT/'packaging/monogame/HostedInputDevices.cs', framework/'MonoGame.Framework/HostedInputDevices.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedCompanionMetrics.cs', framework/'MonoGame.Framework/HostedCompanionMetrics.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedWorldTarget.cs', framework/'MonoGame.Framework/Graphics/HostedWorldTarget.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedWorldBudget.cs', framework/'MonoGame.Framework/Graphics/HostedWorldBudget.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedDynamicShader.cs', framework/'MonoGame.Framework/Graphics/HostedDynamicShader.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedSheetPixels.cs', framework/'MonoGame.Framework/Graphics/HostedSheetPixels.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedLzxBuffer.cs', framework/'MonoGame.Framework/Graphics/HostedLzxBuffer.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedColdTextures.cs', framework/'MonoGame.Framework/Graphics/HostedColdTextures.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedTextureSlices.cs', framework/'MonoGame.Framework/Graphics/HostedTextureSlices.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedFarmUploads.cs', framework/'MonoGame.Framework/Graphics/HostedFarmUploads.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedDepthCapture.cs', framework/'MonoGame.Framework/Graphics/HostedDepthCapture.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedTileRows.cs', framework/'MonoGame.Framework/Graphics/HostedTileRows.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedRoofMesh.cs', framework/'MonoGame.Framework/Graphics/HostedRoofMesh.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedLightingKernels.cs', framework/'MonoGame.Framework/Graphics/HostedLightingKernels.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedAnimationDraws.cs', framework/'MonoGame.Framework/Graphics/HostedAnimationDraws.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedFramePacing.cs', framework/'MonoGame.Framework/HostedFramePacing.cs')
    shutil.copyfile(ROOT/'packaging/monogame/HostedFrameMetrics.cs', framework/'MonoGame.Framework/HostedFrameMetrics.cs')
    smapi = deps/'SMAPI-source-4.5.2'
    unzip(downloads['smapi'],smapi)
    apply_patch(smapi, 'smapi-ios.patch', env)
    shutil.copyfile(ROOT/'packaging/smapi/HostedAssemblyReference.cs', smapi/'src/SMAPI/Framework/ModLoading/HostedAssemblyReference.cs')
    shutil.copyfile(ROOT/'packaging/smapi/HostedReferenceNames.cs', smapi/'src/SMAPI/Framework/ModLoading/HostedReferenceNames.cs')
    shutil.copyfile(ROOT/'StarDuo.ModLibrary/LightingModules.cs', smapi/'src/SMAPI/Framework/ModLoading/LightingModules.cs')
    shutil.copyfile(ROOT/'packaging/smapi/PhoneDynamicShader.cs', smapi/'src/SMAPI/Framework/ModLoading/PhoneDynamicShader.cs')
    shutil.copyfile(ROOT/'packaging/smapi/LightingKernelCompatibility.cs', smapi/'src/SMAPI/Framework/ModLoading/LightingKernelCompatibility.cs')
    shutil.copyfile(ROOT/'packaging/smapi/LightingMapReuse.cs', smapi/'src/SMAPI/Framework/ModLoading/LightingMapReuse.cs')
    shutil.copyfile(ROOT/'packaging/smapi/PhoneBuildingRoofs.cs', smapi/'src/SMAPI/Framework/ModLoading/PhoneBuildingRoofs.cs')
    shutil.copyfile(ROOT/'packaging/smapi/RidgePanorama.cs', smapi/'src/SMAPI/Framework/ModLoading/RidgePanorama.cs')
    shutil.copyfile(ROOT/'packaging/smapi/OasisGround.cs', smapi/'src/SMAPI/Framework/ModLoading/OasisGround.cs')
    shutil.copyfile(ROOT/'packaging/smapi/PhoneBuildingProjection.cs', smapi/'src/SMAPI/Framework/ModLoading/PhoneBuildingProjection.cs')
    shutil.copyfile(ROOT/'packaging/smapi/SpaceCoreCompatibility.cs', smapi/'src/SMAPI/Framework/ModLoading/SpaceCoreCompatibility.cs')
    shutil.copyfile(ROOT/'packaging/smapi/SourceLocalIndex.cs', smapi/'src/SMAPI/Framework/ModLoading/SourceLocalIndex.cs')
    shutil.copyfile(ROOT/'packaging/smapi/HostedSaveXml.cs', smapi/'src/SMAPI/Framework/ModLoading/HostedSaveXml.cs')
    shutil.copyfile(ROOT/'packaging/smapi/HostedPackCompatibility.cs', smapi/'src/SMAPI/Framework/ModLoading/HostedPackCompatibility.cs')
    shutil.copyfile(ROOT/'packaging/smapi/HostedKitchenOrder.cs', smapi/'src/SMAPI/Framework/ModLoading/HostedKitchenOrder.cs')
    shutil.copyfile(ROOT/'packaging/smapi/HostedSpritePair.cs', smapi/'src/SMAPI/Framework/ModLoading/HostedSpritePair.cs')
    shutil.copyfile(ROOT/'packaging/smapi/HostedPatchCompatibility.cs', smapi/'src/SMAPI/Framework/ModLoading/HostedPatchCompatibility.cs')
    shutil.copyfile(ROOT/'packaging/smapi/HostedTreeTransparency.cs', smapi/'src/SMAPI/Framework/ModLoading/HostedTreeTransparency.cs')
    shutil.copyfile(ROOT/'packaging/smapi/HostedFurnitureAppearance.cs', smapi/'src/SMAPI/Framework/ModLoading/HostedFurnitureAppearance.cs')
    shutil.copyfile(ROOT/'packaging/smapi/HostedFurnitureSheets.cs', smapi/'src/SMAPI/Framework/ModLoading/HostedFurnitureSheets.cs')
    shutil.copyfile(ROOT/'packaging/smapi/HostedTileProperties.cs', smapi/'src/SMAPI/Framework/Content/HostedTileProperties.cs')
    shutil.copyfile(ROOT/'packaging/smapi/ExpansionCompatibility.cs', smapi/'src/SMAPI/Framework/ModLoading/ExpansionCompatibility.cs')
    shutil.copyfile(ROOT/'packaging/smapi/ArtisanQualityCompatibility.cs', smapi/'src/SMAPI/Framework/ModLoading/ArtisanQualityCompatibility.cs')
    shutil.copyfile(ROOT/'packaging/smapi/WaterFishCompatibility.cs', smapi/'src/SMAPI/Framework/ModLoading/WaterFishCompatibility.cs')
    shutil.copyfile(ROOT/'packaging/smapi/GrainsKegCompatibility.cs', smapi/'src/SMAPI/Framework/ContentManagers/GrainsKegCompatibility.cs')
    shutil.copyfile(ROOT/'packaging/smapi/RidgesideAudioCompatibility.cs', smapi/'src/SMAPI/Framework/ContentManagers/RidgesideAudioCompatibility.cs')
    shutil.copyfile(ROOT/'packaging/smapi/ExpansionAssets.cs', smapi/'src/SMAPI/Framework/ContentManagers/ExpansionAssets.cs')
    shutil.copyfile(ROOT/'packaging/smapi/ExpansionEditors.cs', smapi/'src/SMAPI/Framework/ContentManagers/ExpansionEditors.cs')
    shutil.copyfile(ROOT/'packaging/smapi/TitleSheetReuse.cs', smapi/'src/SMAPI/Framework/Content/TitleSheetReuse.cs')
    shutil.copyfile(ROOT/'packaging/smapi/SpriteDrawCompatibility.cs', smapi/'src/SMAPI/Framework/ModLoading/SpriteDrawCompatibility.cs')
    shutil.copyfile(ROOT/'packaging/smapi/HostedMovePreview.cs', smapi/'src/SMAPI/Framework/ModLoading/HostedMovePreview.cs')
    shutil.copyfile(ROOT/'packaging/smapi/HostedModPaths.cs', smapi/'src/SMAPI/Framework/ModLoading/HostedModPaths.cs')
    shutil.copyfile(ROOT/'packaging/smapi/HostedDesktopApi.cs', smapi/'src/SMAPI/Framework/ModLoading/HostedDesktopApi.cs')
    shutil.copyfile(ROOT/'packaging/smapi/HostedHarmonyCompatibility.cs', smapi/'src/SMAPI/Framework/ModLoading/HostedHarmonyCompatibility.cs')
    shutil.copyfile(ROOT/'packaging/smapi/VirtualKeyboardCompatibility.cs', smapi/'src/SMAPI/Framework/ModLoading/VirtualKeyboardCompatibility.cs')
    shutil.copyfile(ROOT/'packaging/smapi/InfoSuiteHud.cs', smapi/'src/SMAPI/Framework/ModLoading/InfoSuiteHud.cs')
    shutil.copyfile(ROOT/'packaging/smapi/RadianceWeatherCompatibility.cs', smapi/'src/SMAPI/Framework/ModLoading/RadianceWeatherCompatibility.cs')
    shutil.copyfile(ROOT/'packaging/smapi/RadiancePerformanceCompatibility.cs', smapi/'src/SMAPI/Framework/ModLoading/RadiancePerformanceCompatibility.cs')
    shutil.copyfile(ROOT/'packaging/smapi/RadianceScreenSpaceCompatibility.cs', smapi/'src/SMAPI/Framework/ModLoading/RadianceScreenSpaceCompatibility.cs')
    shutil.copyfile(ROOT/'packaging/smapi/MineLightingCompatibility.cs', smapi/'src/SMAPI/Framework/ModLoading/MineLightingCompatibility.cs')
    shutil.copyfile(ROOT/'AssemblyPreparation/PreparedEntry.cs', smapi/'src/SMAPI/Framework/ModLoading/PreparedEntry.cs')
    unzip(downloads['harmony'],deps/'harmony',prefix=False,keep=['lib/net6.0/0Harmony.dll'])
    unzip(downloads['angle'],deps/'ANGLE-a92df08',prefix=False)
    xnb = deps/'xnb'
    unzip(downloads['xnb'],xnb)
    (deps/'lz4').mkdir()
    for name in ('lz4.c', 'lz4.h', 'LICENSE'):
        shutil.copyfile(downloads['lz4-'+name],deps/'lz4'/name)
    return ui, framework, smapi, xnb


def build_components(dotnet, node, game, content, artwork, run_dir, deps, sources, env):
    ui, framework, smapi, xnb = sources
    runtime = deps/'RuntimeBundle'
    internal = runtime/'GameRuntime/smapi-internal'
    internal.mkdir(parents=True)

    # SMAPI's upstream build normally deploys into the game. Give it a local
    # copy of the required references and disable the deploy target explicitly.
    refs = deps/'GameInputs'
    refs.mkdir()
    for name in (*RUNTIME_NAMES, 'Stardew Valley.dll', 'MonoGame.Framework.dll', 'SkiaSharp.dll'):
        shutil.copyfile(game/name, refs/name)
    tools = run_dir/'preparation'
    flags = ['-c','Release','--nologo','-p:DebugType=None','-p:DebugSymbols=false']
    run([dotnet,'build',framework/'MonoGame.Framework/MonoGame.Framework.iOS.csproj',*flags],
        cwd=framework,env=env)
    run([dotnet,'build',smapi/'src/SMAPI/SMAPI.csproj',*flags,'-p:CopyToGameFolder=false','-p:GamePath='+str(refs)],
        cwd=smapi,env=env)
    product = smapi/'src/SMAPI/bin/Release'
    for item in product.glob('*.dll'):
        shutil.copyfile(item, (runtime/'GameRuntime' if item.name=='StardewModdingAPI.dll' else internal)/item.name)
    for name in ('config','blacklist','metadata'):
        shutil.copyfile(product/f'SMAPI.{name}.json',internal/f'{name}.json')
    shutil.copytree(product/'i18n',internal/'i18n')
    run([dotnet,'build',ROOT/'AssemblyPreparation/AssemblyPreparation.csproj',*flags,
         '-p:StarDuoPrivateBuildRoot='+str(tools)],cwd=ROOT,env=env)
    run([dotnet,tools/'bin/AssemblyPreparation/Release/net10.0/AssemblyPreparation.dll',
         'harmony',deps/'harmony/lib/net6.0/0Harmony.dll',internal/'0Harmony.dll'],cwd=ROOT,env=env)
    run([sys.executable,ROOT/'scripts/prepare_launcher.py',*(['--artwork',artwork] if artwork else []),
         '--node',node,'--xnb',xnb,'--content',content,'--ui-source',ui,'--output',runtime/'LauncherAssets'],cwd=ROOT,env=env)
    with (run_dir/'wiki.log').open('w') as wiki_log:
        subprocess.run([node,ui/'scripts/build_stardew_wiki.mjs',content,xnb,runtime/'stardew-wiki.json'],
                       cwd=run_dir,env=env,stdout=wiki_log,stderr=subprocess.STDOUT,check=True)


def deliver(source, destination):
    destination.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=destination.parent, prefix='.starduo-', delete=False) as partial:
        scratch = Path(partial.name)
    try:
        shutil.copyfile(source,scratch)
        if sha256(source) != sha256(scratch):
            raise IOError('Final IPA copy failed its integrity check')
        try:
            os.link(scratch, destination)
        except OSError as error:
            if error.errno not in (errno.EPERM, errno.ENOTSUP, errno.EXDEV):
                raise
            # Some external volumes do not implement hard links. Exclusive creation
            # still preserves an existing file, including one created by a concurrent run.
            with destination.open('xb') as target:
                try:
                    with scratch.open('rb') as original:
                        shutil.copyfileobj(original, target, 1024 * 1024)
                    target.flush()
                    os.fsync(target.fileno())
                except BaseException:
                    destination.unlink(missing_ok=True)
                    raise
    finally:
        scratch.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('game', type=Path, help='Stardew Valley Steam folder, .app, or Contents')
    parser.add_argument('-o','--output', type=Path)
    target=parser.add_mutually_exclusive_group()
    target.add_argument('--update-only',action='store_true',help='Build an iOS update for an existing resource installation')
    target.add_argument('--desktop',action='store_true',help='Build a directly playable Mac app')
    target.add_argument('--standalone', action='store_true', help='Build the universal on-device Steam and local import app without the game payload')
    target.add_argument('--windows-kit', action='store_true', help='Prepare one offline Windows 10 and 11 x64 kit on this Mac')
    parser.add_argument('--windows10-compat', action='store_true',
                        help='Legacy Windows 10 compatibility option for --windows-kit')
    parser.add_argument('--frameworks', metavar='KEYS',
                        help='Bundle cp,spacecore,gmcm (any subset) or none. Default: all three.')
    parser.add_argument('--icon', type=Path, help='Use this artwork for the current build')
    parser.add_argument('--require-latest', action='store_true',
                        help='Require a clean Git checkout matching GitHub main before building and delivering')
    parser.add_argument('--cache',type=Path,default=Path.home()/'Library/Caches/StarDuoBuilder')
    parser.add_argument('--simulator-out',type=Path,help='Also build a matching simulator .app outside the checkout')
    parser.add_argument('--build-report', type=Path, help='Keep a private copy of the iOS build verification JSON')
    parser.add_argument('--aot-profile', choices=('game','bcl','all'), help='iOS compilation profile (default: bcl for portable kits, game otherwise)')
    args = parser.parse_args()
    from scripts.build_identity import release
    from scripts.check_latest import require_latest
    if args.require_latest:
        try:
            latest = require_latest()
        except (OSError, ValueError, subprocess.SubprocessError) as error:
            parser.error(f'GitHub check failed. Build stopped. {error}')
    identity = release()
    if args.aot_profile is None:
        args.aot_profile = 'bcl' if args.windows_kit or args.standalone else 'game'
    if args.windows_kit and args.frameworks is not None:
        parser.error('Choose frameworks when building the game, not when exporting a Windows kit.')
    try:
        frameworks = None if args.frameworks is None else parse_frameworks(args.frameworks)
    except ValueError as error:
        parser.error(str(error))
    if args.standalone and args.aot_profile != 'bcl':
        parser.error('The on-device target requires the bcl profile.')
    if args.windows_kit and args.aot_profile == 'all':
        parser.error('Portable Windows kits support --aot-profile game or bcl')
    if args.desktop and args.build_report:
        parser.error('--build-report applies to the iOS host')
    if args.desktop and args.aot_profile != 'game':
        parser.error('--aot-profile applies to iOS hosts')
    if args.windows10_compat and not args.windows_kit:
        parser.error('--windows10-compat requires --windows-kit')
    if sys.version_info < (3, 12):
        parser.error('Install Python 3.12 or later for macOS, then run this command with that Python.')
    try:
        host = mac_toolchain()
        game, content = find_game(args.game.expanduser())
    except ValueError as error:
        parser.error(str(error))
    artwork = args.icon
    if artwork is None and not args.desktop:
        saved_icon = Path.home()/'Library/Application Support/StarDuoBuilder/AppIcon.png'
        if saved_icon.is_file():
            artwork = saved_icon
    if args.desktop and artwork is None:
        artwork = game.parent/'Resources/App.icns'
    if artwork is not None:
        artwork = artwork.expanduser().resolve()
    if artwork is not None and not artwork.is_file():
        parser.error('The local app icon is missing. Select a valid Steam installation or supply --icon.')
    if sha256(game/'Stardew Valley.dll') != SUPPORTED_SHA256:
        parser.error('This recipe supports macOS Steam 1.6.15.24356.')
    version = (ROOT/'VERSION').read_text().strip()
    if args.windows_kit:
        platform = 'Windows10' if args.windows10_compat else 'Windows'
        name = f'StarDuo-{version}-{platform}-x64.zip'
    elif args.desktop:
        name = f'Stardew-{version}-Mac.zip'
    elif args.standalone:
        name = f'Stardew-{version}-Standalone.ipa'
    elif args.update_only:
        name = f'Stardew-{version}-Update.ipa'
    else:
        name = f'Stardew-{version}.ipa'
    cache = args.cache.expanduser().resolve()
    output = (args.output or Path.home()/'Downloads'/name).expanduser().resolve()
    report_out = args.build_report.expanduser().resolve() if args.build_report else None
    if report_out and (report_out == output or report_out.exists() or report_out.is_relative_to(ROOT) or report_out.is_relative_to(game.parent)):
        parser.error('Choose a new private report file outside the source and Steam folders')
    if output.suffix.lower() != Path(name).suffix or output.exists():
        parser.error('Choose a new output path ending in ' + Path(name).suffix)
    if any(path.is_relative_to(folder) for path in (cache,output) for folder in (ROOT,game.parent)):
        parser.error('Keep the build cache and output outside the source and Steam folders')
    simulator = args.simulator_out.expanduser().resolve() if args.simulator_out else None
    if simulator and (args.desktop or args.windows_kit or simulator.suffix != '.app' or simulator.exists()
                      or any(simulator.is_relative_to(p) for p in (ROOT, game.parent, output, cache))):
        parser.error('Simulator output needs a fresh .app path outside the game, source and cache.')
    native_xcode = None if args.desktop else check_xcode(host)
    cache.mkdir(mode=0o700,parents=True,exist_ok=True)
    dotnet, node, env = setup(cache, desktop=args.desktop, host=host)
    runs = cache/'runs'
    runs.mkdir(exist_ok=True)
    run_dir = Path(tempfile.mkdtemp(prefix='build-',dir=runs))
    deps = run_dir/'dependencies'
    work = run_dir/'game-build'
    env['STARDUO_BUILD_LOG'] = str(run_dir/'build.log')
    env['STARDUO_BUILD_CACHE'] = str(cache)
    try:
        if args.desktop:
            import json
            from desktop.pack import package
            from desktop_build import compile_host
            print('Compiling the Mac game and iPhone companion adapter',flush=True)
            runtime=compile_host('mac',game,run_dir/'desktop',dotnet,env,cache,frameworks=frameworks)
            result=package('mac',game,content,runtime,run_dir,
                           json.loads((ROOT/'desktop/steam.json').read_text()),
                           json.loads((ROOT/'packaging/windows-steam.json').read_text()),icon=artwork)
        else:
            downloads = fetch_all(IPA_INPUTS,cache/'downloads')
            print('Preparing the public framework, SMAPI and local launcher',flush=True)
            sources = prepare_sources(downloads,deps,env)
            stage_framework_mods(deps/'RuntimeBundle', cache/'downloads', include_archives=not args.windows_kit,
                                 frameworks=frameworks)
            if not args.windows_kit and (support := os.environ.get('STARDUO_LOCAL_MOD_SUPPORT')):
                from scripts.public_inputs import stage_mod_support
                stage_mod_support(deps/'RuntimeBundle', Path(support))
            build_components(dotnet,node,game,content,artwork,run_dir,deps,sources,env)
            print('Compiling the iOS host and checking the Windows kit' if args.windows_kit
                  else 'Compiling for iPhone and iPad, then checking the IPA', flush=True)
            result = work/'Delivery'/name
            ios_env = env
            if native_xcode == '27.3' and host.ios == '27.2':
                # check_xcode has verified this exact native pair. Only apply to this iOS build.
                print('Using Xcode and iPhoneOS 27.3 with pinned .NET iOS 27.2 bindings', flush=True)
                ios_env = {**env, 'ValidateXcodeVersion': 'false'}
            run([sys.executable,ROOT/'build_full_ipa.py','--game',game,'--dependencies',deps,'--dotnet',dotnet,
                 '--aot-profile',args.aot_profile,'--ui-source',sources[0],'--work-dir',work,'--output',result,
                 *(['--standalone'] if args.standalone else []),
                 *(['--build-simulator'] if simulator else []),
                 *(['--windows-kit'] if args.windows_kit else ['--update-only'] if args.update_only else []),
                 *(['--windows10-compat'] if args.windows10_compat else [])],cwd=ROOT,env=ios_env)
            if args.windows_kit:
                from desktop_build import extend_windows_kit
                complete=run_dir/'windows-complete.zip'
                extend_windows_kit(result,complete,run_dir/'desktop',dotnet,game,cache,env,
                                   windows10_compat=args.windows10_compat)
                result=complete
        if release() != identity or (args.require_latest and require_latest() != latest):
            raise ValueError('Source changed during the build. Start again with a clean checkout.')
        if simulator:
            import json
            apps = json.loads((work/'full-build-verification.json').read_text())['apps']
            sim_app = Path(apps['iossimulator-' + host.arch])
            if not sim_app.resolve().is_relative_to(work) or sim_app.name != 'PcCoreHost.app':
                raise ValueError('Unexpected simulator output')
            shutil.copytree(sim_app, simulator, symlinks=True)
        if report_out:
            report_out.parent.mkdir(mode=0o700,parents=True,exist_ok=True)
            deliver(work/'full-build-verification.json',report_out)
        deliver(result,output)
    except BaseException:
        print(f'Local build logs: {run_dir}/build.log and {work}/Logs',file=sys.stderr)
        raise
    shutil.rmtree(run_dir)
    print(f'{"Windows kit" if args.windows_kit else "Mac app" if args.desktop else "IPA"}: {output}\nSHA-256: {sha256(output)}')


if __name__ == '__main__':
    try:
        main()
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(f'Build failed: {error}')
