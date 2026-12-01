using System;
using System.Collections.Generic;

namespace Microsoft.Xna.Framework.Graphics
{
    /// <summary>Direct MonoGame operations for the supported iOS lighting mod.</summary>
    public static class HostedDynamicShader
    {
        // Read at the display callback, after all fixed-step updates for the frame.
        public static int MinimumDrawIntervalMilliseconds { get; set; }

        private static Texture2D emptyHud;
        private static GraphicsDevice hudDevice;
        private static Func<Texture2D, float, Vector3> worldPresentation;

        public static float GetWorldScale(Texture2D scene, float renderScale, out Vector2 offset)
        {
            if (worldPresentation == null)
                worldPresentation = AppContext.GetData("Stardew.WorldPresentation") as Func<Texture2D, float, Vector3>;
            var view = worldPresentation?.Invoke(scene, renderScale) ?? new Vector3(0, 0, renderScale);
            offset = new Vector2(view.X, view.Y);
            return view.Z;
        }

        public static Texture2D CompositeHudTexture(Texture2D hud, float renderScale, float displayScale)
        {
            if (displayScale == renderScale)
                return hud;
            var device = hud.GraphicsDevice;
            if (emptyHud == null || emptyHud.IsDisposed || emptyHud.GraphicsDevice != device)
            {
                ReleaseEmptyHud(null, EventArgs.Empty);
                var texture = new Texture2D(device, 1, 1);
                try
                {
                    texture.SetData(new[] { Color.Transparent });
                }
                catch
                {
                    texture.Dispose();
                    throw;
                }
                emptyHud = texture;
                hudDevice = device;
                device.DeviceResetting += ReleaseEmptyHud;
                device.Disposing += ReleaseEmptyHud;
            }
            return emptyHud;
        }

        private static void ReleaseEmptyHud(object sender, EventArgs args)
        {
            if (emptyHud == null)
                return;
            hudDevice.DeviceResetting -= ReleaseEmptyHud;
            hudDevice.Disposing -= ReleaseEmptyHud;
            emptyHud.Dispose();
            emptyHud = null;
            hudDevice = null;
        }

        public static void DrawZoomHud(SpriteBatch batch, Texture2D hud, float uiScale, float renderScale, float displayScale)
        {
            // The mod's single UV set cannot apply the world camera and a
            // screen-space HUD simultaneously. Split only while their scales differ.
            if (displayScale == renderScale)
                return;
            batch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp,
                DepthStencilState.Default, RasterizerState.CullNone);
            try { batch.Draw(hud, Vector2.Zero, hud.Bounds, Color.White, 0, Vector2.Zero, uiScale, SpriteEffects.None, 1); }
            finally { batch.End(); }
        }

        public static bool TryDrawDepthOfFieldRegions(SpriteBatch batch, GraphicsDevice device, Effect effect,
            Texture2D source, RenderTarget2D destination, BlendState blend, SamplerState sampler,
            List<(int Top, int Bottom)> regions, int worldHeight, RasterizerState scissored)
        {
            var viewport = device.Viewport;
            if (regions.Count < 2 || worldHeight <= 0 || device.UseHalfPixelOffset ||
                SpriteBatch.globalMatrix.GetValueOrDefault(Matrix.Identity) != Matrix.Identity ||
                viewport.X != 0 || viewport.Y != 0 ||
                viewport.Width != destination.Width || viewport.Height != destination.Height ||
                effect.CurrentTechnique.Passes.Count != 1)
                return false;

            // Each blur pass uses one source and the same shader parameters for
            // every row range. Clip the geometry so one batch can replace the
            // full-size sprite and separate scissor change for each range.
            var previousScissor = device.ScissorRectangle;
            int height = destination.Height;
            bool opaque = ReferenceEquals(blend, BlendState.Opaque);
            int stripTop = -1, stripBottom = 0;
            batch.Begin(SpriteSortMode.Deferred, blend, sampler, DepthStencilState.None, RasterizerState.CullNone, effect);
            try
            {
                foreach (var region in regions)
                {
                    int top = Math.Max(0, (int)MathF.Floor((float)region.Top * height / worldHeight));
                    int bottom = Math.Min(height, (int)MathF.Ceiling((float)region.Bottom * height / worldHeight));
                    if (bottom <= top)
                        continue;

                    // Rounding can put adjacent source ranges on the same
                    // target row. Merge opaque strips and preserve blend order.
                    if (opaque && stripTop >= 0 && top >= stripTop && top <= stripBottom)
                    {
                        stripBottom = Math.Max(stripBottom, bottom);
                        continue;
                    }
                    if (stripTop >= 0)
                        batch.QueueHostedEffectStrip(source, destination.Width, height, stripTop, stripBottom);
                    stripTop = top;
                    stripBottom = bottom;
                }
                if (stripTop >= 0)
                    batch.QueueHostedEffectStrip(source, destination.Width, height, stripTop, stripBottom);
            }
            finally
            {
                try { batch.End(); }
                finally
                {
                    device.RasterizerState = scissored;
                    device.ScissorRectangle = previousScissor;
                }
            }
            return true;
        }

