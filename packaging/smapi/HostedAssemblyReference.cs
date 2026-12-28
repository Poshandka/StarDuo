using System;
using System.Collections.Generic;
using System.IO;
using Mono.Cecil;

namespace StardewModdingAPI.Framework.ModLoading;

/// <summary>Keep resolver metadata without retaining every decoded instruction until the last mod.</summary>
internal static class HostedAssemblyReference
{
    internal static readonly bool Enabled = OperatingSystem.IsIOS()
        && Environment.GetEnvironmentVariable("STARDUO_KEEP_CECIL_GRAPHS") != "1";

    // Called only after validation, rewriting, runtime load and path registration.
    // Keep the loader's resolver and the exact image for later cross-mod lookups.
    // Never reopen the mod path, rerun a patch, or swap the runtime assembly.
    internal static AssemblyDefinition ForResolver(AssemblyDefinition original, byte[] image,
        IAssemblyResolver resolver, HashSet<IDisposable> owned)
    {
        // Small helper DLLs gain little from a second parse. Only release objects
        // the loader owns. PDBs have already been passed to the runtime alongside
        // the rewritten bytes; the resolver needs no symbols for metadata lookups.
        if (image.Length < 16 * 1024 || !owned.Contains(original))
            return original;

        AssemblyDefinition? deferred = null;
        try
        {
            if (original.Modules.Count != 1 || !ReferenceEquals(original.MainModule.AssemblyResolver, resolver))
                return original;

            // The backing array is immutable here. The memory stream owns no file handle.
            deferred = AssemblyDefinition.ReadAssembly(new MemoryStream(image, writable: false),
                new ReaderParameters(ReadingMode.Deferred) { AssemblyResolver = resolver, ReadSymbols = false });
            if (deferred.MainModule.Mvid != original.MainModule.Mvid
                || deferred.Name.FullName != original.Name.FullName
                || deferred.MainModule.Name != original.MainModule.Name)
            {
                deferred.Dispose();
                return original;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // An optional second parse must not turn a working mod into a load failure.
            deferred?.Dispose();
            return original;
        }

        owned.Add(deferred);
        owned.Remove(original);
        original.Dispose();
        return deferred;
    }
}
