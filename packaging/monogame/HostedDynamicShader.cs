using System;
using System.Collections.Generic;

namespace Microsoft.Xna.Framework.Graphics
{
    /// <summary>Direct MonoGame operations for the supported iOS lighting mod.</summary>
    public static partial class HostedDynamicShader
    {
        // Read at the display callback, after all fixed-step updates for the frame.
        public static int MinimumDrawIntervalMilliseconds { get; set; }
        public static bool WarmFrameLimit { get; set; }

        // Match SMAPI's stock tile renderer, including its stored, centered
        // position and its uniform-scale SpriteBatch overload. The caller has
        // checked that this static tile currently has no effective transform.
        public static void DrawPlainMapTile(SpriteBatch batch, Texture2D texture, ref Vector2 position,
            Rectangle source, Color color, int zoom, float layerDepth)
        {
            var origin = new Vector2(source.Width / 2f, source.Height / 2f);
            position.X += origin.X * zoom;
            position.Y += origin.X * zoom;
            batch.Draw(texture, position, source, color, 0f, origin, zoom, SpriteEffects.None, layerDepth);
        }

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

        public static ref VertexPositionColorTexture TopLeft(object item) => ref ((SpriteBatchItem)item).vertexTL;
        public static ref VertexPositionColorTexture TopRight(object item) => ref ((SpriteBatchItem)item).vertexTR;
        public static ref VertexPositionColorTexture BottomLeft(object item) => ref ((SpriteBatchItem)item).vertexBL;
        public static ref VertexPositionColorTexture BottomRight(object item) => ref ((SpriteBatchItem)item).vertexBR;
        public static Texture2D GetTexture(object item) => ((SpriteBatchItem)item).Texture;
        public static float GetSortKey(object item) => ((SpriteBatchItem)item).SortKey;

#if IOS
        // The supported mod normally builds these accessors with expressions and
        // DynamicMethod. Bind its delegates to the compiled renderer on iOS.
        public static object GetBatcher(SpriteBatch batch) => batch.HostedBatcher;
        public static object[] GetItems(object batcher) => ((SpriteBatcher)batcher).HostedItems;
        public static int GetCount(object batcher) => ((SpriteBatcher)batcher).HostedCount;
        public static void SetCount(object batcher, int count) => ((SpriteBatcher)batcher).HostedCount = count;
        public static object CreateItem(object batcher) => ((SpriteBatcher)batcher).CreateBatchItem();
        public static void SetSortKey(object item, float key) => ((SpriteBatchItem)item).SortKey = key;
        public static void SetTexture(object item, Texture2D texture) => ((SpriteBatchItem)item).Texture = texture;

        public static void WriteQuad(object item, Texture2D texture, float key, in VertexPositionColorTexture tl,
            in VertexPositionColorTexture tr, in VertexPositionColorTexture bl, in VertexPositionColorTexture br)
        {
            var quad = (SpriteBatchItem)item;
            quad.Texture = texture;
            quad.SortKey = key;
            quad.vertexTL = tl;
            quad.vertexTR = tr;
            quad.vertexBL = bl;
            quad.vertexBR = br;
        }

#endif

        public static int GetAtlasTile(Texture2D texture, int columns, in VertexPositionColorTexture tl,
            in VertexPositionColorTexture tr, in VertexPositionColorTexture bl, in VertexPositionColorTexture br)
        {
            float x = MathF.Min(MathF.Min(tl.TextureCoordinate.X, tr.TextureCoordinate.X), MathF.Min(bl.TextureCoordinate.X, br.TextureCoordinate.X));
            float y = MathF.Min(MathF.Min(tl.TextureCoordinate.Y, tr.TextureCoordinate.Y), MathF.Min(bl.TextureCoordinate.Y, br.TextureCoordinate.Y));
            return (int)MathF.Round(y * texture.Height / 16f) * columns + (int)MathF.Round(x * texture.Width / 16f);
        }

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
        [ThreadStatic] private static VertexPositionColorTexture[] groundRows;

        private static void BeginGroundRun()
        {
            if (groundCorners == null)
                groundCorners = new GroundCorner[2048];
            if (++groundGeneration != 0) return;
            Array.Clear(groundCorners, 0, groundCorners.Length);
            groundGeneration = 1;
        }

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
            BeginGroundRun();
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

