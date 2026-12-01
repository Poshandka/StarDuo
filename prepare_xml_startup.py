#!/usr/bin/env python3
"""Generate original game XML serializers in an external private build directory."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import xml.etree.ElementTree as ET


from scripts.xml_reader_names import reuse_reader_names


ROOT=Path(__file__).resolve().parent
parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--game-inputs',type=Path,required=True)
parser.add_argument('--output',type=Path,required=True)
args=parser.parse_args()
inputs=args.game_inputs.resolve();output=args.output.resolve()
if output.is_relative_to(ROOT) or output==inputs or inputs.is_relative_to(output):
    raise SystemExit('Generated owner-derived code must use a separate external private output directory.')
output.mkdir(parents=True,exist_ok=True)
subprocess.run([sys.executable,str(ROOT/'run_dotnet.py'),'run','--project',str(ROOT/'GameApiInspect'),
    '--','--generate-game-xml',str(inputs),str(output)],cwd=ROOT,check=True)
reuse_reader_names(output/'GameXmlSerializers.cs')
project=ET.Element('Project',Sdk='Microsoft.NET.Sdk');group=ET.SubElement(project,'PropertyGroup')
for key,value in {'TargetFramework':'net10.0','AssemblyName':'StarDuo.GameXmlSerializers',
                  'EnableDefaultCompileItems':'false','Nullable':'disable','DebugType':'none','DebugSymbols':'false','NoWarn':'1591;0618;0219'}.items():
    ET.SubElement(group,key).text=value
group=ET.SubElement(project,'ItemGroup');ET.SubElement(group,'Compile',Include='GameXmlSerializers.cs')
for file in sorted((output/'Inputs').glob('*.dll')):
    ET.SubElement(group,'Reference',Include=file.stem,HintPath=str(file),Private='false')
path=output/'GameXmlSerializers.csproj';ET.ElementTree(project).write(path,encoding='unicode')
subprocess.run([sys.executable,str(ROOT/'run_dotnet.py'),'build',str(path),'-c','Release','--nologo'],cwd=ROOT,check=True)
binary=output/'bin/Release/net10.0/StarDuo.GameXmlSerializers.dll'
def sha(file):
    with file.open('rb') as stream:return hashlib.file_digest(stream,'sha256').hexdigest()
record={'format':1,'gameSHA256':sha(inputs/'Stardew Valley.dll'),'serializerSHA256':sha(binary),
        'binary':str(binary),'roots':json.loads((output/'roots.json').read_text()),'ownerDerived':True}
(output/'serializer-build.json').write_text(json.dumps(record,indent=2)+'\n')
print(json.dumps(record,indent=2))