        private const int TileRowCapacity = 8192;
        [ThreadStatic] private static object tileRowOwner;
        [ThreadStatic] private static TileRows[] tileRows;

        private struct TileRows
        {
            public object Semantics;
            public int X, Y, Sheet, Tile, Roof;
            public float Left, Right;
            public int Result;
        }

        private static int TileRowSlot(int x, int y, int sheet, int tile)
            => unchecked(x * 73856093 ^ y * 19349663 ^ sheet * 83492791 ^ tile * 105943) & (TileRowCapacity - 1);

        public static int ReadTileRows(object resolver, int x, int y, object semantics, int sheet, int tile,
            out float left, out float right, out int roof)
        {
            left = right = -1;
            roof = -1;
            if (!ReferenceEquals(tileRowOwner, resolver))
            {
                tileRowOwner = resolver;
                if (tileRows == null)
                    tileRows = new TileRows[TileRowCapacity];
                else
                    Array.Clear(tileRows, 0, tileRows.Length);
            }
            ref var found = ref tileRows[TileRowSlot(x, y, sheet, tile)];
            if (found.Result == 0 || found.X != x || found.Y != y || found.Sheet != sheet || found.Tile != tile ||
                !ReferenceEquals(found.Semantics, semantics))
                return -1;
            left = found.Left;
            right = found.Right;
            roof = found.Roof;
            return found.Result - 1;
        }

        public static void RememberTileRows(object resolver, int x, int y, object semantics, int sheet, int tile,
            ref float left, ref float right, ref int roof, bool upright)
        {
            if (!ReferenceEquals(tileRowOwner, resolver))
                return;
            tileRows[TileRowSlot(x, y, sheet, tile)] = new TileRows
            {
                X = x, Y = y, Semantics = semantics, Sheet = sheet, Tile = tile,
                Left = left, Right = right, Roof = roof, Result = upright ? 2 : 1
            };
        }

        public static ref VertexPositionColorTexture TopLeft(object item) => ref ((SpriteBatchItem)item).vertexTL;
        public static ref VertexPositionColorTexture TopRight(object item) => ref ((SpriteBatchItem)item).vertexTR;
        public static ref VertexPositionColorTexture BottomLeft(object item) => ref ((SpriteBatchItem)item).vertexBL;
        public static ref VertexPositionColorTexture BottomRight(object item) => ref ((SpriteBatchItem)item).vertexBR;
        public static Texture2D GetTexture(object item) => ((SpriteBatchItem)item).Texture;
        public static float GetSortKey(object item) => ((SpriteBatchItem)item).SortKey;

        public readonly struct GroundTerrain
        {
            internal readonly int Width, Height;
            internal readonly float[] Corners, Floor, Bottom;
            internal readonly bool HasGullies;

            public GroundTerrain(int width, int height, float[] corners, float[] floor, float[] bottom, int gullies)
            {
                Width = width;
                Height = height;
                Corners = corners;
                Floor = floor;
                Bottom = bottom;
                HasGullies = gullies > 0;
            }
        }

        private struct GroundCamera
        {
            public GroundTerrain Terrain;
            public float PadX, PadY, ViewX, ViewY, CenterX, CenterY, Strength, Magnify, Reference;
            public bool EncodeDepth;
        }

        private struct GroundCorner
        {
            public int Generation, CellX, CellY;
            public float X, Y;
            public Vector3 Projected;
        }

        [ThreadStatic] private static GroundCorner[] groundCorners;
        [ThreadStatic] private static int groundGeneration;

