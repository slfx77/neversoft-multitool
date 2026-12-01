namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Source-ordered native PG views at an explicit camera, with authored uncollected placements.</summary>
public static class PgSceneRenderer
{
    public const string TrianglePolicy =
        "Integer pixel-coordinate closed-edge triangles; handset MIDP/Nokia DirectGraphics edge coverage is not reproduced.";

    public const string State = "Authored visible placements, uncollected; no rider or moving pickup offset.";

    public static PgSceneRenderPlan Prepare(PgSceneData data, int areaIndex, PgSceneRenderProfile profile,
        PgSceneCamera camera, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        token.ThrowIfCancellationRequested();
        if (profile.PointChainMode != "direct-triangles")
        {
            throw Invalid("Cached native views require the original source profile.");
        }

        return PrepareCore(data, areaIndex, profile, camera, [], token);
    }

    public static PgSceneRenderPlan Prepare(PgSceneSource source, int areaIndex, PgSceneCamera camera,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        return PrepareCore(source.Data, areaIndex, PgSceneRenderProfiles.ForOriginal(source), camera,
            PgScenePointChainCache.Generate(source, token), token);
    }

    private static PgSceneRenderPlan PrepareCore(PgSceneData data, int areaIndex, PgSceneRenderProfile profile,
        PgSceneCamera camera, IReadOnlyList<PgSceneCachedPointChain> pointChains, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(camera);
        token.ThrowIfCancellationRequested();
        if (areaIndex < 0 || areaIndex >= data.Areas.Count || profile.Width is < 1 or > 1024 ||
            profile.Height is < 1 or > 1024 || profile.Projection is not (4363 or 6400 or 8727 or 12000 or 20000) ||
            Math.Abs((long)camera.X) > PgSceneCamera.CoordinateLimit ||
            Math.Abs((long)camera.Y) > PgSceneCamera.CoordinateLimit)
        {
            throw Invalid("Area, native canvas, projection or camera exceeds the supported bounds.");
        }

        var cached = profile.PointChainMode == "cached-indexed-triangles";
        if (!cached && profile.PointChainMode != "direct-triangles")
        {
            throw Invalid("Unsupported point-chain source path.");
        }

        var triangles = pointChains.SelectMany(chain => chain.Segments.Where(segment => segment.Generated)
                .Select(segment => (Key: (chain.Layer, chain.Definition, segment.Index), Image: new PgSceneImage(
                    segment.Index,
                    data.Bindings.MatrixResource + 4, chain.SourceDefinitionOffset, 0, 0, segment.Width, segment.Height,
                    "", segment.Pixels))))
            .ToDictionary(item => item.Key, item => item.Image);
        var area = data.Areas[areaIndex];
        var images = data.ImageBanks.SelectMany(bank => bank.Images.Where(image => !image.Missing)
                .Select(image => (Key: (bank.Slot, image.Index), Image: image)))
            .ToDictionary(item => item.Key, item => item.Image);
        foreach (var item in data.Collectibles)
        {
            images[(3, item.Slot)] = item.Image;
        }

        var calls = new List<PgSceneDrawCall>();
        var clip = new PgSceneClip(0, 0, profile.Width, profile.Height);
        var layer = -1;
        var placement = -1;
        long work = 0;

        int Divisor(int index, bool y)
        {
            return unchecked(profile.Projection * (y ? data.Scales[index].Y : data.Scales[index].X)) >> 8;
        }

        int Project(int coordinate, int divisor)
        {
            return JavaDivide(unchecked(coordinate << 8), divisor);
        }

        void Add(PgSceneDrawCall call)
        {
            token.ThrowIfCancellationRequested();
            if (calls.Count >= 100_000 || new[]
                        { call.X, call.Y, call.Width, call.Height, clip.Left, clip.Top, clip.Right, clip.Bottom }
                    .Any(value => Math.Abs((long)value) > 16_777_216))
            {
                throw Invalid("Draw calls exceed the bounded native-view plan.");
            }

            var left = Math.Max(0L, Math.Max(clip.Left, call.X));
            var top = Math.Max(0L, Math.Max(clip.Top, call.Y));
            var right = Math.Min(profile.Width, Math.Min(clip.Right, (long)call.X + call.Width));
            var bottom = Math.Min(profile.Height, Math.Min(clip.Bottom, (long)call.Y + call.Height));
            work += Math.Max(0, right - left) * Math.Max(0, bottom - top);
            if (work > 67_108_864)
            {
                throw Invalid("Scene exceeds the raster work budget.");
            }

            calls.Add(call);
        }

        void Fill(int x, int y, int width, int height, byte[] color)
        {
            Add(new PgSceneDrawCall(layer, placement,
                "fillRect", clip, x, y, width, height, color.ToArray(), null, [], null));
        }

        void Draw(PgSceneImage image, int x, int y, PgSceneImageReference source)
        {
            Add(new PgSceneDrawCall(layer, placement,
                "drawImage", clip, x, y, image.Width, image.Height, [], source, [], image));
        }

        void Triangle(PgSceneScreenPoint a, PgSceneScreenPoint b, PgSceneScreenPoint c, byte[] color)
        {
            var x = Math.Min(a.X, Math.Min(b.X, c.X));
            var y = Math.Min(a.Y, Math.Min(b.Y, c.Y));
            Add(new PgSceneDrawCall(layer, placement, "fillTriangle", clip, x, y,
                    checked(Math.Max(a.X, Math.Max(b.X, c.X)) - x + 1),
                    checked(Math.Max(a.Y, Math.Max(b.Y, c.Y)) - y + 1), color.ToArray(), null, [a, b, c], null)
            { Api = profile.TriangleApi });
        }

        PgSceneImage? Image(int slot, int index)
        {
            return images.GetValueOrDefault((slot, index));
        }

        void ResetClip()
        {
            clip = new PgSceneClip(0, 0, profile.Width, profile.Height);
        }

        var backdrop = data.Backdrops[area.Backdrop];
        var horizon = unchecked(profile.Height / 2 - (data.Scales[0].Y == 0 ? 0 : Project(camera.Y, Divisor(0, true))));
        var backdropImage = backdrop.Image is { Missing: false } present ? present : null;
        var backdropHeight = backdropImage?.Height ?? 0;
        if (horizon - backdropHeight > 0)
        {
            Fill(0, 0, profile.Width, horizon - backdropHeight, backdrop.UpperColor);
        }

        if (backdropImage != null)
        {
            var offset = unchecked(Project(camera.X, Divisor(0, false)) - profile.Width / 2) % backdropImage.Width;
            if (offset < 0)
            {
                offset += backdropImage.Width;
            }

            for (var x = 0; x < profile.Width + backdropImage.Width; x += backdropImage.Width)
            {
                Draw(backdropImage, x - offset, horizon - backdropHeight,
                    new PgSceneImageReference("backdrop", -1, area.Backdrop));
            }
        }

        if (horizon < profile.Height)
        {
            Fill(0, horizon, profile.Width, profile.Height - horizon, backdrop.LowerColor);
        }

        for (layer = 0; layer < 6; layer++)
        {
            var selected = area.Layers[layer];
            if (layer == 4 || selected.ResourceId == -1 || data.Visibility[layer + 1] != 1)
            {
                continue;
            }

            var sx = Divisor(layer + 1, false);
            var sy = Divisor(layer + 1, true);
            var dx = Project(camera.X, sx);
            var dy = Project(camera.Y, sy);

            int X(int x)
            {
                return unchecked(profile.Width / 2 + Project(x, sx) - dx);
            }

            int Y(int y)
            {
                return unchecked(profile.Height / 2 + Project(y, sy) - dy);
            }

            var left = unchecked(camera.X - ((profile.Width * sx) >> 8));
            var right = unchecked(camera.X + ((profile.Width * sx) >> 8));
            var top = unchecked(camera.Y - ((profile.Height * sy) >> 8));
            var bottom = unchecked(camera.Y + ((profile.Height * sy) >> 8));
            foreach (var item in selected.Placements)
            {
                token.ThrowIfCancellationRequested();
                placement = item.Index;
                if (item.Hidden)
                {
                    continue;
                }

                var definition = data.Definitions[layer].Records[item.Definition];
                var index = item.Definition;
                var x = item.X;
                var y = item.Y;
                var sprite = Image(layer, index);
                if (x < right && y < bottom)
                {
                    if ((definition.Flags & 1) != 0)
                    {
                        var x1 = unchecked(x + item.ExtentX!.Value * 10);
                        var y1 = unchecked(y + item.ExtentY!.Value * 10);
                        if (x1 > left && y1 > top)
                        {
                            var px = X(x);
                            var py = Y(y);
                            var px1 = X(x1);
                            var py1 = Y(y1);
                            if (px < profile.Width && py < profile.Height && px1 > 0 && py1 > 0)
                            {
                                if (sprite != null)
                                {
                                    if ((definition.Flags & 4) != 0)
                                    {
                                        var first = Image(layer, index + 1);
                                        var last = Image(layer, index + 2);
                                        var fw = first?.Width ?? 0;
                                        var lw = last?.Width ?? 0;
                                        var run = definition.SlopeRun == 0 ? 1 : definition.SlopeRun;

                                        int Slope(int origin)
                                        {
                                            return JavaDivide(unchecked((origin - px) * definition.SlopeRise), run);
                                        }

                                        if (first != null)
                                        {
                                            Draw(first, px, py, new PgSceneImageReference("bank", layer, index + 1));
                                        }

                                        clip = new PgSceneClip(px + fw, 0, px1 - lw, profile.Height);
                                        for (var origin = px + fw;
                                             origin < px1 - lw;
                                             origin = checked(origin + sprite.Width))
                                        {
                                            Draw(sprite, origin, unchecked(py + Slope(origin)),
                                                new PgSceneImageReference("bank", layer, index));
                                        }

                                        ResetClip();
                                        if (last != null)
                                        {
                                            Draw(last, px1 - lw, unchecked(py + Slope(px1 - lw)),
                                                new PgSceneImageReference("bank", layer, index + 2));
                                        }
                                    }
                                    else
                                    {
                                        clip = new PgSceneClip(px, py, px1, py1);
                                        for (var ty = py; ty < py1; ty = checked(ty + sprite.Height))
                                        {
                                            for (var tx = px; tx < px1; tx = checked(tx + sprite.Width))
                                            {
                                                Draw(sprite, tx, ty, new PgSceneImageReference("bank", layer, index));
                                            }
                                        }

                                        ResetClip();
                                    }
                                }
                                else
                                {
                                    var fillX = px;
                                    var fillWidth = unchecked(px1 - px);
                                    var fillHeight = unchecked(py1 - py);
                                    if (profile.ClipColoredRectangleX)
                                    {
                                        if (fillX < 0)
                                        {
                                            fillWidth = unchecked(fillWidth + fillX);
                                            fillX = 0;
                                        }

                                        if (fillWidth > profile.Width)
                                        {
                                            fillWidth = profile.Width;
                                        }
                                    }

                                    Fill(fillX, py, fillWidth, fillHeight, definition.Color);
                                    if (profile.RepairColoredRectangles)
                                    {
                                        if (definition.Color.AsSpan().SequenceEqual(new byte[] { 97, 70, 27 }))
                                        {
                                            Fill(0, py, 240, fillHeight, definition.Color);
                                        }
                                        else if (areaIndex == 7 && definition.Color.AsSpan()
                                                     .SequenceEqual(new byte[] { 65, 47, 18 }))
                                        {
                                            Fill(px, py, 1920, fillHeight, definition.Color);
                                            Fill(unchecked(px + 1920), py, 1920, fillHeight, definition.Color);
                                        }
                                    }
                                }
                            }
                        }
                    }
                    else if (x > left && y > top && sprite != null)
                    {
                        var px = X(x) - (sprite.Width >> 1);
                        var py = Y(y) - sprite.Height + 1;
                        if (px < profile.Width && py < profile.Height && px + sprite.Width > 0 &&
                            py + sprite.Height > 0)
                        {
                            Draw(sprite, px, py, new PgSceneImageReference("bank", layer, index));
                        }
                    }
                }

                if ((definition.Flags & 8) == 0)
                {
                    continue;
                }

                var bounds = NativeBounds(definition.Points);
                if (x >= right || unchecked(x + bounds.X * 10) <= left || y <= top ||
                    unchecked(y - bounds.Y * 10) >= bottom)
                {
                    continue;
                }

                var originX = X(x);
                var originY = Y(y);
                PgSceneScreenPoint? previous = null;
                var segment = -1;
                foreach (var point in definition.Points)
                {
                    var q = new PgSceneScreenPoint(unchecked(Project(point.X * 10, sy) + originX),
                        unchecked(originY - Project(point.Y * 10, sy)));
                    if (previous is { } p)
                    {
                        var baseline = Math.Max(p.Y, q.Y);
                        if (cached)
                        {
                            if (triangles.TryGetValue((layer, index, segment), out var tile))
                            {
                                Draw(tile, Math.Min(p.X, q.X), baseline - tile.Height,
                                    new PgSceneImageReference("chain", layer, index, segment));
                            }
                        }
                        else
                        {
                            Triangle(p, q,
                                p.Y > q.Y ? new PgSceneScreenPoint(q.X, p.Y) : new PgSceneScreenPoint(p.X, q.Y),
                                definition.Color);
                        }

                        Fill(Math.Min(p.X, q.X), baseline, Math.Abs(q.X - p.X), unchecked(originY - baseline),
                            definition.Color);
                    }

                    previous = q;
                    segment++;
                }
            }
        }

        return new PgSceneRenderPlan(profile, camera, areaIndex, calls, work);
    }

