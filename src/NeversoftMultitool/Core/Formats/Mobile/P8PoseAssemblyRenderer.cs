namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Ordered source body-cell assembly at an explicit clip phase and player/camera state.</summary>
public static class P8PoseAssemblyRenderer
{
    public static P8PoseRenderPlan Plan(P8PoseAssemblyFile file, P8PoseRenderRequest request,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(request);
        return Plan(file.Body,
            P8PoseEvaluator.Evaluate(file.Poses, request.ClipId, request.Phase, request.Mirror, token),
            file.Profile, request, token);
    }

    internal static P8PoseRenderPlan Plan(P8BodyData body, P8EvaluatedPose pose, P8PoseAssemblyProfile profile,
        P8PoseRenderRequest request, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(pose);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(request);
        token.ThrowIfCancellationRequested();
        if (body.Components.Count != 26 || body.Groups.Count != 30 || body.Atlases.Count > 1024 ||
            pose.PositionsQ8.Count != 25 ||
            profile.ViewportWidth is < 1 or > 2048 || profile.ViewportHeight is < 1 or > 2048 ||
            profile.ProjectionNumerator is not (64 or 128 or 176 or 240 or 352))
        {
            throw Invalid("Source inventories or projection exceed the supported profile");
        }

        if (new[] { request.PlayerX, request.PlayerY, request.CameraX, request.CameraY }.Any(value =>
                Math.Abs((long)value) > 1_000_000))
        {
            throw Invalid("Player/camera state exceeds one million source world units");
        }

        for (var index = 0; index < pose.PositionsQ8.Count; index++)
        {
            if (pose.PositionsQ8[index].Joint != index || Math.Abs((long)pose.PositionsQ8[index].X) > 16_777_216 ||
                Math.Abs((long)pose.PositionsQ8[index].Y) > 16_777_216)
            {
                throw Invalid("Evaluated joint coordinates are invalid");
            }
        }

        if (body.Groups.Any(group => group.Plane == 1 && group.VariantCount != 0))
        {
            throw Invalid("This source profile has no verified alternate-plane body groups");
        }

        var atlases = new Dictionary<(int Part, int Variant), P8BodyAtlas>();
        foreach (var atlas in body.Atlases)
        {
            token.ThrowIfCancellationRequested();
            if (atlas.Plane != 0 || atlas.Part is < 0 or >= 15 || atlas.Variant is < 0 or >= 64 ||
                !atlases.TryAdd((atlas.Part, atlas.Variant), atlas))
            {
                throw Invalid("Body atlas identity is invalid or duplicated");
            }
        }

        var components = new List<P8PoseComponentSelection>();
        var draws = new List<P8PoseDraw>();
        for (var index = 0; index < body.Components.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var component = body.Components[index];
            if (component.Index != index || component.Part is < 0 or >= 15)
            {
                throw Invalid("Component identity is invalid");
            }

            var direction = Vector(component.Direction);
            var length = Length(direction);
            var bend = 0;
            var extent = 0;
            if (component.Bend is { } bendPair)
            {
                var vector = Vector(bendPair);
                bend = Length(vector);
                if (vector.X * direction.Y - vector.Y * direction.X > 0)
                {
                    bend = -bend;
                }
            }

            if (component.Extent is { } extentPair)
            {
                extent = Length(Vector(extentPair));
            }

            var first = pose.PositionsQ8[component.Direction.First];
            var second = pose.PositionsQ8[component.Direction.Second];
            var worldX = (((first.X + second.X) * 5) >> 8) + request.PlayerX - request.CameraX;
            var worldY = (((first.Y + second.Y) * 5) >> 8) + request.CameraY - request.PlayerY;
            var centerX = profile.ViewportWidth / 2 +
                          P8PoseMath.Divide(worldX * profile.ProjectionNumerator + 3000, 6000);
            var centerY = profile.ViewportHeight / 2 -
                          P8PoseMath.Divide(worldY * profile.ProjectionNumerator + 3000, 6000);
            var angle = P8PoseMath.Angle16(direction.X, direction.Y);
            P8BodyAtlas? selected = null;
            var best = 999999;
            foreach (var candidate in atlases.Values.Where(atlas => atlas.Part == component.Part)
                         .OrderBy(atlas => atlas.Variant))
            {
                var a = length - candidate.Length;
                var b = bend - candidate.Bend;
                var c = extent - candidate.Extent;
                var error = unchecked(a * a + b * b + c * c);
                if (error < best)
                {
                    selected = candidate;
                    best = error;
                }
            }

            var selection = new P8PoseComponentSelection(index, component.Part, length, bend, extent,
                angle, [centerX, centerY], selected?.Variant, best, null, null, null, null, null);
            if (selected is { RotationCount: not 0 })
            {
                if (selected.CellCount is < 1 or > 32 || selected.RotationCount != selected.CellCount * 4 ||
                    selected.Cells.Count != selected.CellCount || selected.EncodedLength == 0)
                {
                    throw Invalid("Selected body atlas is absent or has invalid rotations");
                }

                var orientation = (angle * selected.RotationCount + 2880) / 5760;
                if (orientation == selected.RotationCount)
                {
                    orientation = 0;
                }

                var cellIndex = orientation % selected.CellCount;
                var cell = selected.Cells[cellIndex];
                var rotations = cell.Orientations.Where(item => item.Index == orientation).ToArray();
                if (cell.Index != cellIndex || rotations.Length != 1)
                {
                    throw Invalid("Selected cell orientation is invalid");
                }

                var rotation = rotations[0];
                var turn = orientation / selected.CellCount;
                if (cell.Width is < 1 or > 2048 || cell.Height is < 1 or > 2048 ||
                    cell.Pixels.Length != (long)cell.Width * cell.Height * 4 || turn is < 0 or > 3 ||
                    rotation.Width != (turn % 2 == 0 ? cell.Width : cell.Height) ||
                    rotation.Height != (turn % 2 == 0 ? cell.Height : cell.Width))
                {
                    throw Invalid("Selected body crop exceeds its pixel bounds");
                }

                var height = rotation.Height;
                if (profile.CacheMode == "cached-sheet")
                {
                    height = Math.Min(selected.Cells.Max(item => Math.Max(item.Width, item.Height)),
                        rotation.LogicalHeight);
                }
                else if (profile.CacheMode is not ("runtime-rotations" or "cached-rotations"))
                {
                    throw Invalid("Unknown native body cache strategy");
                }

                if (height < rotation.Height || height > 2048)
                {
                    throw Invalid("Cached body sheet has invalid logical clipping");
                }

                var x = checked(centerX + rotation.OffsetX);
                var y = checked(centerY + rotation.OffsetY);
                selection = selection with
                {
                    Orientation = orientation,
                    Cell = cellIndex,
                    Rotation = rotation,
                    X = x,
                    Y = y
                };
                draws.Add(new P8PoseDraw(x, y, rotation.Width, height, cell, turn, selected.PaletteZeroColor,
                    selected.PaletteZeroTransparent));
            }

            components.Add(selection);
        }

        var bounds = draws.Count == 0
            ? new P8PoseRenderView(0, 0, 1, 1)
            : new P8PoseRenderView(
                draws.Min(draw => draw.X), draws.Min(draw => draw.Y),
                checked(draws.Max(draw => draw.X + draw.Width) - draws.Min(draw => draw.X)),
                checked(draws.Max(draw => draw.Y + draw.Height) - draws.Min(draw => draw.Y)));
        var view = request.Viewport
            ? new P8PoseRenderView(0, 0, profile.ViewportWidth, profile.ViewportHeight)
            : bounds;
        if (view.Width is < 1 or > 2048 || view.Height is < 1 or > 2048 || (long)view.Width * view.Height > 4_194_304)
        {
            throw Invalid("Pose image exceeds the 2,048-axis/four-megapixel budget");
        }

        long work = 0;
        foreach (var draw in draws)
        {
            token.ThrowIfCancellationRequested();
            var width = Math.Max(0, Math.Min(draw.X + draw.Width, view.X + view.Width) - Math.Max(draw.X, view.X));
            var height = Math.Max(0, Math.Min(draw.Y + draw.Height, view.Y + view.Height) - Math.Max(draw.Y, view.Y));
            work += (long)width * height;
            if (work > 67_108_864)
            {
                throw Invalid("Pose exceeds the raster work budget");
            }
        }

        return new P8PoseRenderPlan(pose, request, bounds, view, components, draws);

        (int X, int Y) Vector(P8BodyJointPair pair)
        {
            if ((uint)pair.First >= 25 || (uint)pair.Second >= 25)
            {
                throw Invalid("Component references a missing joint");
            }

            var a = pose.PositionsQ8[pair.First];
            var b = pose.PositionsQ8[pair.Second];
            var x = (b.X - a.X) >> 8;
            var y = (b.Y - a.Y) >> 8;
            if (Math.Abs((long)x) > 4096 || Math.Abs((long)y) > 4096)
            {
                throw Invalid("Body metric exceeds its native arithmetic budget");
            }

            return (x, y);
        }

        static int Length((int X, int Y) vector)
        {
            return P8PoseMath.Root(vector.X * vector.X + vector.Y * vector.Y);
        }
    }

