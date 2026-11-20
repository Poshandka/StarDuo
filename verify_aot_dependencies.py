#!/usr/bin/env python3
"""Reject cached iOS AOT modules whose managed dependencies changed MVID."""
import argparse
import json
from pathlib import Path
import re
import subprocess
import sys

ROOT=Path(__file__).resolve().parent
parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('app',type=Path)
parser.add_argument('--report',type=Path)
args=parser.parse_args()
assert args.app.name=='PcCoreHost.app'
result=subprocess.run([sys.executable,str(ROOT/'run_dotnet.py'),'run','--project','GameApiInspect',
    '--no-build','--','--mvid-dir',str(args.app)],cwd=ROOT,capture_output=True,text=True,check=True)
actual={line.rsplit(' ',1)[0]:line.rsplit(' ',1)[1] for line in result.stdout.splitlines()
    if re.match(r'^.+ [0-9A-F-]{36}$',line)}
assert actual,'No managed metadata was read'
issues=[];checks=0;modules=[]
for file in sorted(args.app.glob('*.aotdata.*')):
    dependencies=re.findall(rb'([A-Za-z0-9_. -]+)\x00([0-9A-F-]{36})\x00',file.read_bytes())
    assert dependencies,'Missing AOT dependency table: '+str(file)
    modules.append(file.name)
    for raw_name,raw_guid in dependencies:
        name,guid=raw_name.decode(),raw_guid.decode()
        if name=='aot-instances':continue # Synthetic native generic-sharing module.
        checks+=1
        if actual.get(name)!=guid:
            issues.append({'module':file.name,'dependency':name,'expected':guid,'actual':actual.get(name)})
report={'app':str(args.app),'modules':modules,'dependencyChecks':checks,'issues':issues,'passed':not issues}
if args.report:args.report.write_text(json.dumps(report,indent=2))
print(json.dumps(report,indent=2))
raise SystemExit(1 if issues else 0)