        // The ground layer projects every ordinary 64px map tile the same way.
        // Stop at the first other sprite so the mod still classifies, splits,
        // and draws that sprite in its original position in the batch.
        public static int ProjectBackgroundTiles(object[] items, int index, int end, GroundTerrain terrain,
            float padX, float padY, float viewportX, float viewportY, float centerX, float centerY,
            float strength, float magnify, float elevationReference, bool encodeDepth)
        {
            var camera = new GroundCamera { Terrain = terrain, PadX = padX, PadY = padY, ViewX = viewportX, ViewY = viewportY,
                CenterX = centerX, CenterY = centerY, Strength = strength, Magnify = magnify,
                Reference = elevationReference, EncodeDepth = encodeDepth };
            const int capacity = 2048;
            if (groundCorners == null)
                groundCorners = new GroundCorner[capacity];
            if (++groundGeneration == 0)
            {
                Array.Clear(groundCorners, 0, groundCorners.Length);
                groundGeneration = 1;
            }
            for (; index < end; index++)
            {
                var item = (SpriteBatchItem)items[index];
                ref var tl = ref item.vertexTL.Position;
                ref var tr = ref item.vertexTR.Position;
                ref var bl = ref item.vertexBL.Position;
                ref var br = ref item.vertexBR.Position;
                if (tr.X != tl.X + 64 || tr.Y != tl.Y || bl.X != tl.X || bl.Y != tl.Y + 64 ||
                    br.X != tr.X || br.Y != bl.Y)
                    break;
                int cellX = terrain.HasGullies ? (int)MathF.Floor(((tl.X + br.X) * .5f - padX + viewportX) / 64) : -1;
                int cellY = terrain.HasGullies ? (int)MathF.Floor(((tl.Y + br.Y) * .5f - padY + viewportY) / 64) : -1;
                ProjectCorner(ref tl, cellX, cellY, in camera);
                ProjectCorner(ref tr, cellX, cellY, in camera);
                ProjectCorner(ref bl, cellX, cellY, in camera);
                ProjectCorner(ref br, cellX, cellY, in camera);
            }
            return index;
        }

        private static void ProjectCorner(ref Vector3 point, int cellX, int cellY, in GroundCamera camera)
        {
            // Adjacent tiles generally share two or four vertices. A generation
            // spans only one run, with one camera, terrain and projection.
            int slot = unchecked(((int)point.X >> 6) + 97 * ((int)point.Y >> 6)) & (groundCorners.Length - 1);
            ref var entry = ref groundCorners[slot];
            if (entry.Generation == groundGeneration && entry.X == point.X && entry.Y == point.Y &&
                entry.CellX == cellX && entry.CellY == cellY)
            {
                WriteCorner(ref point, entry.Projected, camera.EncodeDepth);
                return;
            }
            entry.Generation = groundGeneration;
            entry.X = point.X;
            entry.Y = point.Y;
            entry.CellX = cellX;
            entry.CellY = cellY;
            point.X -= camera.PadX;
            point.Y -= camera.PadY;
            ref readonly var terrain = ref camera.Terrain;
            float lift = terrain.Corners == null ? 0 : MathF.Max(-MathF.Max(point.Y + camera.PadY, 0),
                SampleTerrain(point.X + camera.ViewX, point.Y + camera.ViewY, cellX, cellY,
                    terrain.Width, terrain.Height, terrain.Corners, terrain.Floor, terrain.Bottom) - camera.Reference);
            ApplyProjection(ref point, point.Y + lift, camera.CenterX, camera.CenterY,
                camera.Strength, camera.Magnify, camera.EncodeDepth);
            entry.Projected = point;
        }

        public static float SampleTerrain(float worldX, float worldY, int hintX, int hintY,
            int width, int height, float[] corners, float[] floor, float[] bottom)
        {
            float x = worldX / 64, y = worldY / 64;
            if (floor != null)
            {
                bool useHint = hintX >= 0 && hintY >= 0 &&
                    worldX >= hintX * 64f - 1 && worldX <= (hintX + 1) * 64f + 1 &&
                    worldY >= hintY * 64f - 1 && worldY <= (hintY + 1) * 64f + 1;
                int cx = useHint ? hintX : (int)MathF.Floor(x);
                int cy = useHint ? hintY : (int)MathF.Floor(y);
                if ((uint)cx < (uint)width && (uint)cy < (uint)height)
                {
                    int cell = cx + cy * width;
                    if (!float.IsNaN(floor[cell]))
                    {
                        float u = Math.Clamp(x - cx, 0, 1), v = Math.Clamp(y - cy, 0, 1);
                        int corner = cell + cy;
                        float north = Lerp(corners[corner], corners[corner + 1], u);
                        float south = Lerp(corners[corner + width + 1], corners[corner + width + 2], u);
                        float lip = cy > 0 && float.IsNaN(floor[cell - width]) ? north : floor[cell];
                        float foot = cy + 1 < height && float.IsNaN(floor[cell + width]) ? south : bottom[cell];
                        return MathF.Min(Lerp(lip, foot, v), Lerp(north, south, v));
                    }
                }
            }
            x = Math.Clamp(x, 0, width);
            y = Math.Clamp(y, 0, height);
            int i = Math.Min((int)x, width - 1), j = Math.Min((int)y, height - 1);
            int top = i + j * (width + 1), lower = top + width + 1;
            return Lerp(Lerp(corners[top], corners[top + 1], x - i),
                Lerp(corners[lower], corners[lower + 1], x - i), y - j);
        }

