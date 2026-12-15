"""Offline batch evaluator. All paths are supplied by the operator.
This command reads artifacts only and never launches or installs a mod.
"""
from pathlib import Path
import argparse
import json
import re

from evidence import evaluate, read_phase, compare_control
from comparison import compare_inputs, describe


def load_imports(folders):
    index = {}
    for folder in folders:
        for line in (folder / "import.jsonl").read_text(encoding="utf-8-sig").splitlines():
            item = json.loads(line)
            key = item["Id"].casefold()
            if key in index:
                raise ValueError(f"Duplicate sample ID {item['Id']}")
            index[key] = item
    return index


def score(plan, imports, reports):
    covered = set()
    for token, cases in plan.items():
        if not re.fullmatch("[a-z]{6,16}",token):
            raise ValueError("Invalid group token")
        folder = reports / token
        phases = []
        for operation in ("write", "reload"):
            try:
                phases.append(read_phase(folder,token,operation))
            except (FileNotFoundError, json.JSONDecodeError):
                phases.append(None)
        for uid in cases:
            key = uid.casefold()
            if key in covered:
                raise ValueError(f"{uid} already counted. Use a separate plan for rechecks.")
            covered.add(key)
            row = imports[key]
            imported = bool(row["digest"] and not row["error"] and row["entry"])
            result = dict(uid=row["Id"],version=row["Version"],digest=row["digest"],
                          token=token,imported=imported,linked=row["linked"],
                          sessionErrors=sum(len(s.errors) for s in phases if s),
                          night=False,reload=False,checked=False,
                          first="incomplete" if imported else "import-failed",second="unverified")
            if imported and row["linked"] and phases[0]:
                result.update(evaluate(*phases,row["Id"],row["Version"],row["entry"]["Name"],row["entry"]["Key"]))
            yield result


def comparison_plan(targets, loaded):
    """Count a package only once even when several groups load it as a dependency.

    All additional packages remain part of the treatment. A row with one
    counted ID and a second mod absent from control is a *group* result.
    describe/compare_inputs will still check the actual registry and hashes.
    """
    if not isinstance(loaded, dict) or (set(loaded) - {"controlfarm"}) != set(targets):
        raise ValueError("Counting and deployment group names differ")
    def ids(values):
        if not isinstance(values, list) or not all(isinstance(x, str) and x.strip() for x in values):
            raise ValueError("Expected a list of package IDs")
        result = {x.casefold() for x in values}
        if len(values) != len(result):
            raise ValueError("Duplicate ID in deployment group")
        return result

    shared = ids(loaded.get("controlfarm", []))
    differences = {}
    for token, selected in targets.items():
        group = ids(loaded[token])
        if not shared <= group:
            raise ValueError(f"{token} lacks a declared control package")
        extra = group - shared
        if not selected or not ids(selected) <= extra:
            raise ValueError(f"{token} is missing a target or counts a shared prerequisite")
        differences[token] = sorted(extra)
    return differences


def verify_controls(items, groups, sessions, control):
    """Keep the primary evidence even when a prerequisite-only run failed."""
    missing=(ValueError,KeyError,OSError,TypeError)
    try:
        controls=[read_phase(control,"controlfarm",p) for p in ("write","reload")]
        baseline=describe(control,controls)
    except missing:
        controls=[]
        baseline=None

    comparisons={}
    for token, ids in groups.items():
        if not baseline:
            comparisons[token]="invalid-control"
            continue
        try:
            phases=[read_phase(sessions/token,token,p) for p in ("write","reload")]
            actual=describe(sessions/token,phases)
            comparisons[token]=compare_inputs(actual,baseline,ids)
        except missing:
            comparisons[token]="unverified"
    for row in items:
        row["inputMatch"]=comparisons[row["token"]]
        row["controlChecks"]={name:[v.checks(row["uid"]).get(name) for v in controls]
                              for name in row.get("checks", {})}
        row["observedDelta"]=bool(controls) and compare_control(row,row["uid"],*controls)
        row["confirmedDelta"]=row["observedDelta"] and row["inputMatch"] in ("single","group")
        row["isolatedDelta"]=row["confirmedDelta"] and row["inputMatch"]=="single"


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--imports",type=Path,nargs="+",required=True)
    p.add_argument("--plan",type=Path,required=True)
    p.add_argument("--sessions",type=Path,required=True)
    p.add_argument("--result",type=Path,required=True)
    p.add_argument("--control",type=Path,help="directory of a matched controlfarm session")
    p.add_argument("--loaded-plan",type=Path,help="full deployment groups including any shared prerequisites")
    args=p.parse_args()
    if args.loaded_plan and not args.control:
        p.error("--loaded-plan requires --control")
    groups=json.loads(args.plan.read_text(encoding="utf-8-sig"))
    items=list(score(groups,load_imports(args.imports),args.sessions))
    if args.control:
        differences = (comparison_plan(groups, json.loads(args.loaded_plan.read_text(encoding="utf-8-sig")))
                       if args.loaded_plan else groups)
        verify_controls(items,differences,args.sessions,args.control)
        print("isolatedDelta",sum(r["isolatedDelta"] for r in items))
        print("confirmedDelta",sum(r["confirmedDelta"] for r in items))
    with args.result.open("x",encoding="utf-8") as stream:
        json.dump(items,stream,ensure_ascii=False,indent=2)
    print("samples",len(items))
    for field in ["imported","night","reload","checked"]:
        print(field,sum(bool(x[field]) for x in items))


if __name__=="__main__":
    main()