    public static PgSceneRender Render(PgSceneRenderPlan plan, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        token.ThrowIfCancellationRequested();
        var width = plan.Profile.Width;
        var height = plan.Profile.Height;
        var backdrop = new byte[checked(width * height * 4)];
        var layers = Enumerable.Range(0, 6).Select(_ => new byte[backdrop.Length]).ToArray();
        var composite = new byte[backdrop.Length];
        foreach (var call in plan.Calls)
        {
            token.ThrowIfCancellationRequested();
            var target = call.Layer == -1 ? backdrop : layers[call.Layer];
            var left = Math.Max(0, Math.Max(call.Clip.Left, call.X));
            var top = Math.Max(0, Math.Max(call.Clip.Top, call.Y));
            var right = Math.Min(width, Math.Min(call.Clip.Right, checked(call.X + call.Width)));
            var bottom = Math.Min(height, Math.Min(call.Clip.Bottom, checked(call.Y + call.Height)));
            for (var y = top; y < bottom; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = left; x < right; x++)
                {
                    if (call.Kind == "fillTriangle" && !Inside(x, y, call.Points))
                    {
                        continue;
                    }

                    var offset = (y * width + x) * 4;
                    if (call.Image is { } image)
                    {
                        var source = ((y - call.Y) * image.Width + x - call.X) * 4;
                        Blend(image.Pixels.AsSpan(source, 4), target.AsSpan(offset, 4));
                        Blend(image.Pixels.AsSpan(source, 4), composite.AsSpan(offset, 4));
                    }
                    else
                    {
                        call.Color.CopyTo(target, offset);
                        target[offset + 3] = 255;
                        call.Color.CopyTo(composite, offset);
                        composite[offset + 3] = 255;
                    }
                }
            }
        }