        private static float Lerp(float a, float b, float amount) => a + (b - a) * amount;

        public static void MeasureQuad(in VertexPositionColorTexture tl, in VertexPositionColorTexture tr,
            in VertexPositionColorTexture bl, in VertexPositionColorTexture br,
            out float left, out float right, out float top, out float bottom)
        {
            left = MathF.Min(MathF.Min(tl.Position.X, tr.Position.X), MathF.Min(bl.Position.X, br.Position.X));
            right = MathF.Max(MathF.Max(tl.Position.X, tr.Position.X), MathF.Max(bl.Position.X, br.Position.X));
            top = MathF.Min(MathF.Min(tl.Position.Y, tr.Position.Y), MathF.Min(bl.Position.Y, br.Position.Y));
            bottom = MathF.Max(MathF.Max(tl.Position.Y, tr.Position.Y), MathF.Max(bl.Position.Y, br.Position.Y));
        }

        public static bool ProjectTerrainTile(ref Vector3 tl, ref Vector3 tr, ref Vector3 bl, ref Vector3 br,
            int originX, int originY, int firstColumn, int firstRow, int columns, int rows,
            Vector3[] corners, bool[] readyRows, Action<int> prepareRow, bool encodeDepth)
        {
            int gridX = (int)tl.X + originX;
            int gridY = (int)tl.Y + originY;
            float right = tl.X + 64;
            float bottom = tl.Y + 64;
            // Only accept complete, axis-aligned tiles whose four corners
            // use the projection's existing terrain grid.
            if (((gridX | gridY) & 63) != 0 || tl.X != gridX - originX || tl.Y != gridY - originY ||
                tr.X != right || tr.Y != tl.Y || bl.X != tl.X || bl.Y != bottom || br.X != right || br.Y != bottom)
                return false;
            int x = gridX / 64 - firstColumn;
            int y = gridY / 64 - firstRow;
            if ((uint)x >= (uint)(columns - 1) || (uint)y >= (uint)(rows - 1))
                return false;
            if (!readyRows[y])
                prepareRow(y);
            if (!readyRows[y + 1])
                prepareRow(y + 1);
            int upper = y * columns + x;
            int lower = upper + columns;
            WriteCorner(ref tl, corners[upper], encodeDepth);
            WriteCorner(ref tr, corners[upper + 1], encodeDepth);
            WriteCorner(ref bl, corners[lower], encodeDepth);
            WriteCorner(ref br, corners[lower + 1], encodeDepth);
            return true;
        }

        private static void WriteCorner(ref Vector3 position, Vector3 corner, bool encodeDepth)
        {
            position.X = corner.X;
            position.Y = corner.Y;
            if (encodeDepth)
                position.Z = corner.Z;
        }

        public delegate void DepthQuad(object item, in VertexPositionColorTexture tl, in VertexPositionColorTexture tr,
            in VertexPositionColorTexture bl, in VertexPositionColorTexture br);

        [ThreadStatic] private static int[] depthSlots;

