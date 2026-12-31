using System;
using System.Collections.Generic;

namespace Microsoft.Xna.Framework.Graphics
{
    /// <summary>Projects the supported DynamicShader roof mesh using the current frame's camera.</summary>
    public static class HostedRoofMesh
    {
        public delegate void HoldQuads(Texture2D texture, float row, VertexPositionColorTexture[] vertices, byte[] indices, int count);

        private struct Frame
        {
            public Vector4 Origin, Camera, Rows;
            public float Z, FrontScale;
            public Color Color;
            public bool Depth;

            public bool Matches(in Frame other) => Origin == other.Origin && Camera == other.Camera
                && Rows == other.Rows && Z == other.Z && FrontScale == other.FrontScale && Color == other.Color && Depth == other.Depth;
        }

        private sealed class Tile
        {
            public int X, Y, Roof = -1;
            public Vector2 TopLeft, TopRight, BottomLeft, BottomRight;
            public readonly Vector2[] UV = new Vector2[25];
            public readonly float[] Depth = new float[25];
            public readonly VertexPositionColorTexture[] Projected = new VertexPositionColorTexture[30];
            public readonly byte[] Indices = new byte[64];
            public int IndexCount;
            public bool Planar, ConstantDepth;
            public Frame Last;

            public void Add(int a, int b, int c, int d)
            {
                Indices[IndexCount++] = (byte)a; Indices[IndexCount++] = (byte)b;
                Indices[IndexCount++] = (byte)c; Indices[IndexCount++] = (byte)d;
            }
        }

        // Zero denotes the ordinary world projection. The renderer enters this scope only
        // while it is drawing a building, and restores the previous value in a finally block.
        [ThreadStatic] internal static float FrontScale;

        public static float BeginFacade(float leftRow, float rightRow, float centerY, float strength, float magnify)
        {
            float previous = FrontScale;
            FrontScale = FacadeScale(leftRow, rightRow, centerY, strength, magnify);
            return previous;
        }

        public static void EndFacade(float previous) => FrontScale = previous;

        private static float FacadeScale(float left, float right, float centerY, float strength, float magnify)
            => left == right && centerY > 0f && strength > 0f && magnify > 0f
                ? 1f + HostedDynamicShader.ScaleForRow(left, centerY, strength, magnify) : 0f;

        // The four corner rows use the original X values. A tile is not
        // necessarily axis-aligned and the edge lifts need not agree.
        public static void ProjectBuildingQuad(ref Vector3 tl, ref Vector3 tr, ref Vector3 bl, ref Vector3 br,
            float split, in Vector4 depths, int roof, float left, float right, float padX, float padTop,
            float centerX, float centerY, float strength, float magnify, bool encodeDepth)
        {
            float front = roof >= 0 ? FacadeScale(left, right, centerY, strength, magnify) : 0f;
            void Project(ref Vector3 point, float depth)
            {
                float row = (point.X < split ? left : right) - depth;
                ProjectPoint(ref point, row, front, padX, padTop, centerX, centerY, strength, magnify, encodeDepth);
            }
            Project(ref tl, depths.X);
            Project(ref tr, depths.Y);
            Project(ref bl, depths.Z);
            Project(ref br, depths.W);
        }

        public static void ProjectBuildingCorner(ref Vector3 point, float row, int roof, float left, float right,
            float padX, float padTop, float centerX, float centerY, float strength, float magnify, bool encodeDepth)
        {
            float front = roof >= 0 ? FacadeScale(left, right, centerY, strength, magnify) : 0f;
            ProjectPoint(ref point, row, front, padX, padTop, centerX, centerY, strength, magnify, encodeDepth);
        }

        private static void ProjectPoint(ref Vector3 point, float row, float front, float padX, float padTop,
            float centerX, float centerY, float strength, float magnify, bool encodeDepth)
        {
            point.X -= padX;
            point.Y -= padTop;
            float scale = HostedDynamicShader.ScaleForRow(row, centerY, strength, magnify);
            HostedDynamicShader.ApplyScales(ref point, scale, front, centerX, centerY, magnify, encodeDepth);
        }

        [ThreadStatic] private static object definitions;
        [ThreadStatic] private static Tile[] tiles;

