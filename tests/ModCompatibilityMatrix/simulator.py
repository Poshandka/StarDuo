"""Batch runner for a dedicated, already-booted iOS test simulator only."""
from pathlib import Path
import argparse
import hashlib
import json
import os
import plistlib
import re
import subprocess
import time
import uuid

from matrix import load_imports
from inputs import verify_batches


def clone(src, dest):
    # The simulator, build cache and private reports should share an APFS volume.
    if dest.exists() or dest.is_symlink() or src.is_symlink():
        raise ValueError("refusing to replace a file or copy a link")
    subprocess.run(["cp","-cR",src,dest],check=True)


def digest(file):
    with file.open("rb") as stream:
        return hashlib.file_digest(stream,"sha256").hexdigest()


def prepare(imports,ids):
    pending = [uid.casefold() for uid in ids]
    seen = {}
    while pending:
        uid = pending.pop()
        if uid in seen:
            continue
        if uid not in imports:
            raise ValueError(f"Missing prerequisite {uid}")
        spec, source = imports[uid]
        row = spec["entry"]
        if (spec["error"] or not spec["linked"] or not row or row["PendingDelete"]
                or not row["Enabled"] or row["UniqueID"].casefold() != uid
                or not re.fullmatch("[a-f0-9]{32}", row["Key"])):
            raise ValueError(f"Not validated for testing {uid}")
        dep = [d["UniqueID"] for d in row["Dependencies"] if d["IsRequired"]]
        if row["ContentPackFor"]:
            dep.append(row["ContentPackFor"])
        pending.extend(s.casefold() for s in dep)
        seen[uid] = (row,source / f'{int(spec["n"]):04d}' / "ModLibrary" / "Packages" / row["Key"])
    return list(seen.values())


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--imports",nargs="+",required=True,type=Path)
    for key in ("plan","probe","sessions","set"):
        parser.add_argument("--"+key,required=True,type=Path)
    parser.add_argument("--device",type=uuid.UUID,required=True)
    parser.add_argument("--bundle",required=True)
    parser.add_argument("--timeout",type=int,default=150)
    parser.add_argument("--run-trusted",action="store_true",help="execute the specified local packages")
    args=parser.parse_args()
    if not args.run_trusted:
        parser.error("Only run inspected packages in a dedicated simulator with --run-trusted")
    sid=str(args.device).upper()
    if args.timeout<15 or not (args.set/sid/"device.plist").is_file():
        parser.error("Check timeout or simulator device set")
    imports={}
    for folder in args.imports:
        for key,row in load_imports([folder]).items():
            if key in imports:
                raise ValueError("Multiple versions in one run")
            imports[key]=(row,folder)
    groups=json.loads(args.plan.read_text())
    batches={token:prepare(imports,ids) for token,ids in groups.items()}
    if not batches or not all(re.fullmatch(r"[a-z]{6,16}",t) for t in batches):
        parser.error("Use unique alphabetic group names of 6 to 16 characters")
    verified, files = verify_batches(imports,batches)
    print(f"verified {verified} packages, {files} files",flush=True)
    if not args.probe.is_file() or args.probe.name!="StarSceneCheck.dll":
        parser.error("Supply the compiled observer DLL")

    def sim(action,*arguments,env=None,check=True):
        cmd=["xcrun","simctl","--set",args.set,action]
        if action=="launch":
            cmd.extend(arguments[:2])
            arguments=arguments[2:]
        cmd.extend([sid,*arguments])
        return subprocess.run(cmd,capture_output=True,text=True,check=check,env=env,timeout=55).stdout.strip()

    def idle():
        processes=sim("spawn","launchctl","list")
        if not processes or any(args.bundle in line and line.split()[0].isdigit() for line in processes.splitlines()):
            raise RuntimeError("simulator app is running or state unknown")

    app=Path(sim("get_app_container",args.bundle,"app"))
    home=Path(sim("get_app_container",args.bundle,"data")).resolve()
    info=plistlib.loads((app/"Info.plist").read_bytes())
    if (info["CFBundleExecutable"]!="PcCoreHost" or not home.is_relative_to((args.set/sid/"data").resolve())
            or any((home/"Documents/Saves").glob("*/SaveGameInfo"))):
        raise ValueError("Use only a dedicated simulator without personal saves")
    root=home/"Library/Caches/StarDuoModDependencyValidation"
    if (root.resolve()!=root or not (root/"Game/Content").is_dir() or
            not (root/"Game/StardewModdingAPI.dll").is_file() or
            len(list((root/"Saves").glob("*/SaveGameInfo")))!=1):
        raise ValueError("Expected an initialized, isolated QA profile with one scratch save")
    for token in groups:
        if any((root/"TestResults"/n).exists() for n in (
                "matrix-"+token,"write"+token+".txt","reload"+token+".txt")):
            raise ValueError("Never reuse a previous fixture token")
    idle()
    args.sessions.mkdir(parents=True,exist_ok=False)
    backup=root.with_name("StarDuo-matrix-original-"+uuid.uuid4().hex)
    (args.sessions/"recovery.json").write_text(json.dumps({"restore":backup.name,"target":root.name}))

    def phase(label,out):
        env={k:v for k,v in os.environ.items() if not k.startswith("SIMCTL_CHILD_")}
        for key,value in {"ISOLATED_DEVICE_TEST":"mods-missing","LIBRARY_MODE":"1","NATIVE_UI":"1",
                          "CORE_MODE":"smapi","QA_RUN":label}.items():
            env["SIMCTL_CHILD_STARDUO_"+key]=value
        events=root/"TestResults"/(label+".txt")
        result=sim("launch","--stdout="+str(out/(label+".stdout")),"--stderr="+str(out/(label+".stderr")),
                   args.bundle,env=env)
        pid=int(result.rsplit(": ",1)[1])
        stop_at=time.monotonic()+args.timeout
        status="timeout"
        try:
            while time.monotonic()<stop_at:
                time.sleep(.5)
                if events.exists():
                    text=events.read_text()
                    if f"ready first pid={pid}\n" in text and "ready finished stage=" in text:
                        status="done"
                        break
                    if " error " in text:
                        status="assertion"
                        break
                if not running(pid):
                    status="exited"
                    break
            time.sleep(.7)
            for path,suffix in (
                (events,".txt"),(root/"pc-core-status.json",".host.json"),
                (root/"ModDiagnostics/last.json",".mods.json"),
                (root/"Data/StardewValley/ErrorLogs/SMAPI-latest.txt",".smapi")):
                if path.is_file():
                    clone(path,out/(label+suffix))
            meta={"status":status,"build":info["CFBundleVersion"],"pid":pid,
                  "smapi":digest(root/"Game/StardewModdingAPI.dll"),"probe":digest(args.probe)}
            (out/(label+".check")).write_text(json.dumps(meta))
            print(label,status,flush=True)
            return status=="done"
        finally:
            if running(pid):
                sim("terminate",args.bundle)
                time.sleep(.8)
            idle()

    def running(pid):
        # Never stop an app subsequently launched under a different PID.
        cmd=subprocess.run(["ps","-p",str(pid),"-o","comm="],capture_output=True,text=True).stdout.strip()
        return cmd==str(app/"PcCoreHost")

    root.rename(backup)
    try:
        for token,entries in batches.items():
            idle()
            out=args.sessions/token
            out.mkdir()
            root.mkdir()
            (root/"Game").mkdir()
            for source in (backup/"Game").iterdir():
                if source.name!="Mods":
                    clone(source,root/"Game"/source.name)
            clone(backup/"Saves",root/"Saves")
            (root/"Game/Mods").mkdir()
            (root/"TestResults").mkdir()
            library=root/"ModLibrary"
            packages=library/"Packages"
            packages.mkdir(parents=True)
            for flag in (".gmcm-seeded-1",".seeded-1"):
                (library/flag).touch()
            catalog=[]
            for entry,source in entries:
                clone(source,packages/entry["Key"])
                catalog.append(entry)
            probe={"UniqueID":"StarDuoQA.SceneCheck","Version":"1.0.0","Author":"QA",
                   "Description":"Isolated compatibility checks","MinimumApiVersion":"4.0.0",
                   "EntryDll":args.probe.name,"Name":"StarDuo matrix"}
            key=uuid.uuid4().hex
            (packages/key).mkdir()
            clone(args.probe,packages/key/args.probe.name)
            (packages/key/"manifest.json").write_text(json.dumps(probe))
            catalog.append(dict(probe,Key=key,ContentPackFor=None,Dependencies=[],Enabled=True,PendingDelete=False))
            (library/"catalog.json").write_text(json.dumps(catalog))
            if phase("write"+token,out):
                phase("reload"+token,out)
            root.rename(out/"cache")
    finally:
        idle()
        if root.exists():
            root.rename(args.sessions/"interrupted")
        backup.rename(root)


if __name__=="__main__":
    main()
