"""Local development and release gates. Never fetch, push, tag or install."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[1]
if __name__ == '__main__':
    sys.dont_write_bytecode = True
    sys.path.insert(0, str(ROOT))

from scripts import author_links
from scripts.build_identity import clean_commit, release, validate_ipa
from tools.regress import check_names, new_output


def require(ok, message):
    if not ok:
        raise ValueError(message)


def git(*args):
    return subprocess.check_output(['git', *args], cwd=ROOT, text=True).strip()


def digest(path):
    require(path.is_file() and not path.is_symlink(), f'Expected a regular file: {path.name}')
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def identity_key(stamp):
    require(re.fullmatch(r'(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)', stamp['version'], re.ASCII)
            and re.fullmatch('[1-9][0-9]*', stamp['build'])
            and re.fullmatch('[0-9a-f]{64}', stamp['sourceId']), 'Invalid version, build or source ID')
    return tuple(map(int, stamp['version'].split('.'))), int(stamp['build'])


def release_names(version):
    return {f'StarDuo-{version}-Mac-Universal.dmg', f'StarDuo-{version}-Windows-x64.zip'}


def check_versions(current, directory):
    version, build = identity_key(current)
    records = []
    for path in directory.glob('*.json'):
        data = json.loads(path.read_bytes())
        stamp = data['buildIdentity']
        key = identity_key(stamp)
        require(stamp['version'] == path.stem and data['tag_name'] == 'v'+path.stem,
                f'Incorrect release name: {path.name}')
        records.append((key, data))
    require(records, 'No recorded releases')
    records.sort(key=lambda pair: pair[0])
    for (a, _), (b, _) in zip(records, records[1:]):
        require(a[1] < b[1], 'Recorded release builds must increase')
    (last_version, last_build), last = records[-1]
    if current == last['buildIdentity']:
        return last
    require(version > last_version and build > last_build,
            'Version or build reused. Keep released inputs immutable and increment VERSION and APP_BUILD.')
    return None


def check_published_history():
    # Missing tags are not evidence that this checkout is current. Stay offline.
    tags = set(git('tag', '--list', 'v*').splitlines())
    for tag in sorted(tags):
        if not re.fullmatch(r'v[0-9]+\.[0-9]+\.[0-9]+', tag):
            continue
        name = f'RELEASES/{tag[1:]}.json'
        if git('ls-tree', '--name-only', tag, '--', name):
            require((ROOT/name).is_file() and git('rev-parse', f'{tag}:{name}')
                    == git('rev-parse', 'HEAD:'+name), f'Published checksums changed for {tag}')


def check_report(path, stamp, commit, *, strict=False):
    digest(path)
    data = json.loads(path.read_bytes())
    require(commit and data.get('commit') == commit and all(data.get(k) == v for k, v in stamp.items()),
            'Regression report belongs to a different commit or build')
    require(data['schema'] == 1 and data['suite'] == 'core' and data['status'] == 'passed',
            'A passing core run is required')
    checks = data['checks']
    require(tuple(c['name'] for c in checks) == check_names('core'), 'Incomplete regression report')
    for item in checks:
        name = item['name']
        require(item['status'] == 'passed' and item['log'] == name + '.log'
                and digest(path.parent / item['log']) == item['sha256'], f'Check failed or log changed: {name}')
    py = checks[0]
    optional = {'test_local_steam_portable_entry_matches_source', 'test_portable_backend', 'test_local_custom_textures'}
    skipped = py.get('omitted', [])
    require(py['tests'] > py['skipped'] == len(skipped) and set(skipped) <= optional,
            'Missing or unexpected Python cases')
    if strict:
        require(data.get('localInputs') is True and not skipped, 'Use --with-local-inputs for release assets')
    require(next(c for c in checks if c['name'] == 'FrameBudgetChecks')['cases'] > 0, 'No frame cases')
    return data


def standalone_record(stamp, directory):
    # Supplemental assets do not change the original release tag or builder pins.
    version = stamp['version']
    path = directory/'standalone'/f'{version}.json'
    if not path.exists():
        return None
    data = json.loads(path.read_bytes())
    asset = data['asset']
    require(data['tag_name'] == 'v'+version and data['buildIdentity'] == stamp
            and data['resources'] == 'on-device'
            and asset['name'] == f'StarDuo-{version}-Standalone.ipa'
            and type(asset['size']) is int and asset['size'] > 0
            and re.fullmatch('sha256:[0-9a-f]{64}', asset['digest']), 'Invalid standalone release pins')
    return asset


def check_standalone(path, stamp, asset):
    require(asset and 'sha256:'+digest(path) == asset['digest'] and path.stat().st_size == asset['size'],
            'Expected the original unsigned standalone IPA matching the published digest')
    require(validate_ipa(path, stamp, 'mac-source').get('resources') == 'on-device',
            'Only the on-device client can be published')
    if identity_key(stamp)[0] >= (2, 5, 2):
        author_links.check_ipa(path)


def check_assets(pins, directory, standalone=None, *, mac_ipa=None, windows_ipa=None):
    require(pins and directory.is_dir() and not directory.is_symlink(), 'Missing release pins or assets')
    stamp = pins['buildIdentity']
    names = release_names(stamp['version'])
    expected = names | ({standalone['name']} if standalone else set())
    require({p.name for p in directory.iterdir()} == expected, 'Expected only the pinned release assets')
    actual = {name: 'sha256:'+digest(directory / name) for name in names}
    require(len(pins['assets']) == 2 and actual == {p['name']: p['digest'] for p in pins['assets']},
            'Builder digest mismatch')
    if identity_key(stamp)[0] >= (2, 5, 2):
        with zipfile.ZipFile(directory / f"StarDuo-{stamp['version']}-Windows-x64.zip") as kit:
            author_links.check_windows(kit)
    if standalone:
        check_standalone(directory / standalone['name'], stamp, standalone)
        # The two historical standalones through 2.5.0 shipped with the previous icon.
        if identity_key(stamp)[0] > (2, 5, 0):
            from tools.ipa_icons import sync_icons
            require(mac_ipa and windows_ipa, 'Supply both private builder IPAs for icon verification')
            if identity_key(stamp)[0] >= (2, 5, 2):
                for path in (mac_ipa, windows_ipa):
                    author_links.check_ipa(path)
            sync_icons(directory / standalone['name'], mac_ipa, windows_ipa, None, stamp)
        actual[standalone['name']] = standalone['digest']
    return actual


def archive(out, stamp, commit, report, assets):
    destination = new_output(out)
    source = destination / f"StarDuo-{stamp['version']}-{stamp['build']}-source.zip"
    try:
        git('archive', '--format=zip', '--prefix=StarDuo/', '--output='+str(source), commit)
        with zipfile.ZipFile(source) as z:
            require(z.testzip() is None and z.read('StarDuo/APP_BUILD').decode().strip() == stamp['build'],
                    'Source archive failed integrity check')
        require(clean_commit() == commit and release() == stamp, 'Checkout changed during archival')
        manifest = dict(schema=1, **stamp, commit=commit, source=source.name,
                        sha256=digest(source), assets=assets, regression=report)
        (destination/'manifest.json').write_text(json.dumps(manifest, indent=2)+'\n', encoding='utf-8')
    except BaseException:
        # Never remove unrelated files even if somebody used the directory meanwhile.
        source.unlink(missing_ok=True)
        (destination/'manifest.json').unlink(missing_ok=True)
        if not any(destination.iterdir()):
            destination.rmdir()
        raise
    return destination / 'manifest.json'


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    cmd = parser.add_subparsers(dest='command', required=True)
    cmd.add_parser('status')
    cmd.add_parser('check')
    cmd.add_parser('standalone').add_argument('client', type=Path, help='Unsigned public IPA')
    icons = cmd.add_parser('sync-icons', help='Check builder icons or write a new unsigned standalone copy')
    icons.add_argument('client', type=Path)
    icons.add_argument('--mac-ipa', type=Path, required=True)
    icons.add_argument('--windows-ipa', type=Path, required=True)
    icons.add_argument('--out', type=Path, help='New external IPA. Omit to compare only.')
    save = cmd.add_parser('archive')
    save.add_argument('--report', type=Path, required=True, help='core summary.json with original logs')
    save.add_argument('--mac-ipa', type=Path, help='Private Mac builder IPA for icon verification')
    save.add_argument('--windows-ipa', type=Path, help='Private Windows builder IPA for icon verification')
    save.add_argument('--out', type=Path, required=True, help='New private directory outside Git')
    save.add_argument('--assets', type=Path, help='Verify the exact set of published downloads against tracked pins')
    save.add_argument('--ipa', type=Path, help='Private IPA to verify, never archived')
    save.add_argument('--method', choices=('mac-source', 'mac-offline', 'windows-offline'))
    args = parser.parse_args()
    try:
        stamp, commit = release(), clean_commit()
        print(json.dumps(dict(**stamp, commit=commit, branch=git('branch', '--show-current'), head=git('rev-parse', 'HEAD'),
                              clean=bool(commit)), ensure_ascii=False))
        if args.command == 'status':
            return
        require(commit, 'Commit or set aside changes before checking this build')
        author_links.check_sources()
        print('Author credits, links and artwork checked offline.')
        check_published_history()
        pins = check_versions(stamp, ROOT/'RELEASES')
        prior = git('describe', '--tags', '--match', 'v[0-9]*', '--always', '--abbrev=0', 'HEAD')
        git('diff', '--check', prior, 'HEAD')
        client = standalone_record(stamp, ROOT/'RELEASES')
        if args.command == 'standalone':
            check_standalone(args.client, stamp, client)
        if args.command == 'sync-icons':
            from tools.ipa_icons import sync_icons
            if client and args.out:
                check_standalone(args.client, stamp, client)
            sync_icons(args.client, args.mac_ipa, args.windows_ipa, args.out, stamp)
            print('Matched iPhone and iPad icons. SHA-256:', digest(args.out or args.client))
        if args.command == 'archive':
            report = check_report(args.report, stamp, commit, strict=bool(args.assets))
            assets = check_assets(pins, args.assets, client, mac_ipa=args.mac_ipa,
                                  windows_ipa=args.windows_ipa) if args.assets else None
            require(bool(args.ipa) == bool(args.method), 'Use --ipa and --method together')
            if args.ipa:
                validate_ipa(args.ipa, stamp, args.method)
                author_links.check_ipa(args.ipa)
                report = dict(report, privateIpa=dict(method=args.method, sha256=digest(args.ipa)))
            if assets:
                require((ROOT/'RELEASES'/(stamp['version']+'.md')).is_file(), 'Missing release notes')
            print(archive(args.out, stamp, commit, report, assets))
        print('Local checks passed. No remote or device checks performed.')
    except (ValueError, OSError, TypeError, KeyError, subprocess.SubprocessError, zipfile.BadZipFile) as exc:
        parser.exit(1, f'Blocked: {exc}\n')


if __name__ == '__main__':
    main()
