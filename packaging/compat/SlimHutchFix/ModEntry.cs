using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using System.Security.Cryptography;

namespace StarDuo.SlimHutchFix;

public sealed class ModEntry : Mod
{
    // 1.6 already has a 7x4 footprint with a door at (3,3). The older
    // artwork is one column narrower than the building's 112px source rect.
    public override void Entry(IModHelper helper)
    {
        helper.Events.Content.AssetRequested += (_, e) =>
        {
            if (!e.NameWithoutLocale.IsEquivalentTo("Buildings/Slime Hutch") ||
                helper.ModRegistry.Get("Wellbott.SlimHutch")?.Manifest.Version.ToString() != "1.1.0")
                return;
            e.Edit(asset =>
            {
                var image = asset.AsImage();
                if (image.Data.Width != 111 || image.Data.Height != 112) return;
                // Fingerprint the resolved opaque pixels, so a different paint
                // or texture pack wins. No work in the per-frame draw path.
                Color[] pixels = new Color[111 * 112];
                image.Data.GetData(pixels);
                byte[] bytes = new byte[pixels.Length * 4];
                for (int i = 0; i < pixels.Length; i++)
                {
                    var c = pixels[i];
                    if (c.A != 255) continue;
                    bytes[4*i] = c.R;
                    bytes[4*i+1] = c.G;
                    bytes[4*i+2] = c.B;
                    bytes[4*i+3] = c.A;
                }
                if (Convert.ToHexString(SHA256.HashData(bytes)) !=
                    "C2844C54B7A1D5E190B0620145BBF1DB0AD8917EFA19CB493E2E37F18C72F3BA") return;
                if (image.ExtendImage(112, 112))
                    image.Data.SetData(0, new Rectangle(111, 0, 1, 112), new Color[112], 0, 112);
            }, AssetEditPriority.Late);
        };
    }
}