        // One snapshot per Sorted batch of the supported perspective renderer.
        // No projected positions, texture membership or anchor decisions survive a batch.
        public readonly struct SortedUprights
        {
            private static readonly bool OriginalPatches =
                Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_FOREST_BATCHES") == "1";
            private readonly GroundCamera camera;
            private readonly HashSet<Texture2D> ground;
            private readonly Dictionary<object, float> anchors;
            private readonly int keySign;

            public SortedUprights(GroundTerrain terrain, float padX, float padTop, float viewX, float viewY,
                float centerX, float centerY, float strength, float magnify, float reference, bool encodeDepth,
                HashSet<Texture2D> ground, Dictionary<object, float> anchors, SpriteSortMode sortMode)
            {
                camera = new GroundCamera { Terrain = terrain, PadX = padX, PadY = padTop, ViewX = viewX, ViewY = viewY,
                    CenterX = centerX, CenterY = centerY, Strength = strength, Magnify = magnify,
                    Reference = reference, EncodeDepth = encodeDepth };
                this.ground = ground;
                this.anchors = anchors;
                keySign = sortMode == SpriteSortMode.FrontToBack ? 1 : sortMode == SpriteSortMode.BackToFront ? -1 : 0;
            }

            // TryClassifyTile rejects off-grid origins before assigning Cell or
            // looking up emission and roof data. Match its float operation order.
            private bool MayBeTile(float left, float top)
            {
                float x = left - camera.PadX + camera.ViewX;
                float y = top - camera.PadY + camera.ViewY;
                return !float.IsFinite(x) || !float.IsFinite(y) ||
                    (MathF.Abs(x - MathF.Round(x / 64f) * 64f) <= .02f &&
                     MathF.Abs(y - MathF.Round(y / 64f) * 64f) <= .02f);
            }

            // Advance over ordinary sprites and small ground patches. The first exceptional
            // item is untouched. In particular the original loop owns anchor
            // removal, tile classification, emission, roof ordering and edits.
            public int Project(object[] items, int index, int end)
            {
                if (ground == null) return index;
                for (; index < end; ++index)
                {
                    var sprite = (SpriteBatchItem)items[index];
                    if (sprite?.Texture == null || sprite.Texture.GetType() != typeof(Texture2D) ||
                        (anchors != null && anchors.Count != 0 && anchors.ContainsKey(sprite))) break;
                    MeasureQuad(in sprite.vertexTL, in sprite.vertexTR, in sprite.vertexBL, in sprite.vertexBR,
                        out float left, out float right, out float top, out float bottom);
                    // A screen overlay can cover the top-left corner. A tile
                    // can be 64 px +/- 0.02 on each axis, even on a custom sheet.
                    if (!float.IsFinite(left) || !float.IsFinite(top) || !float.IsFinite(right) || !float.IsFinite(bottom) ||
                        (left <= .5f && top <= .5f) ||
                        (MathF.Abs(right - left - 64f) <= .02f && MathF.Abs(bottom - top - 64f) <= .02f &&
                         MayBeTile(left, top))) break;

                    float row = bottom - camera.PadY;
                    bool onGround = ground.Contains(sprite.Texture);
                    if (!onGround && keySign != 0 && !float.IsNaN(sprite.SortKey))
                    {
                        float key = keySign > 0 ? sprite.SortKey : -sprite.SortKey;
                        float origin = key * 10000f - camera.ViewY;
                        if (!float.IsFinite(origin)) break;
                        if (origin < top - camera.PadY) onGround = true;
                        else if (origin <= row + 1024f) row = origin;
                    }
                    if (onGround)
                    {
                        // Only small off-grid sprites. Tile cells, roofs and
                        // subdivided ground still go through the original loop.
                        float width = right - left, height = bottom - top;
                        if (OriginalPatches || width > 96f || height > 96f) break;
                        int cx = -1, cy = -1;
                        if (camera.Terrain.HasGullies && width <= 65f && height <= 65f)
                        {
                            cx = (int)MathF.Floor(((left + right) * .5f - camera.PadX + camera.ViewX) / 64f);
                            cy = (int)MathF.Floor(((top + bottom) * .5f - camera.PadY + camera.ViewY) / 64f);
                        }
                        ProjectPoint(ref sprite.vertexTL.Position, cx, cy, in camera);
                        ProjectPoint(ref sprite.vertexTR.Position, cx, cy, in camera);
                        ProjectPoint(ref sprite.vertexBL.Position, cx, cy, in camera);
                        ProjectPoint(ref sprite.vertexBR.Position, cx, cy, in camera);
                        continue;
                    }
                    float x = (left + right) * .5f - camera.PadX, y = row - 1f;
                    if (!float.IsFinite(x) || !float.IsFinite(y)) break;
                    ref readonly var terrain = ref camera.Terrain;
                    if (terrain.Corners != null)
                        row += MathF.Max(SampleTerrain(x + camera.ViewX, y + camera.ViewY, -1, -1,
                            terrain.Width, terrain.Height, terrain.Corners, terrain.Floor, terrain.Bottom)
                            - camera.Reference, -MathF.Max(y + camera.PadY, 0f));
                    ProjectUprightQuad(ref sprite.vertexTL.Position, ref sprite.vertexTR.Position,
                        ref sprite.vertexBL.Position, ref sprite.vertexBR.Position, row, camera.PadX, camera.PadY,
                        camera.CenterX, camera.CenterY, camera.Strength, camera.Magnify, camera.EncodeDepth);
                }
                return index;
            }
        }