        public static void ReleaseMapRoofs()
        {
            definitions = null;
            tiles = null;
        }

        private static Tile GetTile(List<(float[] Line, float Rate, bool SortFacade, float? Anchor)> roofs,
            int roof, int x, int y, Vector2 tl, Vector2 tr, Vector2 bl, Vector2 br)
        {
            if (!ReferenceEquals(definitions, roofs))
            {
                definitions = roofs;
                tiles = new Tile[2048];
            }
            int slot = unchecked((x / 64 * 83 ^ y / 64 * 191 ^ roof * 251) & (tiles.Length - 1));
            var tile = tiles[slot] ?? (tiles[slot] = new Tile());
            if (tile.X == x && tile.Y == y && tile.Roof == roof && tile.TopLeft == tl && tile.TopRight == tr
                && tile.BottomLeft == bl && tile.BottomRight == br) return tile;

            tile.X = x; tile.Y = y; tile.Roof = roof;
            tile.TopLeft = tl; tile.TopRight = tr; tile.BottomLeft = bl; tile.BottomRight = br;
            var shape = roofs[roof];
            for (int col = 0; col < 5; col++)
            {
                float top = EaveAt(shape.Line, x + col * 16);
                var north = Vector2.Lerp(tl, tr, col * .25f);
                var south = Vector2.Lerp(bl, br, col * .25f);
                for (int row = 0; row < 5; row++)
                {
                    int at = row * 5 + col;
                    tile.Depth[at] = MathF.Max(0f, top - (y + row * 16)) * shape.Rate;
                    tile.UV[at] = Vector2.Lerp(north, south, row * .25f);
                }
            }
            tile.IndexCount = 0;
            tile.Planar = true;
            tile.ConstantDepth = true;
            for (int row = 0; row < 5; row++)
            for (int col = 0; col < 5; col++)
            {
                float plane = tile.Depth[0] + (tile.Depth[4] - tile.Depth[0]) * (col * .25f)
                                            + (tile.Depth[20] - tile.Depth[0]) * (row * .25f);
                if (MathF.Abs(tile.Depth[row * 5 + col] - plane) > .0001f) tile.Planar = false;
                if (tile.Depth[row * 5 + col] != tile.Depth[0]) tile.ConstantDepth = false;
            }
            return tile;
        }

        public static float DepthAt(List<(float[] Line, float Rate, bool SortFacade, float? Anchor)> roofs,
            int roof, float worldX, float worldY)
        {
            var shape = roofs[roof];
            return MathF.Max(0f, EaveAt(shape.Line, worldX) - worldY) * shape.Rate;
        }

        public static void ReadCornerDepths(out Vector4 depths, List<(float[] Line, float Rate, bool SortFacade, float? Anchor)> roofs,
            int roof, in VertexPositionColorTexture tl, in VertexPositionColorTexture tr,
            in VertexPositionColorTexture bl, in VertexPositionColorTexture br,
            float padX, float padY, float viewX, float viewY)
        {
            var shape = roofs[roof];
            float leftX = tl.Position.X - padX + viewX, rightX = tr.Position.X - padX + viewX;
            float bottomLeftX = bl.Position.X - padX + viewX, bottomRightX = br.Position.X - padX + viewX;
            float left = EaveAt(shape.Line, leftX), right = EaveAt(shape.Line, rightX);
            // Opposite corners of a map tile share an eave sample. Cropped or
            // transformed quads still use the world coordinate of each corner.
            float bottomLeft = bottomLeftX == leftX ? left : EaveAt(shape.Line, bottomLeftX);
            float bottomRight = bottomRightX == rightX ? right : EaveAt(shape.Line, bottomRightX);
            depths = new Vector4(
                MathF.Max(0f, left - (tl.Position.Y - padY + viewY)) * shape.Rate,
                MathF.Max(0f, right - (tr.Position.Y - padY + viewY)) * shape.Rate,
                MathF.Max(0f, bottomLeft - (bl.Position.Y - padY + viewY)) * shape.Rate,
                MathF.Max(0f, bottomRight - (br.Position.Y - padY + viewY)) * shape.Rate);
        }

