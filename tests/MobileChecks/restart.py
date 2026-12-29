"""Compare private status snapshots across an offline install/upgrade and a cold launch."""
import argparse
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def check(paths, build, expected_count):
    sessions = set()
    install = None
    for i, path in enumerate(paths):
        status = json.loads(path.read_bytes())
        run = status['modDiagnostics']
        if not run.get('RunID') or run['RunID'] in sessions:
            raise ValueError('Missing or repeated session. Wait for a fresh status report.')
        sessions.add(run['RunID'])
        if i and status['hostSource'] != build:
            raise ValueError('Unexpected core build after update.')
        if (status['gamePayloadInBundle'] or not status['onDeviceAssemblyLoaded']
                or not status['activeMenu'].endswith('.TitleMenu') or status['draws'] < 110
                or not run['Healthy'] or not run['ModsReady'] or run['SafeMode']):
            raise ValueError('No healthy title-screen sample from the on-device host.')
        mods = run['Mods']
        if ({m['UniqueID'] for m in mods} != set(run['SelectedIDs'])
                or any(m['State'] not in ('loaded', 'content-pack') or m.get('LastError') for m in mods)):
            raise ValueError('Selected items were skipped or a Mod reported an error.')
        local = status['localInstallation']
        if (not local['IndexId'] or local['Files'] != expected_count
                or local['CopiedFiles'] + local['ReusedFiles'] != expected_count):
            raise ValueError('Wrong or incomplete installed game index.')
        identity = (local['IndexId'], status['mode'], status['localVersion'],
                    sorted((m['UniqueID'], m['Version'], m['State']) for m in mods))
        if i and (install != identity or local['CopiedFiles'] or local['RetiredFiles']):
            raise ValueError('Unexpected resource rewrite or changed Mod selection.')
        print('sample', i + 1, 'copied', local['CopiedFiles'], 'reused', local['ReusedFiles'], 'mods', len(mods))
        install = identity


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('status', type=Path, nargs='+', help='First and subsequent pc-core-status.json snapshots')
    args = parser.parse_args()
    if len(args.status) < 2:
        parser.error('Provide at least two samples from different launches.')
    version = (ROOT/'VERSION').read_text().strip() + '-' + (ROOT/'APP_BUILD').read_text().strip()
    pin = json.loads((ROOT/'packaging/windows-steam.json').read_bytes())
    check(args.status, version, len(pin['assemblies']) + pin['contentFiles'])
