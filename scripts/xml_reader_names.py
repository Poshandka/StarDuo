"""Reuse the generated save reader names for each XML name table."""
import re
from pathlib import Path


def reuse_reader_names(generated):
    source = generated.read_text(encoding='utf-8')
    reader_start = source.find(' : System.Xml.Serialization.XmlSerializationReader {')
    if reader_start < 0:
        return

    initializers = re.search(
        r'\n        protected override void InitIDs\(\) \{\n(?P<body>[^}]+)        \}\n',
        source[reader_start:],
    )
    if initializers is None:
        return
    names = dict(re.findall(
        r'^            (id\d+_\w+) = Reader\.NameTable\.Add\((@"[^\n]*")\);$',
        initializers['body'], re.MULTILINE,
    ))
    fields_end = reader_start + initializers.start()
    fields = re.search(r'(?:^        string id\d+_\w+;\n)+\Z', source[reader_start:fields_end], re.MULTILINE)
    if fields is None:
        return
    identifiers = re.findall(r'string (id\d+_\w+);', fields[0])
    if not names or set(identifiers) != names.keys() or len(names) != len(initializers['body'].splitlines()):
        return

    # Dictionary entries reuse their document's reader. Intern the generated
    # names once per name table, which also preserves reference comparisons.
    body = source[reader_start:reader_start + fields.start()]
    body = re.sub(r'\(object\)(id\d+_\w+)\b', r'(object)readerNames.\1', body)
    declarations = ''.join(f'            public readonly string {name};\n' for name in names)
    assignments = ''.join(f'                {name} = table.Add({literal});\n' for name, literal in names.items())
    cache = f'''        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<System.Xml.XmlNameTable, ReaderNames> namesByTable = new();
        private ReaderNames readerNames;

        protected override void InitIDs() {{
            readerNames = namesByTable.GetValue(Reader.NameTable, static table => new ReaderNames(table));
        }}

        private sealed class ReaderNames {{
{declarations}
            public ReaderNames(System.Xml.XmlNameTable table) {{
{assignments}            }}
        }}
'''
    generated.write_text(source[:reader_start] + body + cache + source[reader_start+initializers.end():],
                         encoding='utf-8')


if __name__ == "__main__":
    import sys
    reuse_reader_names(Path(sys.argv[1]))
