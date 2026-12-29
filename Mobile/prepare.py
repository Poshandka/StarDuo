"""Build the mobile form of the same AssemblyPreparation tool and verified asset list."""
import hashlib
import json
import sys
from pathlib import Path


def prepare(game_assets, out):
    src = Path(__file__).resolve().parents[1]
    out.mkdir(exist_ok=True, parents=True)
    s=(src/'AssemblyPreparation/Program.cs').read_text()
    first = 'string? pairedTile ='
    assert s.count(first)==1 and 'class EmbeddedTool' not in s
    s=s.replace(first,'''internal static class EmbeddedTool {
    internal static int Run(string[] args, TextWriter report) {
    ''' + first)
    s=s.replace('Console.WriteLine(', 'report.WriteLine(')
    for name in ('object','PreparedXmlSerializers'):
        needle='resolver.AddSearchDirectory(Path.GetDirectoryName(typeof('+name+').Assembly.Location)!);'
        assert needle in s
        s=s.replace(needle,'if (!string.IsNullOrEmpty(typeof('+name+').Assembly.Location)) '+needle)
    s=s.replace('using var resolver = new DefaultAssemblyResolver();','using var resolver = new DefaultAssemblyResolver();\nresolver.AddSearchDirectory(AppContext.BaseDirectory);')
    path=out/'Adapter.g.cs'
    content='#nullable enable\n'+s+'\n}}\n'
    if not path.exists() or path.read_text()!=content: path.write_text(content)

    # Private build metadata only. Pin the aggregate before the per-file
    # digests can be used for repairs, even if the device's index is damaged.
    pin = json.loads((src/"packaging/windows-steam.json").read_bytes())
    entries = []
    for file in sorted(game_assets.rglob("*")):
        if file.is_symlink():
            raise SystemExit("unsupported link in Content")
        if not file.is_file() or file.name in (".DS_Store", "Thumbs.db"):
            continue
        name = "Content/"+file.relative_to(game_assets).as_posix()
        if any(c in name for c in "\r\n\0\\"):
            raise SystemExit("unexpected Content path")
        with file.open('rb') as stream:
            entries.append(name + "\0" + hashlib.file_digest(stream, "sha256").hexdigest() + "\n")
    tree = "".join(sorted(entries)).encode("utf-8")
    if len(entries)!=pin["contentFiles"] or hashlib.sha256(tree).hexdigest()!=pin["contentSHA256"]:
        raise SystemExit("unrecognized local game resources")
    path=out/"Content.sha256"
    if not path.exists() or path.read_bytes()!=tree:
        path.write_bytes(tree)


if __name__ == '__main__':
    prepare(Path(sys.argv[1]), Path(sys.argv[2]))
