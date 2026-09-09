namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Ordered PG body cells at an explicit selected phase and native world/camera state.</summary>
public static class PgPoseRenderer
{
    public static PgPoseRenderPlan Plan(PgBodyFile file, PgPoseState state, bool nativeViewport = false,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(state);
        return Plan(file.Data, PgPoseRenderProfiles.Find(file), state, nativeViewport, token);
    }

    internal static PgPoseRenderPlan Plan(PgBodyData data, PgPoseRenderProfile profile, PgPoseState state,
        bool nativeViewport = false, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(state);
        token.ThrowIfCancellationRequested();
        if (data.Components.Count != 18 || data.Groups.Count != 12 || data.Atlases.Count > 768 ||
            profile.NativeWidth is < 1 or > 2048 || profile.NativeHeight is < 1 or > 2048 ||
            profile.Scale is not (96 or 128 or 176 or 240 or 352) || profile.Denominator is not (6000 or 7500) ||
            profile.Bias * 2 != profile.Denominator || profile.CenterX < 0 || profile.CenterX > profile.NativeWidth ||
            profile.CenterY < 0 || profile.CenterY > profile.NativeHeight ||
            profile.FootCenterOffset is not (-25 or 0) ||
            profile.Component10Y is < 0 or > 2 || profile.OtherY is < 0 or > 1 || !Enum.IsDefined(profile.Mode))
        {
            throw Invalid("Source inventory or projection exceeds the supported profile");
        }

        if (new[] { state.X, state.Y, state.CameraX, state.CameraY }.Any(value => Math.Abs((long)value) > 1_000_000))
        {
            throw Invalid("Position/camera state exceeds one million source world units");
        }

        var pose = PgPoseEvaluator.Sample(data, state.ClipId, state.Phase, state.Mirror, token);
        var atlases = new Dictionary<(int Part, int Variant), PgBodyAtlas>();
        if (data.Atlases.Any(atlas => atlas.Part is < 0 or >= 12 || atlas.Variant is < 0 or >= 64 ||
                                     !atlases.TryAdd((atlas.Part, atlas.Variant), atlas)))
        {
            throw Invalid("Atlas identity is invalid or duplicated");
        }

        for (var part = 0; part < 12; part++)
        {
            var groups = data.Groups.Where(group => group.Part == part).ToArray();
            if (groups.Length != 1 || groups[0].Count is < 0 or > 64 ||
                atlases.Keys.Count(key => key.Part == part) != groups[0].Count ||
                Enumerable.Range(0, groups[0].Count).Any(variant => !atlases.ContainsKey((part, variant))))
            {
                throw Invalid("Atlas group has missing or duplicated variants");
            }
        }

        var components = new Dictionary<int, PgBodyComponent>();
        foreach (var component in data.Components)
        {
            if (component.Index is < 0 or >= 18 || component.Part is < 0 or >= 12 || component.Flags is < 0 or > 3 ||
                component.Pairs.Count != 1 + (component.Flags & 1) + ((component.Flags >> 1) & 1) ||
                !components.TryAdd(component.Index, component))
            {
                throw Invalid("Component identity or joint pairs are invalid");
            }
        }

        var selections = new List<PgPoseComponentSelection>(18);
        var draws = new List<PgPoseDraw>(18);
        var worldBounds = new PgPoseWorldBounds(state.X, -state.Y, state.X, -state.Y);
        var validated = new Dictionary<(int Part, int Variant), ValidatedAtlas>();
        var snapshots = new Dictionary<(int Part, int Variant, int Cell), PgBodyCell>();
        long validatedPixels = 0, retainedPixels = 0;
        foreach (var id in pose.Components)
        {
            token.ThrowIfCancellationRequested();
            var component = components[id];
            var direction = Vector(component.Pairs[0]);
            var length = Length(direction);
            var bend = 0;
            var extent = 0;
            var pairIndex = 1;
            if ((component.Flags & 1) != 0)
            {
                var vector = Vector(component.Pairs[pairIndex++]);
                bend = Length(vector);
                if (id == 14)
                {
                    if (vector.X < 0)
                    {
                        bend = -bend;
                    }

                    if (vector.X == 0 && state.Mirror)
                    {
                        bend = -bend;
                    }
                }
                else if (unchecked(vector.X * direction.Y - vector.Y * direction.X) > 0)
                {
                    bend = -bend;
                }
            }

            if ((component.Flags & 2) != 0)
            {
                extent = Length(Vector(component.Pairs[pairIndex]));
            }

            var first = pose.PositionsQ8[component.Pairs[0][0]];
            var second = pose.PositionsQ8[component.Pairs[0][1]];
            int worldX, worldY, centerX, centerY;
            unchecked
            {
                worldX = PgPoseMath.Round((first.X + second.X) * 5, 8) + state.X;
                worldY = PgPoseMath.Round((first.Y + second.Y) * 5, 8) - state.Y;
                if (id == 14)
                {
                    worldX = PgPoseMath.Round(pose.PositionsQ8[7].X * 10, 8) + state.X;
                    worldY = PgPoseMath.Round(pose.PositionsQ8[7].Y * 10, 8) - state.Y;
                }
                else if (id is 8 or 5)
                {
                    worldY = profile.FootCenterOffset +
                        PgPoseMath.Round(pose.PositionsQ8[id == 8 ? 14 : 17].Y * 10, 8) - state.Y;
                }

                centerX = profile.CenterX + PgPoseMath.Divide((worldX - state.CameraX) * profile.Scale + profile.Bias,
                    profile.Denominator);
                centerY = profile.CenterY - PgPoseMath.Divide((worldY + state.CameraY) * profile.Scale + profile.Bias,
                              profile.Denominator)
                          + (id == 10 ? profile.Component10Y : profile.OtherY);
            }

            if (id != 10)
            {
                worldBounds = new PgPoseWorldBounds(Math.Min(worldBounds.Left, worldX),
                    Math.Min(worldBounds.Top, worldY),
                    Math.Max(worldBounds.Right, worldX), Math.Max(worldBounds.Bottom, worldY));
            }

            var angle = PgPoseMath.Angle16(direction.X, direction.Y);
            PgBodyAtlas? selected = null;
            var best = 999999;
            foreach (var candidate in atlases.Values.Where(atlas => atlas.Part == component.Part)
                         .OrderBy(atlas => atlas.Variant))
            {
                if (candidate.Length is < 0 or > 65535 || candidate.Extent is < 0 or > 255 ||
                    candidate.Bend is < -128 or > 127 ||
                    candidate.Mirror is < -128 or > 127)
                {
                    throw Invalid("Sprite selection metrics are invalid");
                }

                var a = length - candidate.Length;
                var b = extent - candidate.Extent;
                var c = bend - candidate.Bend;
                var error = unchecked(a * a + b * b + c * c);
                if (error < best)
                {
                    selected = candidate;
                    best = error;
                }
            }

            var selection = new PgPoseComponentSelection(id, component.Part, [direction.X, direction.Y], length, bend,
                extent,
                angle, [worldX, worldY], [centerX, centerY], selected?.Variant, best, null, null, null, null, null,
                null, null, null, null);
            if (selected is { Rotations: not 0 })
            {
                var cache = Validate(selected);
                var orientation =
                    PgPoseMath.Divide(
                        unchecked((selected.Mirror != 0 ? 5760 - angle : angle) * selected.Rotations + 2880), 5760);
                if (orientation == selected.Rotations)
                {
                    orientation = 0;
                }

                if ((uint)orientation >= selected.Rotations)
                {
                    throw Invalid("Selected orientation exceeds the authored cache");
                }

                var cellIndex = orientation % selected.CellCount;
                var turn = orientation / selected.CellCount;
                var cell = Snapshot(selected.Part, selected.Variant, cache.Cells[cellIndex]);
                var rectangle = cache.Rectangles[cellIndex];
                var left = rectangle[0];
                var top = rectangle[1];
                var right = rectangle[2];
                var bottom = rectangle[3];
                var logicalWidth = selected.CellWidth;
                var logicalHeight = selected.Height;
                var flip = selected.Mirror != 0;
                var (offsetX, offsetY, transform) = turn switch
                {
                    1 => (flip ? top : logicalHeight - bottom - 1, left, flip ? 4 : 5),
                    2 => (flip ? left : logicalWidth - right - 1, logicalHeight - bottom - 1, flip ? 1 : 3),
                    3 => (flip ? logicalHeight - bottom - 1 : top, logicalWidth - right - 1, flip ? 7 : 6),
                    _ => (flip ? logicalWidth - right - 1 : left, top, flip ? 2 : 0)
                };
                var width = turn % 2 == 0 ? cell.Width : cell.Height;
                var height = turn % 2 == 0 ? cell.Height : cell.Width;
                if (profile.Mode == PgBodyDrawMode.CachedSheet)
                {
                    height = Math.Min(cache.SheetHeight, turn % 2 == 0 ? logicalHeight : logicalWidth);
                }

                var x = checked(centerX + offsetX - (logicalWidth >> 1));
                var y = checked(centerY + offsetY - (logicalHeight >> 1));
                selection = selection with
                {
                    Orientation = orientation,
                    Cell = cellIndex,
                    Turn = turn,
                    VariantMirror = flip,
                    X = x,
                    Y = y,
                    Width = width,
                    Height = height,
                    Transform = transform
                };
                if (profile.Mode == PgBodyDrawMode.CachedSheet)
                {
                    selection = selection with
                    {
                        NativeSheetX = cache.Offsets[orientation],
                        NativeSheetWidth = cache.SheetWidth,
                        NativeSheetHeight = cache.SheetHeight
                    };
                }

                draws.Add(new PgPoseDraw(x, y, width, height, cell, turn, flip, cache.ZeroColor, cache.Transparent));
            }

            selections.Add(selection);
        }

        var bounds = draws.Count == 0
            ? new PgPoseView(0, 0, 1, 1)
            : new PgPoseView(draws.Min(draw => draw.X), draws.Min(draw => draw.Y),
                checked(draws.Max(draw => draw.X + draw.Width) - draws.Min(draw => draw.X)),
                checked(draws.Max(draw => draw.Y + draw.Height) - draws.Min(draw => draw.Y)));
        var view = nativeViewport ? new PgPoseView(0, 0, profile.NativeWidth, profile.NativeHeight) : bounds;
        if (view.Width is < 1 or > 2048 || view.Height is < 1 or > 2048 || (long)view.Width * view.Height > 4_194_304)
        {
            throw Invalid("Pose image exceeds the 2,048-axis/four-megapixel budget");
        }

        long work = 0;
        foreach (var draw in draws)
        {
            var width = Math.Max(0, Math.Min(draw.X + draw.Width, view.X + view.Width) - Math.Max(draw.X, view.X));
            var height = Math.Max(0, Math.Min(draw.Y + draw.Height, view.Y + view.Height) - Math.Max(draw.Y, view.Y));
            if ((work += (long)width * height) > 67_108_864)
            {
                throw Invalid("Pose exceeds the raster work budget");
            }
        }

        return new PgPoseRenderPlan(profile, pose, state, bounds, view, worldBounds, selections, draws);

        (int X, int Y) Vector(int[] pair)
        {
            if (pair.Length != 2 || (uint)pair[0] >= 25 || (uint)pair[1] >= 25)
            {
                throw Invalid("Component references a missing joint");
            }

            var a = pose.PositionsQ8[pair[0]];
            var b = pose.PositionsQ8[pair[1]];
            var x = PgPoseMath.Truncate8(unchecked(b.X - a.X));
            var y = PgPoseMath.Truncate8(unchecked(b.Y - a.Y));
            if (Math.Abs((long)x) > 4096 || Math.Abs((long)y) > 4096)
            {
                throw Invalid("Body metric exceeds its native arithmetic budget");
            }

            return (x, y);
        }

        static int Length((int X, int Y) vector)
        {
            return PgPoseMath.Root(unchecked(vector.X * vector.X + vector.Y * vector.Y));
        }

        ValidatedAtlas Validate(PgBodyAtlas atlas)
        {
            if (validated.TryGetValue((atlas.Part, atlas.Variant), out var existing))
            {
                return existing;
            }

            if (atlas.CellCount is < 1 or > 31 || atlas.Rotations is < 1 or > 127 ||
                atlas.Rotations > atlas.CellCount * 4 ||
                atlas.EncodedLength < 8 || atlas.Width is < 1 or > 2048 || atlas.Height is < 1 or > 2048 ||
                atlas.CellWidth != atlas.Width / atlas.CellCount || atlas.Cells.Count != atlas.CellCount ||
                atlas.Rectangles.Count != atlas.CellCount)
            {
                throw Invalid("Selected atlas is missing or has invalid rotations and dimensions");
            }

            var cells = new PgBodyCell[atlas.CellCount];
            var rectangles = new int[atlas.CellCount][];
            for (var i = 0; i < atlas.CellCount; i++)
            {
                token.ThrowIfCancellationRequested();
                var cell = atlas.Cells[i];
                var rect = atlas.Rectangles[i];
                if (rect.Length != 4 || rect[0] < 0 || rect[1] < 0 || rect[2] < rect[0] || rect[3] < rect[1] ||
                    rect[2] >= atlas.CellWidth || rect[3] >= atlas.Height || cell.Index != i ||
                    cell.Width != rect[2] + 1 - rect[0] || cell.Height != rect[3] + 1 - rect[1] ||
                    cell.Pixels.Length != (long)cell.Width * cell.Height * 4 ||
                    (validatedPixels += (long)cell.Width * cell.Height) > 16_777_216)
                {
                    throw Invalid("Selected atlases exceed crop or validated-pixel bounds");
                }

                cells[i] = cell;
                rectangles[i] = rect.ToArray();
            }

            var resources = data.Resources.Where(resource => resource.ResourceId == data.ResourceBase + 7).ToArray();
            if (resources.Length != 1 || atlas.ImageOffset < 0 ||
                atlas.EncodedLength > resources[0].Bytes.Length - atlas.ImageOffset)
            {
                throw Invalid("Atlas palette provenance is missing or outside its original resource");
            }

            var raw = resources[0].Bytes.AsSpan(atlas.ImageOffset, atlas.EncodedLength);
            var zero = (raw[5] << 16) | (raw[6] << 8) | raw[7];
            var offsets = new int[atlas.Rotations];
            var sheetWidth = 0;
            var sheetHeight = 0;
            for (var orientation = 0; orientation < atlas.Rotations; orientation++)
            {
                token.ThrowIfCancellationRequested();
                var cell = cells[orientation % atlas.CellCount];
                var turn = orientation / atlas.CellCount;
                offsets[orientation] = sheetWidth;
                sheetWidth = checked(sheetWidth + (turn % 2 == 0 ? cell.Width : cell.Height));
                sheetHeight = Math.Max(sheetHeight, turn % 2 == 0 ? cell.Height : cell.Width);
            }

            if ((long)sheetWidth * sheetHeight > 16_777_216)
            {
                throw Invalid("Native rotation cache exceeds its pixel budget");
            }

            var result = new ValidatedAtlas(sheetWidth, sheetHeight, offsets, zero, zero == 0xff00ff, cells,
                rectangles);
            validated.Add((atlas.Part, atlas.Variant), result);
            return result;
        }

        PgBodyCell Snapshot(int part, int variant, PgBodyCell cell)
        {
            if (snapshots.TryGetValue((part, variant, cell.Index), out var existing))
            {
                return existing;
            }

            if ((retainedPixels += (long)cell.Width * cell.Height) > 16_777_216)
            {
                throw Invalid("Selected cells exceed the retained-pixel budget");
            }
            // Metadata and byte length were validated before this bounded allocation.
            // Only this owned snapshot survives in the returned render plan.
            cell = cell with { Pixels = cell.Pixels.ToArray() };
            for (var y = 0; y < cell.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = 0; x < cell.Width; x++)
                {
                    if (cell.Pixels[(y * cell.Width + x) * 4 + 3] is not (0 or 255))
                    {
                        throw Invalid("Body pixels have unverified partial transparency");
                    }
                }
            }

            snapshots.Add((part, variant, cell.Index), cell);
            return cell;
        }
    }

    public static byte[] Render(PgPoseRenderPlan plan, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        token.ThrowIfCancellationRequested();
        var view = plan.View;
        var pixels = new byte[view.Width * view.Height * 4];
        foreach (var draw in plan.Draws)
        {
            var left = Math.Max(draw.X, view.X);
            var top = Math.Max(draw.Y, view.Y);
            var right = Math.Min(draw.X + draw.Width, view.X + view.Width);
            var bottom = Math.Min(draw.Y + draw.Height, view.Y + view.Height);
            var cell = draw.Cell;
            for (var y = top; y < bottom; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = left; x < right; x++)
                {
                    var tx = x - draw.X;
                    var ty = y - draw.Y;
                    var destination = ((y - view.Y) * view.Width + x - view.X) * 4;
                    if (ty >= (draw.Turn % 2 == 0 ? cell.Height : cell.Width))
                    {
                        if (draw.ZeroTransparent)
                        {
                            continue;
                        }

                        pixels[destination] = (byte)(draw.ZeroColor >> 16);
                        pixels[destination + 1] = (byte)(draw.ZeroColor >> 8);
                        pixels[destination + 2] = (byte)draw.ZeroColor;
                        pixels[destination + 3] = 255;
                        continue;
                    }

                    if (draw.Mirror)
                    {
                        tx = draw.Width - tx - 1;
                    }

                    var (sx, sy) = draw.Turn switch
                    {
                        1 => (ty, cell.Height - 1 - tx),
                        2 => (cell.Width - 1 - tx, cell.Height - 1 - ty),
                        3 => (cell.Width - 1 - ty, tx),
                        _ => (tx, ty)
                    };
                    var source = (sy * cell.Width + sx) * 4;
                    if (cell.Pixels[source + 3] != 0)
                    {
                        cell.Pixels.AsSpan(source, 4).CopyTo(pixels.AsSpan(destination, 4));
                    }
                }
            }
        }

        return pixels;
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("PG pose rendering: " + message + ".");
    }

    private sealed record ValidatedAtlas(
        int SheetWidth,
        int SheetHeight,
        int[] Offsets,
        int ZeroColor,
        bool Transparent,
        PgBodyCell[] Cells,
        int[][] Rectangles);
}