        public static bool TryDrawGroundGrid(object batcher, Texture2D texture, float sortKey,
            in VertexPositionColorTexture tl, in VertexPositionColorTexture tr, in VertexPositionColorTexture bl,
            in VertexPositionColorTexture br, GroundTerrain terrain, float padX, float padY, float viewportX, float viewportY,
            float centerX, float centerY, float strength, float magnify, float elevationReference, bool encodeDepth,
            ref int withoutDepth)
        {
            int columns = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(tl.Position, tr.Position) / 64f));
            int rows = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(tl.Position, bl.Position) / 64f));
            // Small multi-cell patches use exactly the same row interpolation,
            // height hints and submission order as a large grid. Emissive and
            // held items are excluded by the caller before this point.
            if (columns > 256 || rows > 256 || columns * rows < 2) return false;
            var camera = new GroundCamera { Terrain = terrain, PadX = padX, PadY = padY, ViewX = viewportX, ViewY = viewportY,
                CenterX = centerX, CenterY = centerY, Strength = strength, Magnify = magnify,
                Reference = elevationReference, EncodeDepth = encodeDepth };
            var target = (SpriteBatcher)batcher;
            int length = columns + 1, top = 0, bottom = length;
            if (groundRows == null || groundRows.Length < 2 * length)
                groundRows = new VertexPositionColorTexture[2 * length];
            BeginGroundRun();
            int missing = 0;
            for (int y = 0; y <= rows; y++)
            {
                float v = (float)y / rows;
                for (int x = 0; x <= columns; x++)
                {
                    float u = (float)x / columns;
                    var north = Vector3.Lerp(tl.Position, tr.Position, u);
                    var south = Vector3.Lerp(bl.Position, br.Position, u);
                    var upperUV = Vector2.Lerp(tl.TextureCoordinate, tr.TextureCoordinate, u);
                    var lowerUV = Vector2.Lerp(bl.TextureCoordinate, br.TextureCoordinate, u);
                    ref var vertex = ref groundRows[bottom + x];
                    vertex = new VertexPositionColorTexture(Vector3.Lerp(north, south, v), tl.Color, Vector2.Lerp(upperUV, lowerUV, v));
                    if (!terrain.HasGullies)
                        ProjectCorner(ref vertex.Position, -1, -1, in camera);
                }
                if (y > 0)
                for (int x = 0; x < columns; x++)
                {
                    var item = target.CreateBatchItem();
                    item.Texture = texture;
                    item.SortKey = sortKey;
                    item.vertexTL = groundRows[top + x];
                    item.vertexTR = groundRows[top + x + 1];
                    item.vertexBL = groundRows[bottom + x];
                    item.vertexBR = groundRows[bottom + x + 1];
                    if (terrain.HasGullies)
                    {
                        // Adjacent cells may have different floor heights along the same painted edge.
                        ref var a = ref item.vertexTL.Position; ref var b = ref item.vertexTR.Position;
                        ref var c = ref item.vertexBL.Position; ref var d = ref item.vertexBR.Position;
                        float left = MathF.Min(a.X, c.X), right = MathF.Max(b.X, d.X);
                        float upper = MathF.Min(a.Y, b.Y), lower = MathF.Max(c.Y, d.Y);
                        int cx = -1, cy = -1;
                        if (right - left <= 65f && lower - upper <= 65f)
                        {
                            cx = (int)MathF.Floor(((left + right) * .5f - padX + viewportX) / 64f);
                            cy = (int)MathF.Floor(((upper + lower) * .5f - padY + viewportY) / 64f);
                        }
                        ProjectCorner(ref a, cx, cy, in camera); ProjectCorner(ref b, cx, cy, in camera);
                        ProjectCorner(ref c, cx, cy, in camera); ProjectCorner(ref d, cx, cy, in camera);
                    }
                    if (encodeDepth && (item.vertexTL.Position.Z >= 0f || item.vertexTR.Position.Z >= 0f ||
                        item.vertexBL.Position.Z >= 0f || item.vertexBR.Position.Z >= 0f)) missing++;
                }
                int swap = top; top = bottom; bottom = swap;
            }
            withoutDepth += missing;
            return true;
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
            ProjectPoint(ref point, cellX, cellY, in camera);
            entry.Projected = point;
        }

        private static void ProjectPoint(ref Vector3 point, int cellX, int cellY, in GroundCamera camera)
        {
            point.X -= camera.PadX;
            point.Y -= camera.PadY;
            ref readonly var terrain = ref camera.Terrain;
            float lift = terrain.Corners == null ? 0 : MathF.Max(-MathF.Max(point.Y + camera.PadY, 0),
                SampleTerrain(point.X + camera.ViewX, point.Y + camera.ViewY, cellX, cellY,
                    terrain.Width, terrain.Height, terrain.Corners, terrain.Floor, terrain.Bottom) - camera.Reference);
            ApplyProjection(ref point, point.Y + lift, camera.CenterX, camera.CenterY,
                camera.Strength, camera.Magnify, camera.EncodeDepth);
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

        [ThreadStatic] private static int[] depthSlots;

        // This depth pass uses component-wise MAX blending. Exact repeats give the
        // same pixels even if another texture was submitted between them.
        public static void MarkDepthVisibility(VertexPositionColorTexture[] vertices, Texture2D[] textures,
            int count, int width, int height, ref byte[] visible)
            => MarkDepth(vertices, textures, count, width, height, ref visible, false, default);

        public static void MarkProjectedDepth(VertexPositionColorTexture[] vertices, Texture2D[] textures,
            int count, int width, int height, ref byte[] visible, float centerX, float centerY, float strength, float magnify)
            => MarkDepth(vertices, textures, count, width, height, ref visible, true,
                new Vector4(centerX, centerY, MathF.Max(strength, .001f), magnify));

        private static void MarkDepth(VertexPositionColorTexture[] vertices, Texture2D[] textures,
            int count, int width, int height, ref byte[] visible, bool tagFaces, Vector4 camera)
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
                if (tagFaces && !flat)
                {
                    byte kind = ProjectedSurfaceKind(in a, in b, in c, in d, in camera);
                    vertices[v].Color     = new Color(kind, (byte)0,   (byte)0,   (byte)255);
                    vertices[v + 1].Color = new Color(kind, (byte)255, (byte)0,   (byte)255);
                    vertices[v + 2].Color = new Color(kind, (byte)0,   (byte)255, (byte)255);
                    vertices[v + 3].Color = new Color(kind, (byte)255, (byte)255, (byte)255);
                }
                visible[i] = flat || tagFaces ? (byte)1 : (byte)2;
            }
        }

        private static Vector3 DepthWorldPoint(in Vector3 p, in Vector4 camera)
        {
            float distance = MathF.Max(-2f * p.Z, .05f);
            float scale = camera.W / distance;
            float x = camera.X + (p.X - camera.X) / scale;
            float y = camera.Y + (p.Y - camera.Y) / scale;
            float ground = camera.Y - (distance - 1f) * camera.Y / camera.Z;
            return new Vector3(x, ground, ground - y);
        }

        private static byte ProjectedSurfaceKind(in Vector3 a, in Vector3 b, in Vector3 c, in Vector3 d, in Vector4 camera)
        {
            var normal = Vector3.Cross(DepthWorldPoint(in b, in camera) - DepthWorldPoint(in c, in camera),
                DepthWorldPoint(in d, in camera) - DepthWorldPoint(in a, in camera));
            if (normal.LengthSquared() < .000001f) return 0;
            normal.Normalize();
            if (normal.Y + normal.Z < 0) normal = -normal;
            if (normal.Z > .97f) return 0;
            if (normal.Z > .3f) return 1;
            if (MathF.Abs(normal.X) > .6f)
            {
                if (MathF.Abs(normal.Z) < .1f)
                    return (a.X + b.X + c.X + d.X) * .25f < camera.X ? (byte)3 : (byte)4;
                return 1;
            }
            return 2;
        }

        // Surface tags for a flat sprite are checked separately.
        private static bool SameDepthVertex(VertexPositionColorTexture[] vertices, int a, int b)
            => vertices[a].Position == vertices[b].Position && vertices[a].TextureCoordinate == vertices[b].TextureCoordinate;

        public static int PackDepthVertices(int[] textureIds, int quadCount, int textureCount,
            VertexPositionColorTexture[] vertices, ref int[] starts, ref VertexPositionColorTexture[] output)
        {
            if (starts.Length <= textureCount)
                starts = new int[textureCount * 2 + 1];
            else
                Array.Clear(starts, 0, textureCount + 1);
            for (int i = 0; i < quadCount; i++)
                if (textureIds[i] >= 0) starts[textureIds[i] + 1]++;
            for (int i = 0; i < textureCount; i++)
                starts[i + 1] += starts[i];

            int visible = starts[textureCount];
            if (output.Length < visible * 4)
                output = new VertexPositionColorTexture[vertices.Length];
            Span<int> next = textureCount <= 256 ? stackalloc int[textureCount] : new int[textureCount];
            starts.AsSpan(0, textureCount).CopyTo(next);
            for (int i = 0; i < quadCount;)
            {
                int first = i;
                int id = textureIds[i++];
                while (i < quadCount && textureIds[i] == id) i++;
                if (id < 0) continue;
                int length = i - first;
                // Keep the original draw order within each texture, including transparent roof edges.
                vertices.AsSpan(first * 4, length * 4).CopyTo(output.AsSpan(next[id] * 4));
                next[id] += length;
            }
            return visible;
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

        internal static float ScaleForRow(float row, float centerY, float strength, float magnify)
            => ScaleForRow(row, centerY, strength, magnify, out _);

        internal static float ScaleForRow(float row, float centerY, float strength, float magnify, out float denominator)
        {
            denominator = 1 + strength * (centerY - row) / centerY;
            float bounded = MathF.Max(.2f, denominator);
            return (magnify - bounded) / bounded;
        }

        public static void ApplyScale(ref Vector3 position, float scale, float centerX, float centerY,
            float magnify, bool encodeDepth)
        {
            ApplyScales(ref position, scale, HostedRoofMesh.FrontScale, centerX, centerY, magnify, encodeDepth);
        }

        internal static void ApplyScales(ref Vector3 position, float scale, float frontScale, float centerX,
            float centerY, float magnify, bool encodeDepth)
        {
            // The painted front and roof share the camera's horizontal translation.
            // A small depth cue still reveals which side of the building faces the player.
            float horizontal = frontScale > 0f ? MathHelper.Lerp(frontScale - 1f, scale, .08f) : scale;
            position.X += (position.X - centerX) * horizontal;
            position.Y += (position.Y - centerY) * scale;
            if (encodeDepth)
                position.Z = -0.5f * magnify / (1 + scale);
        }
    }
}
