"""Exercise the same installer and repair code on a disposable copy of an older verified version."""
import argparse, hashlib, json, os, shutil, subprocess, tempfile
from pathlib import Path

def sha(p):
    with p.open("rb") as stream: return hashlib.file_digest(stream,"sha256").hexdigest()

def check(suite, steam, previous, work, frame):
    lab=Path(__file__).resolve().parents[2]
    pin=json.loads((lab/"packaging/windows-steam.json").read_bytes())
    assert not work.is_relative_to(lab) and not work.is_relative_to(previous) and not work.is_relative_to(steam)
    assert not previous.is_relative_to(work) and not (previous/"Originals").exists()
    with tempfile.TemporaryDirectory(prefix="repairs-",dir=work) as path:
        root=Path(path)
        docs=root/"Documents"
        game=docs/"Game"
        source=docs/"Stardew Valley"
        store=root/"versions"
        slot=store/previous.name
        partial=root/"partial-413150-16826371/common/Stardew Valley"
        store.mkdir()
        marker=store/"current"
        marker.write_text(slot.name)
        shutil.copytree(previous,slot,symlinks=True)
        assert not any(p.is_symlink() for p in slot.rglob("*"))
        runtime=slot/"GameRuntime"
        shutil.copytree(runtime,game)
        marks=[docs/"Saves",docs/"Mods",docs/"ModLibrary",game/"Mods",game/"Saves"]
        for d in marks:
            d.mkdir()
            (d/"keep").write_bytes(os.urandom(43))
        saved={p:sha(p) for d in marks for p in d.iterdir()}
        def run(mode, cancel=None, fail=False):
            result=subprocess.run(["dotnet",suite,"repair",store,docs,frame,mode],
                capture_output=True,text=True,env={**os.environ,"LAB_CANCEL_STEP":cancel or ""})
            assert not list(store.glob(".pending-*")) and not list(slot.glob(".repair-*"))
            assert all(sha(p)==v for p,v in saved.items())
            if cancel or fail:
                assert result.returncode and ("OperationCanceled" if cancel else "InvalidData") in result.stderr
                return
            assert result.returncode==0, result.stderr[:300]
            return json.loads(result.stdout)
        def summary(mode):
            d=run(mode)
            print(mode, *(f"{k}={v}" for k,v in d.items()if v and k!="Updated"),flush=True)
            return d
        # iOS source generation returns 0 for 320's missing Adapter field.
        receipt=slot/"verified.json"
        receipt.write_text(json.dumps({**json.loads(receipt.read_bytes()),"Adapter":0}))
        first=summary("Launch")
        assert 0<first["MissingOriginals"]<11 and not first["Updated"]
        assert summary("Rebuild")["MissingOriginals"] == first["MissingOriginals"]
        assert summary("Check")["Installed"]==0 and marker.read_text()==slot.name
        source.mkdir()
        for name in pin["assemblies"]:
            if not (slot/"Originals"/name).exists():shutil.copyfile(steam/name,source/name)
        assert summary("Launch")["Retained"]==first["MissingOriginals"]
        shutil.rmtree(source)
        assert not summary("Launch")["Retained"]
        old=slot
        old_hash=sha(receipt)
        run("Rebuild",cancel="转换游戏方法")
        assert marker.read_text()==old.name and sha(receipt)==old_hash
        upgraded=summary("Check")["Updated"]
        assert upgraded and upgraded["Adapter"]==5 and marker.read_text()!=old.name
        assert sha(receipt)==old_hash
        slot=store/marker.read_text()
        runtime=slot/"GameRuntime"
        assert summary("Check")["Installed"]>0
        assert not summary("Check")["Updated"] and marker.read_text()==slot.name
        before=sha(slot/"verified.json")
        files=sorted(p.relative_to(runtime) for p in (runtime/"Content").rglob("*.xnb") if p.stat().st_size>16)
        a,b=files[0],files[-1]
        (runtime/a).unlink()
        live=game/b
        stat=live.stat()
        with live.open("r+b") as f:f.write(b"damage!")
        os.utime(live,ns=(stat.st_atime_ns,stat.st_mtime_ns))
        check=summary("Check")
        assert check["Restored"]==check["Installed"]==1 and check["Updated"] is None
        assert all(sha(runtime/k)==sha(game/k)==sha(steam/k) for k in [a,b])
        (game/a).unlink()
        (runtime/a).unlink()
        assert summary("Rebuild")["MissingContent"]==1 and marker.read_text()==slot.name
        d=summary("Seed")
        assert d["Seeded"]==3571 and not (partial/a).exists()
        assert not summary("Seed")["Seeded"]
        assert not os.path.samefile(partial/b,runtime/b)
        (partial/b).write_bytes(b"partial")
        assert sha(runtime/b)==sha(steam/b)
        assert not summary("Seed")["Seeded"] and (partial/b).read_bytes()==b"partial"
        (partial/a).parent.mkdir(parents=True,exist_ok=True)
        shutil.copyfile(steam/a,partial/a)
        check=summary("Check")
        assert check["Restored"]==check["Installed"]==1
        shutil.rmtree(partial)
        (runtime/a).unlink()
        (runtime/a).symlink_to(next(iter(saved)))
        run("Check",fail=True)
        (runtime/a).unlink()
        assert summary("Check")["Restored"]==1
        run("Rebuild",cancel="转换游戏方法")
        assert marker.read_text()==slot.name and sha(slot/"verified.json")==before
        d=summary("Rebuild")
        assert marker.read_text()!=slot.name and sha(slot/"verified.json")==before
        new=store/marker.read_text()
        assert all(sha(new/"Originals"/n)==h for n,h in pin["assemblies"].items())
        assert d["Updated"]["Fingerprints"]==upgraded["Fingerprints"]
        assert summary("Check")["Installed"]==0
        stale=new/"verified.json"
        stale.write_text(json.dumps({**json.loads(stale.read_bytes()),"Adapter":47}))
        assert summary("Check")["Updated"] and marker.read_text()!=new.name
        new=store/marker.read_text()
        (new/"Originals/Stardew Valley.dll").write_bytes(b"bad")
        assert summary("Rebuild")["MissingOriginals"]==1 and marker.read_text()==new.name
        print("PASS 320 upgrade, partial repair, corrupt input, link, interrupted transfer, rollback and protected data")

if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    for arg in ("suite","steam","previous","work","frame"): parser.add_argument(arg,type=Path)
    check(*(v.resolve(strict=True) for v in vars(parser.parse_args()).values()))
