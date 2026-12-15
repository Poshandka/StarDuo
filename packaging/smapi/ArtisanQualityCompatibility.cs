using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewModdingAPI.Events;

namespace StardewModdingAPI.Framework.ModLoading;

internal static class ArtisanQualityCompatibility
{
    private static readonly Guid SupportedBuild = new("5b1d0d78-3dbd-4eb7-9f95-d4e38e9f424a");

    // Normal-priority content edits can replace whole output rules after JAS has
    // visited them. Run JAS's own editor once on the resulting data, so its
    // machine selection, user options and exception handling still apply.
    internal static bool TryApply(string modId, string version, ModuleDefinition module)
    {
        if (modId != "JAS.ArtisanProductsCopyQuality" || version != "1.1.1" ||
            module.Mvid != SupportedBuild || module.Assembly?.Name.Name != "ArtisanProductsCopyQuality")
            return false;

        var method = module.GetType("ArtisanProductsCopyQuality.ModEntry")?.Methods.FirstOrDefault(m =>
            m.FullName == "System.Void ArtisanProductsCopyQuality.ModEntry::AssetRequested(System.Object,StardewModdingAPI.Events.AssetRequestedEventArgs)");
        if (method?.HasBody != true)
            return false;

        // Check the delegate and the entire argument tail. The earlier ldc.i4.0
        // belongs to IsEquivalentTo and must not change.
        var il = method.Body.Instructions;
        if (il.Count != 14 || il[2].OpCode != OpCodes.Ldstr || il[2].Operand is not "Data/Machines" ||
            il[8].OpCode != OpCodes.Ldftn || il[8].Operand is not MethodReference editor ||
            editor.FullName != "System.Void ArtisanProductsCopyQuality.ModEntry::EditMachines(StardewModdingAPI.IAssetData)" ||
            il[9].OpCode != OpCodes.Newobj || il[10].OpCode != OpCodes.Ldc_I4_0 ||
            il[11].OpCode != OpCodes.Ldnull || il[12].OpCode != OpCodes.Callvirt ||
            il[12].Operand is not MethodReference edit ||
            edit.FullName != "System.Void StardewModdingAPI.Events.AssetRequestedEventArgs::Edit(System.Action`1<StardewModdingAPI.IAssetData>,StardewModdingAPI.Events.AssetEditPriority,System.String)")
            return false;

        il[10].OpCode = OpCodes.Ldc_I4;
        il[10].Operand = (int)AssetEditPriority.Late;
        return true;
    }
}