    public static byte[] Render(P8PoseRenderPlan plan, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        token.ThrowIfCancellationRequested();
        var view = plan.View;
        var pixels = new byte[view.Width * view.Height * 4];
        foreach (var draw in plan.Draws)
        {
            var x0 = Math.Max(draw.X, view.X);
            var y0 = Math.Max(draw.Y, view.Y);
            var x1 = Math.Min(draw.X + draw.Width, view.X + view.Width);
            var y1 = Math.Min(draw.Y + draw.Height, view.Y + view.Height);
            var cell = draw.Cell;
            for (var y = y0; y < y1; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = x0; x < x1; x++)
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

                    var (sx, sy) = draw.Turn switch
                    {
                        0 => (tx, ty),
                        1 => (ty, cell.Height - 1 - tx),
                        2 => (cell.Width - 1 - tx, cell.Height - 1 - ty),
                        _ => (cell.Width - 1 - ty, tx)
                    };
                    var source = (sy * cell.Width + sx) * 4;
                    var alpha = cell.Pixels[source + 3];
                    if (alpha is not (0 or 255))
                    {
                        throw Invalid("Body pixels have unverified partial transparency");
                    }

                    if (alpha != 0)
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
        return new InvalidDataException("P8 pose rendering: " + message + ".");
    }
}
