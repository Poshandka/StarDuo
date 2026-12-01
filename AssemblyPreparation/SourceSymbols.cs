using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

// Keep the original metadata and embedded PDB together. Portable PDB local
// scopes refer to MethodDef rows, which change when game methods are prepared.
internal static class SourceSymbols
{
    internal static int WriteImage(string source, string target)
    {
        using var stream = File.OpenRead(source);
        using var original = new PEReader(stream);
        var entry = original.ReadDebugDirectory().SingleOrDefault(row => row.Type == DebugDirectoryEntryType.EmbeddedPortablePdb);
        if (entry.Type != DebugDirectoryEntryType.EmbeddedPortablePdb)
            return 0;

        var metadata = original.GetMetadata();
        var pdb = original.GetEntireImage().GetContent(entry.DataPointer, entry.DataSize);
        var reader = original.GetMetadataReader();
        var id = new BlobContentId(reader.GetGuid(reader.GetModuleDefinition().Mvid), 0);
        var image = new BlobBuilder();
        new SymbolImage(metadata.GetContent(), entry, pdb, id).Serialize(image);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using var output = File.Create(target);
        image.WriteContentTo(output);
        return image.Count;
    }

    // A PEReader-compatible image representing just the original definitions
    // and debug data. The generated file contains no game method bodies.
    private sealed class SymbolImage(ImmutableArray<byte> metadata, DebugDirectoryEntry entry,
        ImmutableArray<byte> pdb, BlobContentId id)
        : PEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.Dll | Characteristics.ExecutableImage), _ => id)
    {
        private const int CorHeaderSize = 72;
        private const int DebugDirectorySize = 28;
        private readonly PEDirectoriesBuilder directories = new();

        protected override ImmutableArray<Section> CreateSections()
            => [new Section(".text", SectionCharacteristics.ContainsInitializedData | SectionCharacteristics.MemRead)];

        protected override PEDirectoriesBuilder GetDirectories() => directories;

        protected override BlobBuilder SerializeSection(string name, SectionLocation location)
        {
            var section = new BlobBuilder();
            directories.CorHeaderTable = new DirectoryEntry(location.RelativeVirtualAddress, CorHeaderSize);
            section.WriteInt32(CorHeaderSize);
            section.WriteUInt16(2);
            section.WriteUInt16(5);
            section.WriteInt32(location.RelativeVirtualAddress + CorHeaderSize);
            section.WriteInt32(metadata.Length);
            section.WriteUInt32((uint)CorFlags.ILOnly);
            // Entry point and the remaining optional CLI directories are empty.
            section.WriteBytes(0, CorHeaderSize - section.Count);
            section.WriteBytes(metadata);
            section.Align(4);

            directories.DebugTable = new DirectoryEntry(location.RelativeVirtualAddress + section.Count, DebugDirectorySize);
            int pdbOffset = section.Count + DebugDirectorySize;
            section.WriteUInt32(0); // Characteristics
            section.WriteUInt32(entry.Stamp);
            section.WriteUInt16(entry.MajorVersion);
            section.WriteUInt16(entry.MinorVersion);
            section.WriteInt32((int)entry.Type);
            section.WriteInt32(pdb.Length);
            section.WriteInt32(location.RelativeVirtualAddress + pdbOffset);
            section.WriteInt32(location.PointerToRawData + pdbOffset);
            section.WriteBytes(pdb);
            return section;
        }
    }
}