        // This depth pass uses component-wise MAX blending. Exact repeats give the
        // same pixels even if another texture was submitted between them.
        public static void MarkDepthVisibility(VertexPositionColorTexture[] vertices, Texture2D[] textures,
            int count, int width, int height, ref byte[] visible)
        {
            if (visible == null || visible.Length < count)
                visible = new byte[textures.Length];
            if (depthSlots == null)
                depthSlots = new int[4096];
            Array.Clear(depthSlots, 0, depthSlots.Length);
            for (int i = 0; i < count; i++)
            {
                int v = i * 4;
                ref var a = ref vertices[v].Position;
                ref var b = ref vertices[v + 1].Position;
                ref var c = ref vertices[v + 2].Position;
                ref var d = ref vertices[v + 3].Position;
                visible[i] = 0;
                if (textures[i] == null || (a.X < -1 && b.X < -1 && c.X < -1 && d.X < -1) ||
                    (a.X > width + 1f && b.X > width + 1f && c.X > width + 1f && d.X > width + 1f) ||
                    (a.Y < -1 && b.Y < -1 && c.Y < -1 && d.Y < -1) ||
                    (a.Y > height + 1f && b.Y > height + 1f && c.Y > height + 1f && d.Y > height + 1f))
                    continue;
                uint hash = unchecked((uint)BitConverter.SingleToInt32Bits(a.X) * 2654435761u ^
                    (uint)BitConverter.SingleToInt32Bits(a.Y) * 2246822519u);
                int slot = (int)((hash ^ (hash >> 16)) & (uint)(depthSlots.Length - 1));
                int previous = depthSlots[slot] - 1;
                bool flat = a.Z == b.Z && a.Z == c.Z && a.Z == d.Z;
                if (previous >= 0 && ReferenceEquals(textures[previous], textures[i]) &&
                    (!flat || vertices[previous * 4].Color.R == vertices[v].Color.R) &&
                    SameDepthVertex(vertices, v, previous * 4) && SameDepthVertex(vertices, v + 1, previous * 4 + 1) &&
                    SameDepthVertex(vertices, v + 2, previous * 4 + 2) && SameDepthVertex(vertices, v + 3, previous * 4 + 3))
                    continue;
                depthSlots[slot] = i + 1;
                // Flat sprites are tagged at capture time, when the mod knows
                // which character owns the texture. Slopes only depend on geometry.
                visible[i] = flat ? (byte)1 : (byte)2;
            }
        }

        // Surface tags for a flat sprite are checked separately.
        private static bool SameDepthVertex(VertexPositionColorTexture[] vertices, int a, int b)
            => vertices[a].Position == vertices[b].Position && vertices[a].TextureCoordinate == vertices[b].TextureCoordinate;

        public static void RecordDepthBatch(object[] items, int count, bool capture, bool skipFlatGround, bool captureShadow,
            Texture2D upperShadow, Texture2D lowerShadow, float centerY, float magnify, float strength,
            DepthQuad copy, DepthQuad copyShadow)
        {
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
                        copy(item, in tl, in tr, in bl, in br);
                    else if (captureShadow && item.Texture != null && (item.Texture == upperShadow || item.Texture == lowerShadow))
                        copyShadow(item, in tl, in tr, in bl, in br);
                }
                tl.Position.Z = MathF.Max(a, 0);
                tr.Position.Z = MathF.Max(b, 0);
                bl.Position.Z = MathF.Max(c, 0);
                br.Position.Z = MathF.Max(d, 0);
            }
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

        public static void ProjectUprightQuad(ref Vector3 tl, ref Vector3 tr, ref Vector3 bl, ref Vector3 br,
            float row, float padX, float padTop, float centerX, float centerY, float strength, float magnify, bool encodeDepth)
        {
            float scale = ScaleForRow(row, centerY, strength, magnify);
            OffsetAndScale(ref tl, padX, padTop, scale, centerX, centerY, magnify, encodeDepth);
            OffsetAndScale(ref tr, padX, padTop, scale, centerX, centerY, magnify, encodeDepth);
            OffsetAndScale(ref bl, padX, padTop, scale, centerX, centerY, magnify, encodeDepth);
            OffsetAndScale(ref br, padX, padTop, scale, centerX, centerY, magnify, encodeDepth);
        }

        private static void OffsetAndScale(ref Vector3 position, float padX, float padTop, float scale,
            float centerX, float centerY, float magnify, bool encodeDepth)
        {
            position.X -= padX;
            position.Y -= padTop;
            ApplyScale(ref position, scale, centerX, centerY, magnify, encodeDepth);
        }

        public static void ApplyProjection(ref Vector3 position, float row, float centerX, float centerY,
            float strength, float magnify, bool encodeDepth)
            => ApplyScale(ref position, ScaleForRow(row, centerY, strength, magnify), centerX, centerY, magnify, encodeDepth);

        private static float ScaleForRow(float row, float centerY, float strength, float magnify)
        {
            float denominator = 1 + strength * (centerY - row) / centerY;
            if (denominator < 0.2f)
                denominator = 0.2f;
            return (magnify - denominator) / denominator;
        }

        public static void ApplyScale(ref Vector3 position, float scale, float centerX, float centerY,
            float magnify, bool encodeDepth)
        {
            position.X += (position.X - centerX) * scale;
            position.Y += (position.Y - centerY) * scale;
            if (encodeDepth)
                position.Z = -0.5f * magnify / (1 + scale);
        }
    }
}