        private static float EaveAt(float[] line, float x)
        {
            if (x <= line[0]) return line[1];
            if (x >= line[line.Length - 2]) return line[line.Length - 1];
            for (int end = 2; end < line.Length; end += 2)
            {
                if (x > line[end]) continue;
                float length = line[end] - line[end - 2];
                if (length <= 0) return line[end - 1];
                return line[end - 1] + (line[end + 1] - line[end - 1]) * (x - line[end - 2]) / length;
            }
            return line[line.Length - 1];
        }

        public static bool TryDraw(HoldQuads hold, object batch, Texture2D roofTexture, Texture2D sourceTexture,
            float sortKey, float holdRow, int emissionSlot, in VertexPositionColorTexture tl, in VertexPositionColorTexture tr,
            in VertexPositionColorTexture bl, in VertexPositionColorTexture br,
            List<(float[] Line, float Rate, bool SortFacade, float? Anchor)> roofs, int roof,
            float leftRow, float rightRow, float leftLift, float rightLift, float viewX, float viewY, float padX, float padTop,
            float centerX, float centerY, float strength, float magnify, bool encodeDepth)
        {
            // Keep the mod's full mesh for emissive regions and custom, rotated or skewed atlas quads.
            float x = tl.Position.X, y = tl.Position.Y, z = tl.Position.Z;
            float worldX = x - padX + viewX, worldY = y - padTop + viewY;
            if (emissionSlot >= 0 || (uint)roof >= (uint)roofs.Count || centerY <= 0
                || !(magnify > 0f) || worldX != (int)worldX || worldY != (int)worldY
                || tr.Position != new Vector3(x + 64, y, z) || bl.Position != new Vector3(x, y + 64, z)
                || br.Position != new Vector3(x + 64, y + 64, z)
                || tl.TextureCoordinate.X != bl.TextureCoordinate.X || tr.TextureCoordinate.X != br.TextureCoordinate.X
                || tl.TextureCoordinate.Y != tr.TextureCoordinate.Y || bl.TextureCoordinate.Y != br.TextureCoordinate.Y)
                return false;

            var texture = roofTexture ?? sourceTexture;
            if (texture == null || MathF.Abs(tr.TextureCoordinate.X - tl.TextureCoordinate.X) * texture.Width > 16.01f
                || MathF.Abs(bl.TextureCoordinate.Y - tl.TextureCoordinate.Y) * texture.Height > 16.01f) return false;

            var tile = GetTile(roofs, roof, (int)worldX, (int)worldY,
                tl.TextureCoordinate, tr.TextureCoordinate, bl.TextureCoordinate, br.TextureCoordinate);
            var frame = new Frame
            {
                Origin = new Vector4(x, y, padX, padTop), Camera = new Vector4(centerX, centerY, strength, magnify),
                Rows = new Vector4(leftRow, rightRow, leftLift, rightLift), Color = tl.Color, Z = z, Depth = encodeDepth, FrontScale = FrontScale
            };
            if (tile.IndexCount == 0 || !frame.Matches(in tile.Last))
                BuildMesh(tile, in frame);

            if (!float.IsNaN(holdRow))
                hold(texture, holdRow, tile.Projected, tile.Indices, tile.IndexCount);
            else
            {
                var spriteBatcher = (SpriteBatcher)batch;
                var grid = tile.Projected;
                var indices = tile.Indices;
                for (int i = 0; i < tile.IndexCount; i += 4)
                {
                    var item = spriteBatcher.CreateBatchItem();
                    item.Texture = texture;
                    item.SortKey = sortKey;
                    item.vertexTL = grid[indices[i]];
                    item.vertexTR = grid[indices[i + 1]];
                    item.vertexBL = grid[indices[i + 2]];
                    item.vertexBR = grid[indices[i + 3]];
                }
            }
            return true;
        }

        private static float Project(Tile tile, in Frame frame, int col, int row)
        {
            int u = col > 2 ? col - 1 : col;
            float baseRow = (col > 2 ? frame.Rows.Y : frame.Rows.X) + frame.Rows.Z + (frame.Rows.W - frame.Rows.Z) * (u * .25f);
            float ground = baseRow - tile.Depth[row * 5 + u];
            var position = new Vector3(frame.Origin.X + u * 16 - frame.Origin.Z, frame.Origin.Y + row * 16 - frame.Origin.W, frame.Z);
            float scale = HostedDynamicShader.ScaleForRow(ground, frame.Camera.Y, frame.Camera.Z, frame.Camera.W, out float denominator);
            HostedDynamicShader.ApplyScales(ref position, scale, frame.FrontScale, frame.Camera.X, frame.Camera.Y, frame.Camera.W, frame.Depth);
            tile.Projected[row * 6 + col] = new VertexPositionColorTexture(position, frame.Color, tile.UV[row * 5 + u]);
            return denominator;
        }

