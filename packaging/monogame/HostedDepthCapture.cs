using System;

namespace Microsoft.Xna.Framework.Graphics
{
    public static partial class HostedDynamicShader
    {
        public delegate void DepthQuad(object item, in VertexPositionColorTexture tl, in VertexPositionColorTexture tr,
            in VertexPositionColorTexture bl, in VertexPositionColorTexture br);

        public static void RecordDepthBatch(object[] items, int count, bool capture, bool skipFlatGround, bool captureShadow,
            Texture2D upperShadow, Texture2D lowerShadow, float centerY, float magnify, float strength,
            DepthQuad copy, DepthQuad copyShadow)
        {
            int unused = 0;
            RecordDepthBatchDirect(items, count, capture, skipFlatGround, captureShadow, upperShadow, lowerShadow,
                centerY, magnify, strength, copy, copyShadow, ref unused, Array.Empty<Texture2D>(),
                Array.Empty<VertexPositionColorTexture>(), Array.Empty<float>(), Array.Empty<float>(),
                Array.Empty<float>(), Array.Empty<float>());
        }

        // Write into the renderer's own arrays. No extra frame buffer, no
        // additional submission and no cached state across calls or warps.
        public static void RecordDepthBatchDirect(object[] items, int count, bool capture, bool skipFlatGround,
            bool captureShadow, Texture2D upperShadow, Texture2D lowerShadow, float centerY, float magnify, float strength,
            DepthQuad copy, DepthQuad copyShadow, ref int used, Texture2D[] textures, VertexPositionColorTexture[] vertices,
            float[] nearest, float[] farthest, float[] top, float[] bottom)
        {
            int tagged = -1;
            for (int index = 0; index < count; index++)
            {
                var item = (SpriteBatchItem)items[index];
                ref var tl = ref item.vertexTL;
                ref var tr = ref item.vertexTR;
                ref var bl = ref item.vertexBL;
                ref var br = ref item.vertexBR;
                float a = tl.Position.Z, b = tr.Position.Z, c = bl.Position.Z, d = br.Position.Z;
                if (!(a < 0 || b < 0 || c < 0 || d < 0))
                    continue;

                if (capture && a < 0 && b < 0 && c < 0 && d < 0)
                {
                    if (!skipFlatGround || !FlatDepth(tl.Position, tr.Position, bl.Position, br.Position,
                        centerY, magnify, strength))
                    {
                        // Overflow runs the mod's normal resize. Continue via
                        // that same callback for the rest of this batch since
                        // our array snapshots still refer to the old buffers.
                        int slot = used;
                        bool flat = a == b && a == c && a == d;
                        if ((uint)slot >= (uint)textures.Length)
                            copy(item, in tl, in tr, in bl, in br);
                        else if (flat && (tagged < 0 || !ReferenceEquals(item.Texture, textures[tagged])))
                        {
                            copy(item, in tl, in tr, in bl, in br);
                            // Exact flat sprite tags depend on the character
                            // set and texture in this draw, never on UV or Z.
                            // Do not cache custom texture implementations.
                            tagged = item.Texture?.GetType() == typeof(Texture2D) ? slot : -1;
                        }
                        else
                        {
                            int v = slot * 4;
                            used++;
                            textures[slot] = item.Texture;
                            vertices[v] = tl;
                            vertices[v + 1] = tr;
                            vertices[v + 2] = bl;
                            vertices[v + 3] = br;
                            if (flat)
                            {
                                int from = tagged * 4;
                                vertices[v].Color = vertices[from].Color;
                                vertices[v + 1].Color = vertices[from + 1].Color;
                                vertices[v + 2].Color = vertices[from + 2].Color;
                                vertices[v + 3].Color = vertices[from + 3].Color;
                            }
                            // Non-flat faces are classified by MarkProjectedDepth.
                            // Preserve the pinned mod's pairwise comparison and
                            // multiplication order, including signed zero.
                            nearest[slot] = -2f * Max4(a, b, c, d);
                            farthest[slot] = -2f * Min4(a, b, c, d);
                            top[slot] = Min4(tl.Position.Y, tr.Position.Y, bl.Position.Y, br.Position.Y);
                            bottom[slot] = Max4(tl.Position.Y, tr.Position.Y, bl.Position.Y, br.Position.Y);
                        }
                    }
                    else if (captureShadow && item.Texture != null && (item.Texture == upperShadow || item.Texture == lowerShadow))
                        copyShadow(item, in tl, in tr, in bl, in br);
                }
                tl.Position.Z = MathF.Max(a, 0);
                tr.Position.Z = MathF.Max(b, 0);
                bl.Position.Z = MathF.Max(c, 0);
                br.Position.Z = MathF.Max(d, 0);
            }
        }

        private static float Min4(float a, float b, float c, float d)
        {
            float x = a < b ? a : b, y = c < d ? c : d;
            return x < y ? x : y;
        }

        private static float Max4(float a, float b, float c, float d)
        {
            float x = a > b ? a : b, y = c > d ? c : d;
            return x > y ? x : y;
        }

        private static bool FlatDepth(in Vector3 tl, in Vector3 tr, in Vector3 bl, in Vector3 br,
            float centerY, float magnify, float strength)
        {
            float topDepth = GroundDistance(tl.Y, centerY, magnify, strength);
            if (MathF.Abs(-2 * tl.Z - topDepth) >= .002f)
                return false;
            float rightTopDepth = tr.Y == tl.Y ? topDepth : GroundDistance(tr.Y, centerY, magnify, strength);
            if (MathF.Abs(-2 * tr.Z - rightTopDepth) >= .002f)
                return false;
            float bottomDepth = GroundDistance(bl.Y, centerY, magnify, strength);
            if (MathF.Abs(-2 * bl.Z - bottomDepth) >= .002f)
                return false;
            float rightBottomDepth = br.Y == bl.Y ? bottomDepth : GroundDistance(br.Y, centerY, magnify, strength);
            return MathF.Abs(-2 * br.Z - rightBottomDepth) < .002f;
        }

        private static float GroundDistance(float y, float centerY, float magnify, float strength)
        {
            float offset = y - centerY;
            float scale = MathF.Max(magnify + strength * offset / centerY, .2f);
            float groundY = centerY + offset / scale;
            return MathF.Max(1 + strength * (centerY - groundY) / centerY, .2f);
        }
    }
}
