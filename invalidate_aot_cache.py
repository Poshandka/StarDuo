#!/usr/bin/env python3
"""Track the managed MVID dependencies embedded in each generated iOS AOT module."""
import argparse
from pathlib import Path
import re
import subprocess
import sys

ROOT=Path(__file__).resolve().parent
parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('managed',type=Path)
parser.add_argument('cache',type=Path)
args=parser.parse_args()
cache=args.cache.resolve()
if 'obj' not in cache.parts or cache.name!='aot-output':
    raise SystemExit('Only generated obj/.../aot-output files may be invalidated.')
if not cache.exists():
    raise SystemExit(0)
metadata=subprocess.run([sys.executable,str(ROOT/'run_dotnet.py'),'run','--project','GameApiInspect',
    '--no-build','--','--mvid-dir',str(args.managed)],cwd=ROOT,capture_output=True,text=True,check=True)
actual={line.rsplit(' ',1)[0]:line.rsplit(' ',1)[1] for line in metadata.stdout.splitlines()
    if re.match(r'^.+ [0-9A-F-]{36}$',line)}
if not actual:
    raise SystemExit('No linked managed metadata was found; refusing to reuse the AOT cache.')
for module in sorted(cache.glob('*/*.aotdata')):
    dependencies=re.findall(rb'([A-Za-z0-9_. -]+)\x00([0-9A-F-]{36})\x00',module.read_bytes())
    changed=[name.decode() for name,guid in dependencies if name!=b'aot-instances' and actual.get(name.decode())!=guid.decode()]
    if not changed:
        continue
    print('Invalidating '+module.stem+' AOT dependencies: '+', '.join(changed),flush=True)
    for suffix in ['.aotdata','.dll.s','.dll.o','.dll.bc','.dll-llvm.o','.dll-llvm.s']:
        module.with_name(module.stem+suffix).unlink(missing_ok=True)
