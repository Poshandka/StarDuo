using System;
using System.Collections;
using System.Collections.Generic;
using xTile.Layers;
using xTile.Tiles;

namespace StardewModdingAPI.Framework.ModLoading;

/// <summary>Keep the cable station panorama in one projection even where its layer changes.</summary>
internal static class RidgePanorama
{
    private const int Columns = 93;
    private const int Rows = 40;

    internal static bool IsCliff(string? name) => name is "Custom_Ridgeside_RSVCliff"
        or "Custom_Ridgeside_RSVCliff_AlissaDate" or "Custom_Ridgeside_RSVCliff_FayeDate";

    // Called once per map build, before DynamicShader resolves the ground and binds sheet textures.
    // Only the local index changes. Buildings still blocks movement and the rail and station
    // keep their independent geometry. A user-supplied rule always wins.
    internal static bool TryFit(xTile.Map? map, Dictionary<TileSheet, int> sheetIds, IList semantics)
    {
        if (map?.GetLayer("Back") is not { LayerWidth: 108, LayerHeight: 40 } back
            || map.GetLayer("Buildings") is not { LayerWidth: 108, LayerHeight: 40 } wall
            || map.GetTileSheet("spring_zrsvwideview") is not { SheetWidth: Columns, SheetHeight: Rows } sky
            || !OriginalSheet(sky.ImageSource)
            || !sheetIds.TryGetValue(sky, out int slot) || slot <= 0 || slot >= semantics.Count
            || semantics.IsReadOnly || semantics[slot] != null)
            return false;

        // Adjacent parts of one painted sky. At (51,10) there is no Back tile behind
        // the Buildings pixel. Projecting that tile as a wall exposes the clear colour.
        bool Part(Layer layer, int x, int y, int index) => layer.Tiles[x, y] is StaticTile tile
            && tile.TileSheet == sky && tile.TileIndex == index;
        if (!Part(back, 50, 10, 965) || !Part(back, 50, 11, 1058) || back.Tiles[51, 10] != null
            || !Part(wall, 50, 9, 872) || !Part(wall, 51, 9, 873)
            || !Part(wall, 51, 10, 966) || !Part(wall, 51, 11, 1059))
            return false;

        Type[] args = semantics.GetType().GetGenericArguments();
        if (args.Length != 1 || args[0].FullName != "DynamicShader.Core.Rendering.Perspective.TileSheetSemantics")
            return false;
        const sbyte flat = -1;
        var offsets = new sbyte[Columns * Rows];
        Array.Fill(offsets, flat);
        if (Activator.CreateInstance(args[0], "zrsvwideview", Columns, offsets, flat) is not { } local)
            return false;
        semantics[slot] = local;
        return true;
    }

    private static bool OriginalSheet(string source)
    {
        if (source.StartsWith("Maps/", StringComparison.Ordinal)) source = source.Substring(5);
        return source is "spring_zrsvwideview" or "summer_zrsvwideview" or "fall_zrsvwideview" or "winter_zrsvwideview";
    }
}
