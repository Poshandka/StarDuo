"""Run prepared test profiles sequentially on one dedicated, booted simulator."""
import argparse
import json
from pathlib import Path
import subprocess
import sys

from individual import key_for
from inputs import verify_batches
from matrix import load_imports
from simulator import prepare


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def validate(folder,imports):
    # Validate the count plan separately from what will actually be activated.
    # Reject overlap and mismatched baselines before the first process starts.
    seen=set()
    all_runs={}
    all_targets={}
    for part in sorted(folder.glob("profile-*")):
        run=read(part/"run.json")
        targets=read(part/"targets.json")
        control=read(part/"control.json")
        if set(control)!={"controlfarm"} or not run or set(targets)!=set(run):
            raise ValueError("inconsistent profile")
        base={r["UniqueID"].casefold() for r,_ in prepare(imports,control["controlfarm"])}
        for token,names in run.items():
            uid,=targets[token]
            key=uid.casefold()
            if token!=key_for(uid) or key in seen or key in base or token in all_runs:
                raise ValueError("duplicate or ambiguous target")
            actual=prepare(imports,names)
            if {r["UniqueID"].casefold() for r,_ in actual}!=base|{key}:
                raise ValueError("more than one variable changed")
            seen.add(key)
            all_runs[token]=actual
            all_targets[token]=[uid]
    if not all_runs or all_targets!=read(folder/"targets.json"):
        raise ValueError("incomplete profile set")
    return verify_batches(imports,all_runs)


def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--imports",nargs="+",required=True,type=Path)
    p.add_argument("--profiles",type=Path,required=True)
    p.add_argument("--out",type=Path)
    p.add_argument("--probe",type=Path)
    p.add_argument("--set",type=Path)
    p.add_argument("--device")
    p.add_argument("--bundle")
    p.add_argument("--timeout",type=int,default=150)
    p.add_argument("--run-trusted",action="store_true")
    args=p.parse_args()
    imports={}
    for folder in args.imports:
        for uid,row in load_imports([folder]).items():
            if uid in imports:
                p.error("multiple packages for "+uid)
            imports[uid]=(row,folder)
    count,files=validate(args.profiles,imports)
    print(f"{count} packages checked, {files} files",flush=True)
    if not args.run_trusted:
        print("Plan only. No game process started.")
        return
    if not all([args.probe,args.set,args.device,args.bundle,args.out]):
        p.error("specify the dedicated simulator, probe and a new output directory")
    args.out.mkdir(parents=True,exist_ok=False)
    tests=Path(__file__).resolve().parent
    def invoke(script,*extra):
        subprocess.run([sys.executable,"-Bu",tests/script,"--imports",*args.imports,*extra],check=True)
    results=[]
    for part in sorted(args.profiles.glob("profile-*")):
        dest=args.out/part.name
        for label in ("control","run"):
            invoke("simulator.py","--plan",part/(label+".json"),"--sessions",dest/label,
                   "--probe",args.probe,"--set",args.set,"--device",args.device,
                   "--bundle",args.bundle,"--timeout",str(args.timeout),"--run-trusted")
        invoke("matrix.py","--plan",part/"targets.json","--sessions",dest/"run",
               "--control",dest/"control/controlfarm","--result",dest/"report.json")
        results.extend(read(dest/"report.json"))
        print("Completed",part.name,len(results),"observed",flush=True)
    with (args.out/"report.json").open("x",encoding="utf-8") as out:
        json.dump(results,out,ensure_ascii=False,indent=2)


if __name__=="__main__":
    main()