        private static void BuildMesh(Tile tile, in Frame frame)
        {
            tile.Last = frame;
            tile.IndexCount = 0;
            var grid = tile.Projected;
            bool sharedRidge = frame.Rows.X == frame.Rows.Y;
            if (tile.ConstantDepth && sharedRidge && frame.Rows.Z == frame.Rows.W)
            {
                float scale = HostedDynamicShader.ScaleForRow(frame.Rows.X + frame.Rows.Z - tile.Depth[0],
                    frame.Camera.Y, frame.Camera.Z, frame.Camera.W);
                for (int i = 0; i < 4; i++)
                {
                    int x = i & 1, y = i >> 1;
                    var point = new Vector3(frame.Origin.X + x * 64 - frame.Origin.Z,
                        frame.Origin.Y + y * 64 - frame.Origin.W, frame.Z);
                    HostedDynamicShader.ApplyScales(ref point, scale, frame.FrontScale, frame.Camera.X,
                        frame.Camera.Y, frame.Camera.W, frame.Depth);
                    grid[y * 24 + x * 5] = new VertexPositionColorTexture(point, frame.Color, tile.UV[y * 20 + x * 4]);
                }
                tile.Add(0, 5, 24, 29);
                return;
            }
            bool cornersReady = tile.Planar && sharedRidge;
            if (cornersReady)
            {
                float a = Project(tile, in frame, 0, 0), b = Project(tile, in frame, 5, 0);
                float c = Project(tile, in frame, 0, 4), d = Project(tile, in frame, 5, 4);
                float low = MathF.Min(MathF.Min(a, b), MathF.Min(c, d));
                float high = MathF.Max(MathF.Max(a, b), MathF.Max(c, d));
                if (low >= .2f && (frame.FrontScale == 0f || low == high))
                {
                    // A constant-depth facade patch or an ordinary projected plane has straight edges.
                    // The affine interpolation error is bounded
                    // by (maxW/minW - 1)/4 of its extent. Test screen, 16-texel atlas and lighting depth.
                    float error = (high - low) / (4f * low);
                    var min = Vector3.Min(Vector3.Min(grid[0].Position, grid[5].Position), Vector3.Min(grid[24].Position, grid[29].Position));
                    var max = Vector3.Max(Vector3.Max(grid[0].Position, grid[5].Position), Vector3.Max(grid[24].Position, grid[29].Position));
                    if (error * 16f <= .125f && error * MathF.Max(max.X - min.X, max.Y - min.Y) <= .50f
                        && (!frame.Depth || error * (high - low) <= .00012f))
                    {
                        tile.Add(0, 5, 24, 29);
                        return;
                    }
                }
            }
            for (int col = 0; col < 6; col++)
            {
                // Both copies of the ridge use the same UV and ground row on this roof.
                if (col == 3 && sharedRidge)
                {
                    for (int row = 0; row < 5; row++) grid[row * 6 + 3] = grid[row * 6 + 2];
                    continue;
                }
                bool skipCorners = cornersReady && (col == 0 || col == 5);
                for (int row = skipCorners ? 1 : 0; row < (skipCorners ? 4 : 5); row++)
                    Project(tile, in frame, col, row);
            }

            if (sharedRidge && CanMerge(grid, 0, 0, 4, 4))
            {
                tile.Add(0, 5, 24, 29);
                return;
            }
            // Each half uses its own copy of the ridge. Oblong patches can follow a
            // straight eave even when the entire roof tile crosses a change of slope.
            for (int col = 0; col <= 3; col += 3)
            {
                if (TryAddPatch(tile, 0, col, 2, 4)) continue;
                for (int row = 0; row < 4; row += 2)
                {
                    if (TryAddPatch(tile, row, col, 2, 2)) continue;
                    bool topMerged = CanMerge(grid, row, col, 2, 1);
                    bool bottomMerged = CanMerge(grid, row + 1, col, 2, 1);
                    if (topMerged || bottomMerged)
                    {
                        for (int y = row; y <= row + 1; y++)
                        {
                            if (y == row ? topMerged : bottomMerged) AddPatch(tile, y, col, 2, 1);
                            else
                            {
                                AddPatch(tile, y, col, 1, 1);
                                AddPatch(tile, y, col + 1, 1, 1);
                            }
                        }
                    }
                    else
                    {
                        for (int x = col; x <= col + 1; x++)
                        {
                            if (TryAddPatch(tile, row, x, 1, 2)) continue;
                            AddPatch(tile, row, x, 1, 1);
                            AddPatch(tile, row + 1, x, 1, 1);
                        }
                    }
                }
            }
        }