        return new PgSceneRender(backdrop, layers, composite);
    }

    internal static PgSceneScreenPoint NativeBounds(IReadOnlyList<PgPoint> points)
    {
        var maxX = 0;
        var maxY = 0;
        var minX = int.MaxValue;
        var minY = int.MaxValue;
        foreach (var point in points)
        {
            if (point.X > maxX)
            {
                maxX = point.X;
            }
            else if (point.X < minX)
            {
                minX = point.X;
            }

            if (point.Y > maxY)
            {
                maxY = point.Y;
            }
            else if (point.Y < minY)
            {
                minY = point.Y;
            }
        }

        return new PgSceneScreenPoint(unchecked(maxX - minX), unchecked(maxY - minY));
    }

    private static int JavaDivide(int numerator, int denominator)
    {
        if (denominator == 0)
        {
            throw Invalid("Native projection divisor is zero.");
        }

        return numerator == int.MinValue && denominator == -1 ? int.MinValue : numerator / denominator;
    }

    private static bool Inside(int x, int y, IReadOnlyList<PgSceneScreenPoint> points)
    {
        long Cross(PgSceneScreenPoint a, PgSceneScreenPoint b)
        {
            return ((long)b.X - a.X) * (y - a.Y) - ((long)b.Y - a.Y) * (x - a.X);
        }

        var a = Cross(points[0], points[1]);
        var b = Cross(points[1], points[2]);
        var c = Cross(points[2], points[0]);
        return (a >= 0 && b >= 0 && c >= 0) || (a <= 0 && b <= 0 && c <= 0);
    }

    private static void Blend(ReadOnlySpan<byte> source, Span<byte> target)
    {
        var alpha = source[3];
        if (alpha == 0)
        {
            return;
        }

        if (alpha == 255 || target[3] == 0)
        {
            source.CopyTo(target);
            return;
        }

        var weight = alpha * 255 + target[3] * (255 - alpha);
        for (var i = 0; i < 3; i++)
        {
            target[i] = (byte)((source[i] * alpha * 255 + target[i] * target[3] * (255 - alpha) + weight / 2) / weight);
        }

        target[3] = (byte)((weight + 127) / 255);
    }

    private static InvalidDataException Invalid(string text)
    {
        return new InvalidDataException("PG scene: " + text);
    }
}
