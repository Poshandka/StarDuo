"""Build a single-target test plan. Never boots a device or executes a Mod."""
import argparse
import hashlib
import json
from pathlib import Path

from inputs import verify_batches
from matrix import load_imports
from simulator import prepare


def key_for(uid):
    # Alphabetic tokens are required by the isolated probe. They identify a
    # run only inside its unique archive directory; never overwrite a run.
    raw=hashlib.sha256(uid.casefold().encode("utf-8")).hexdigest()[:12]
    return "unit"+"".join(chr(97+int(char,16)) for char in raw)


def build(imports, selected, extras):
    requested=[uid.casefold() for uid in selected] or sorted(imports)
    if not requested or len(set(requested))!=len(requested):
        raise ValueError("empty selection or duplicate target")
    if set(extras)-imports.keys():
        raise ValueError("unknown dependency override target")
    runs,targets,profiles,batches={},{},{},{}
    for key in requested:
        if key not in imports:
            raise ValueError("unknown target "+key)
        token=key_for(key)
        uid=imports[key][0]["Id"]
        if token in runs:
            raise ValueError("duplicate token")
        additional=extras.get(key,[])
        if not isinstance(additional,list) or not all(isinstance(n,str) for n in additional):
            raise ValueError("expected a list of companion IDs for "+key)
        entries=prepare(imports,[uid]+additional)
        preset=tuple(sorted(row["UniqueID"] for row,_ in entries if row["UniqueID"].casefold()!=key))
        # A cycle must not silently add the experimental mod to the control.
        control=prepare(imports,preset)
        if any(row["UniqueID"].casefold()==key for row,_ in control):
            raise ValueError("target required by its own control: "+key)
        runs[token]=[uid]+list(preset)
        targets[token]=[uid]
        profiles.setdefault(preset,[]).append(token)
        batches[token]=entries
    return runs,targets,profiles,batches


def save(folder,runs,targets,profiles):
    folder.mkdir(parents=True,exist_ok=False)
    def output(path,data):
        with path.open("x",encoding="utf-8") as f:
            json.dump(data,f,ensure_ascii=False,indent=2)
            f.write("\n")
    output(folder/"all.json",runs)
    output(folder/"targets.json",targets)
    for n,(baseline,tokens) in enumerate(profiles.items(),1):
        part=folder/f"profile-{n:03d}"
        part.mkdir()
        output(part/"control.json",{"controlfarm":list(baseline)})
        output(part/"run.json",{token:runs[token] for token in tokens})
        output(part/"targets.json",{token:targets[token] for token in tokens})


def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--imports",type=Path,nargs="+",required=True)
    p.add_argument("--only",action="append",default=[],metavar="MOD_ID")
    p.add_argument("--companions",type=Path,help="JSON object mapping IDs to optional companions")
    p.add_argument("--out",type=Path,required=True)
    args=p.parse_args()
    imports={}
    for folder in args.imports:
        for uid,entry in load_imports([folder]).items():
            if uid in imports:
                p.error("duplicate input: "+uid)
            imports[uid]=(entry,folder)
    mapping=json.loads(args.companions.read_text(encoding="utf-8-sig")) if args.companions else {}
    runs,targets,profiles,batches=build(imports,args.only,{k.casefold():v for k,v in mapping.items()})
    verified,files=verify_batches(imports,batches)
    save(args.out,runs,targets,profiles)
    print(f"{len(targets)} distinct targets, {len(profiles)} control groups, {verified} packages, {files} files")


if __name__=="__main__":
    main()