        private static bool TryAddPatch(Tile tile, int row, int col, int width, int height)
        {
            if (!CanMerge(tile.Projected, row, col, width, height)) return false;
            AddPatch(tile, row, col, width, height);
            return true;
        }

        private static void AddPatch(Tile tile, int row, int col, int width, int height)
        {
            int top = row * 6 + col, bottom = top + height * 6;
            tile.Add(top, top + width, bottom, bottom + width);
        }

        // Compare the original samples with SpriteBatch's two triangles. Bound both UV placement
        // (subpixel screen error) and the depth used for lighting. Keep edges straight so
        // adjacent fine and coarse tiles meet even at a ridge or an overhang.
        private static bool CanMerge(Span<VertexPositionColorTexture> vertices, int top, int left, int width, int height)
        {
            int right = left + (width == 4 ? 5 : width), bottom = top + height;
            var a = vertices[top * 6 + left].Position;
            var b = vertices[top * 6 + right].Position;
            var c = vertices[bottom * 6 + left].Position;
            var d = vertices[bottom * 6 + right].Position;
            float stepX = 1f / width, stepY = 1f / height;
            for (int row = top; row <= bottom; row++)
            for (int col = left; col <= right; col++)
            {
                int column = col - left - (width == 4 && col > 2 ? 1 : 0);
                float u = column * stepX, v = (row - top) * stepY;
                var actual = vertices[row * 6 + col].Position;
                var expected = u + v <= 1f ? a + (b - a) * u + (c - a) * v
                                           : d + (c - d) * (1f - u) + (b - d) * (1f - v);
                if (!Close(actual, expected)) return false;
                if (row == top && !OnEdge(actual, a, b) || row == bottom && !OnEdge(actual, c, d)
                    || col == left && !OnEdge(actual, a, c) || col == right && !OnEdge(actual, b, d)) return false;
            }
            // In a 2:1 rectangle the coarse diagonal also cuts fine-grid edges at their
            // midpoints. Check those intersections so the bound covers triangle interiors.
            if (height == 2 * width)
                for (int dy = 1; dy < height; dy += 2)
                {
                    int index = (top + dy) * 6 + right - (dy + 1) / 2;
                    var actual = (vertices[index].Position + vertices[index + 1].Position) * .5f;
                    if (!Close(actual, Vector3.Lerp(b, c, dy * stepY))) return false;
                }
            if (width == 2 * height)
                for (int dx = 1; dx < width; dx += 2)
                {
                    int index = (bottom - (dx + 1) / 2) * 6 + left + dx;
                    var actual = (vertices[index].Position + vertices[index + 6].Position) * .5f;
                    if (!Close(actual, Vector3.Lerp(c, b, dx * stepX))) return false;
                }
            return true;
        }

        private static bool Close(Vector3 p, Vector3 q) => MathF.Abs(p.X - q.X) <= .55f
            && MathF.Abs(p.Y - q.Y) <= .55f && MathF.Abs(p.Z - q.Z) <= .000001f;

        private static bool OnEdge(Vector3 p, Vector3 a, Vector3 b)
        {
            float dx = b.X - a.X, dy = b.Y - a.Y;
            float cross = (p.X - a.X) * dy - (p.Y - a.Y) * dx;
            return cross * cross <= .0001f * (dx * dx + dy * dy);
        }

    }
}
