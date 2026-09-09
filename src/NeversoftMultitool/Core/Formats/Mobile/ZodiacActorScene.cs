using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Source-bound static actor placement with exact native raster corners and explicit preview pixels.</summary>
public static class ZodiacActorScene
{
    public const string RasterPolicy = "64px-authored-texture-affine-pixel-centre-inclusive-edge-v1";

    public const string OrientationPolicy =
        "Source heading applied to identity; explicit static adjusted orientation, without later state-dependent rotations";

    public const string Limitations =
        "Frame and actor state are explicit export choices, not a recovered initial animation or cadence. Native signed corners, separate rigid rounding, painter order and available gate/depth masks are preserved. Preview triangle fill uses inclusive pixel-centre edges and affine nearest authored 64px UVs; native RGB565 enhancement, lighting and edge rules are not emulated. An unavailable final-profile lookahead leaves the visible preview unoccluded and is recorded explicitly. No camera tracking, physics or gameplay simulation.";

    private const long Q = 1L << 30;

    public static Assets Load(byte[] prc, byte[] archive, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(prc);
        ArgumentNullException.ThrowIfNull(archive);
        token.ThrowIfCancellationRequested();
        if (prc.Length > 16 * 1024 * 1024 || archive.Length > 128 * 1024 * 1024)
        {
            throw new InvalidDataException("Zodiac actor source exceeds its carrier bound");
        }

        var native = ZodiacNativeData.Parse(prc, token);
        var scenes = ZodiacProjection.ReadSceneArchive(native.ArmImage, archive, token).ToArray();
        var entries = ZodiacArchive.GetFileList(archive);

        byte[] Member(string name)
        {
            var selected = entries.Where(entry => entry.FullName == name).ToArray();
            if (selected.Length != 1 || selected[0].Size > 16 * 1024 * 1024)
            {
                throw new InvalidDataException("Missing, ambiguous or oversized Zodiac actor member: " + name);
            }

            return ZodiacLvc.Decompress(
                archive.AsSpan(checked((int)selected[0].Offset), checked((int)selected[0].Size)), token);
        }

        var modelBank = Member("modldata.lvc");
        if (Hash(modelBank) != "8b20e9e22a1c902f7e8836d9fd38aff03f049ed529659a4158a4033a1c888ea3")
        {
            throw new NotSupportedException("Zodiac actor model bank revision is unverified");
        }

        var bank = ZodiacModelBank.Parse(modelBank, token);
        var rider = bank[0].Model;
        if (ZodiacRiderAppearance.TryCreate(rider.Data) == null)
        {
            throw new NotSupportedException("Zodiac actor model revision is unverified");
        }

        var textures = Member("textures.lvc");
        if (Hash(textures) != ZodiacRiderAppearance.TextureBankSha256)
        {
            throw new NotSupportedException("Zodiac actor texture revision is unverified");
        }

        return new Assets(native, scenes, rider, textures);
    }

    public static byte[] CreateInitializerGates()
    {
        return Enumerable.Range(0, 32)
            .Select(index => (byte)(index == 0 || index >= 3 && (index & 1) != 0 ? 1 : 0)).ToArray();
    }

    internal static int[] HeadingMatrix(int[] table, byte heading)
    {
        var angle = heading * 16;
        var sin = table[angle & 1023];
        var cos = table[1024 - (angle & 1023)];
        (sin, cos) = (angle >> 10) switch { 0 => (sin, cos), 1 => (cos, -sin), 2 => (-sin, -cos), _ => (-cos, sin) };
        return [cos, sin, 0, -sin, cos, 0, 0, 0, (int)Q];
    }

    internal static ZodiacNativeData.Point ComputeVisualPosition(ZodiacNativeData.Point point, int[] orientation, byte state)
    {
        var column = state == 4 ? 0 : 2;
        var sign = state == 4 && orientation[6 + column] < 0 ? -1 : 1;

        int Offset(int row)
        {
            return unchecked((((orientation[row * 3 + column] * sign) >> 15) * 0x600) >> 15);
        }

        return new ZodiacNativeData.Point(unchecked(point.X + Offset(0)), unchecked(point.Y + Offset(1)),
            unchecked(point.Z + Offset(2)));
    }

    internal static int[] Multiply(int[] left, int[] right)
    {
        var result = new int[9];
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                result[row * 3 + column] = unchecked((int)(((long)left[row * 3] * right[column]
                                                        + (long)left[row * 3 + 1] * right[3 + column] +
                                                        (long)left[row * 3 + 2] * right[6 + column]) >> 30));
            }
        }

        return result;
    }

    internal static int[] ProjectVertex(int[] matrix, int[] vertex)
    {
        return Enumerable.Range(0, 3)
            .Select(row =>
                unchecked(matrix[row * 3] * vertex[0] + matrix[row * 3 + 1] * vertex[1] +
                          matrix[row * 3 + 2] * vertex[2]) >> 24).ToArray();
    }

    internal static Pose ReadPose(GbaThps4RiderModel.ModelInfo model, ZodiacRiderAppearance appearance, int frame,
        int[] orientation, CancellationToken token = default)
    {
        var matrix = Multiply([-(int)Q, (int)Q, 0, (int)(Q / 2), (int)(Q / 2), -(int)Q, -(int)Q, -(int)Q, 0],
                orientation)
            .Select(value => value >> 8).ToArray();
        var frameOffset = checked(model.PoseOffset + frame * model.FrameStride);
        var header = model.Data.AsSpan(frameOffset, 4).ToArray();
        var origin = ProjectVertex(matrix, header.Take(3).Select(value => (int)unchecked((sbyte)value)).ToArray())
            .Select(value => (int)unchecked((sbyte)(32 - value))).ToArray();
        var parts = new List<Part>();
        foreach (var part in model.Parts)
        {
            token.ThrowIfCancellationRequested();
            var alternate = appearance.SelectedOutfit.AlternatePart == part.Index;
            int source;
            if (alternate)
            {
                source = 0xD60;
            }
            else
            {
                source = part.IsStatic ? part.StaticOffset : frameOffset + part.FrameOffset;
            }
            var partMatrix = matrix;
            var partOrigin = origin;
            Rigid? rigid = null;
            if (part.IsStatic)
            {
                var at = frameOffset + part.FrameOffset;
                var translation = model.Data.AsSpan(at, 3).ToArray().Select(value => (int)unchecked((sbyte)value))
                    .ToArray();
                var rotation = unchecked((uint)I32(model.Data, at + 4));
                partMatrix = Multiply(matrix, ZodiacModelPose.RotationMatrixQ30(rotation));
                var translated = ProjectVertex(matrix, translation);
                partOrigin = origin.Select((value, axis) => (int)unchecked((sbyte)(value + translated[axis])))
                    .ToArray();
                rigid = new Rigid(at, translation, model.Data[at + 3], rotation);
            }

            var vertices = new int[part.VertexCount][];
            for (var index = 0; index < vertices.Length; index++)
            {
                var input = model.Data.AsSpan(source + index * 3, 3).ToArray()
                    .Select(value => (int)unchecked((sbyte)value)).ToArray();
                vertices[index] = ProjectVertex(partMatrix, input)
                    .Select((value, axis) => (int)unchecked((sbyte)(value + partOrigin[axis]))).ToArray();
            }

            parts.Add(new Part(part.Index, source, alternate, rigid, partMatrix.ToArray(), partOrigin.ToArray(),
                vertices));
        }

        var faces = appearance.ReadSelectedFaces(model).Select(selected =>
        {
            var face = selected.Face;
            var vertices = parts[face.Part].Vertices;
            int[][] corners = [vertices[face.V0], vertices[face.V1], vertices[face.V2]];
            var a = corners[0];
            var b = corners[1];
            var c = corners[2];
            var area = a[0] * (b[1] - c[1]) + b[0] * (c[1] - a[1]) + c[0] * (a[1] - b[1]);
            return new Face(face.Part, selected.PartFaceIndex, selected.SourceOffset,
                model.Data.AsSpan(selected.SourceOffset, 12).ToArray(),
                corners, area, Math.Clamp((a[2] + b[2] + c[2]) / 3, 0, 255), area > 0);
        }).ToArray();
        var order = Enumerable.Range(0, faces.Length).Where(index => !faces[index].Culled)
            .OrderByDescending(index => faces[index].Depth).ThenByDescending(index => index).ToArray();
        return new Pose(frame, frameOffset, header, orientation.ToArray(), matrix, origin, parts.ToArray(), faces,
            order);
    }

    internal static (MaskResult Result, byte[] Coverage) SelectMask(ZodiacNativeData.Occlusion? mask, int left, int top,
        int u, int depth, byte[] gates, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (gates.Length != 32 || gates.Any(value => value > 1))
        {
            throw new ArgumentException("Expected 32 binary gates");
        }

        var ax = left & ~15;
        var ay = top & ~15;
        var cx = (ax + 8) / 64;
        var cy = (ay + 8) / 64;
        var visited = new List<Decision>();
        var pixels = new byte[4096];

        (MaskResult, byte[]) Result(string status, int? selected = null)
        {
            return (new MaskResult(status, [left, top], [ax, ay], 80,
                [left & 15, top & 15], [cx, cy], u, depth, visited.ToArray(), selected), pixels);
        }

        if (mask == null)
        {
            return Result("no-mask");
        }

        var width = mask.Width / 64;
        var height = mask.Height / 64;
        if ((uint)cx >= width || (uint)cy >= height)
        {
            return Result("outside-map");
        }

        var map = mask.Blocks[0].Data;
        var objects = mask.Blocks[1].Data;
        var first = I16(map, (cy * width + cx) * 2);
        if (first < 0)
        {
            return Result("empty-cell");
        }

        var profiles = (mask.DepthProfiles ?? []).ToDictionary(profile => profile.RelativeOffset);
        for (var index = (int)first; index < first + 4096; index++)
        {
            token.ThrowIfCancellationRequested();
            if (index >= objects.Length / 12)
            {
                throw new InvalidDataException("Actor mask chain exceeds its object pool");
            }

            var rec = objects.AsSpan(index * 12, 12).ToArray();
            var gate = rec[6];
            var relative = U16(rec, 10) & ~1;
            if (gate >= gates.Length || !profiles.TryGetValue(relative, out var profile))
            {
                throw new InvalidDataException("Actor mask gate/profile reference is unavailable");
            }

            var predicate = "disabled";
            var available = true;
            var passes = false;
            Lookahead? lookahead = null;
            if (gates[gate] != 0)
            {
                (available, passes, lookahead) = EvaluateProfile(profile, mask.DepthTable, u, depth);
                if (!available)
                {
                    predicate = "unavailable-final-lookahead";
                }
                else
                {
                    predicate = passes ? "true" : "false";
                }
            }

            visited.Add(new Decision(index, rec, gate, gates[gate] != 0, relative, profile.Offset,
                profile.Data.ToArray(), predicate, lookahead));
            if (!available)
            {
                return Result("unavailable-final-lookahead");
            }

            if (passes)
            {
                var grids = mask.Blocks[2].Data;
                var metas = mask.Blocks[3].Data;
                var elements = mask.Blocks[4].Data;
                var start = U16(rec, 8) / 2;
                for (var y = 0; y < 64; y++)
                {
                    token.ThrowIfCancellationRequested();
                    var ly = top + y - cy * 64 - rec[1];
                    if (ly < 0 || ly >= rec[3] - rec[1])
                    {
                        continue;
                    }

                    for (var x = 0; x < 64; x++)
                    {
                        var lx = left + x - cx * 64 - rec[0];
                        if (lx < 0 || lx >= rec[2] - rec[0])
                        {
                            continue;
                        }

                        var meta = U16(grids, (start + ly / 32 * rec[4] + lx / 32) * 2);
                        var element = U16(metas, meta * 8 + (ly / 16 % 2 * 2 + lx / 16 % 2) * 2);
                        if (element != 0 && (U16(elements, element * 32 + ly % 16 * 2) & (1 << (lx % 16))) != 0)
                        {
                            pixels[y * 64 + x] = 255;
                        }
                    }
                }

                return Result("selected", index);
            }

            if (rec[5] != 0)
            {
                return Result("no-passing-object");
            }
        }

        throw new InvalidDataException("Actor mask chain exceeds its work bound");
    }

    /// <summary>
    ///     ARM 0x5A2A4..0x5A32C uses the stored POINT count as its delta-loop bound.
    ///     After the owned count-1 deltas, it addresses exactly one additional pair.
    ///     Reproduce those literal bytes only inside the preserved original depth pool;
    ///     never append an endpoint or reinterpret a neighboring profile's meaning.
    /// </summary>
    internal static (bool Available, bool Passes, Lookahead? Lookahead) EvaluateProfile(
        ZodiacNativeData.DepthProfile profile, ZodiacNativeData.Block? pool, int u, int v)
    {
        if (profile.TryEvaluate(u, v, out var passes))
        {
            return (true, passes, null);
        }

        var relative = (long)profile.Offset - (pool?.Offset ?? 0) + profile.Data.Length;
        if (pool == null || relative < 0 || relative > pool.Data.Length - 4)
        {
            return (false, false, null);
        }

        var at = (int)relative;
        var du = I16(pool.Data, at);
        var dv = I16(pool.Data, at + 2);
        var lookahead = new Lookahead(pool.Offset + at, pool.Data.AsSpan(at, 4).ToArray(), du, dv);
        var currentU = (int)profile.StartU;
        var currentV = (int)profile.StartV;
        foreach (var step in profile.Steps)
        {
            currentU = unchecked(currentU + step.DeltaU);
            currentV = unchecked(currentV + step.DeltaV);
        }

        // The native count check rejects when U reaches this final raw interval end.
        // It does not continue looking through subsequent records indefinitely.
        if (u >= unchecked(currentU + du))
        {
            return (true, false, lookahead);
        }

        return (true, unchecked(dv * (u - currentU)) <= unchecked(du * (v - currentV)), lookahead);
    }

    internal static byte[] RasterPreview(Pose pose, byte[] texture, CancellationToken token = default)
    {
        if (texture.Length != 64 * 64 * 4 || pose.Faces.Length > 512 || pose.DrawOrder.Length > 512)
        {
            throw new InvalidDataException("Actor preview exceeds its texture or triangle budget");
        }

        var output = new byte[4096 * 4];
        foreach (var index in pose.DrawOrder)
        {
            token.ThrowIfCancellationRequested();
            var face = pose.Faces[index];
            var p = face.Corners.Select(corner => new[] { corner[0] * 2, corner[1] * 2 }).ToArray();

            static int Edge(int[] a, int[] b, int x, int y)
            {
                return (b[0] - a[0]) * (y - a[1]) - (b[1] - a[1]) * (x - a[0]);
            }

            var denominator = Edge(p[0], p[1], p[2][0], p[2][1]);
            if (denominator == 0)
            {
                continue;
            }

            for (var y = Math.Max(0, p.Min(point => point[1]) / 2);
                 y <= Math.Min(63, p.Max(point => point[1]) / 2);
                 y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = Math.Max(0, p.Min(point => point[0]) / 2);
                     x <= Math.Min(63, p.Max(point => point[0]) / 2);
                     x++)
                {
                    var a = Edge(p[1], p[2], x * 2 + 1, y * 2 + 1);
                    var b = Edge(p[2], p[0], x * 2 + 1, y * 2 + 1);
                    var c = Edge(p[0], p[1], x * 2 + 1, y * 2 + 1);
                    if (denominator < 0)
                    {
                        a = -a;
                        b = -b;
                        c = -c;
                    }

                    if (a < 0 || b < 0 || c < 0)
                    {
                        continue;
                    }

                    var u = Math.Clamp(
                        ((long)a * face.Data[4] + (long)b * face.Data[6] + (long)c * face.Data[8]) /
                        (Math.Abs(denominator) * 4L), 0, 63);
                    var v = Math.Clamp(
                        ((long)a * face.Data[5] + (long)b * face.Data[7] + (long)c * face.Data[9]) /
                        (Math.Abs(denominator) * 4L), 0, 63);
                    var at = checked((int)(v * 64 + u) * 4);
                    if (texture[at + 3] != 0)
                    {
                        texture.AsSpan(at, 4).CopyTo(output.AsSpan((y * 64 + x) * 4, 4));
                    }
                }
            }
        }

        return output;
    }

    public static byte[] Composite(int width, int height, byte[] background, RenderResult actor,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(background);
        token.ThrowIfCancellationRequested();
        if (width < 1 || height < 1 || (long)width * height > 32_000_000 ||
            background.Length != (long)width * height * 4)
        {
            throw new InvalidDataException("Actor scene canvas exceeds its pixel bound");
        }

        ArgumentNullException.ThrowIfNull(actor);
        var pixels = background.ToArray();
        for (var y = 0; y < 64; y++)
        {
            token.ThrowIfCancellationRequested();
            var py = actor.Metadata.Occlusion.TopLeft[1] + y;
            if ((uint)py >= height)
            {
                continue;
            }

            for (var x = 0; x < 64; x++)
            {
                var px = actor.Metadata.Occlusion.TopLeft[0] + x;
                var at = (y * 64 + x) * 4;
                if ((uint)px < width && actor.VisibleActorRgba[at + 3] != 0)
                {
                    actor.VisibleActorRgba.AsSpan(at, 4).CopyTo(pixels.AsSpan((py * width + px) * 4, 4));
                }
            }
        }

        return pixels;
    }

    private static int I32(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));
    }

    private static short I16(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset, 2));
    }

    private static ushort U16(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));
    }

    internal static string Hash(byte[] data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    public sealed record Options(
        int Level = 0,
        uint StartMask = 1,
        int? StartIndex = null,
        ZodiacNativeData.Point? RawPosition = null,
        byte? Heading = null,
        int Frame = 0,
        int Outfit = 0,
        int Board = 0,
        byte ActorState = 0,
        IReadOnlyDictionary<int, byte>? GateOverrides = null);

    public sealed record Start(
        int Index,
        int Offset,
        uint Flags,
        byte Heading,
        ZodiacNativeData.Point StoredPosition,
        ZodiacNativeData.Point RawPosition,
        byte[] Data);

    public sealed record StartTable(
        int Level,
        int HeaderOffset,
        int Offset,
        int TerminalOffset,
        Start[] Records,
        byte[] Data);

    public sealed record Rigid(int Offset, int[] Translation, byte Opaque, uint PackedRotation);

    public sealed record Part(
        int PartIndex,
        int SourceOffset,
        bool Alternate,
        Rigid? RigidPose,
        int[] RasterMatrix,
        int[] RasterOrigin,
        IReadOnlyList<int[]> Vertices);

    public sealed record Face(
        int PartIndex,
        int PartFaceIndex,
        int SourceOffset,
        byte[] Data,
        IReadOnlyList<int[]> Corners,
        int Area,
        int Depth,
        bool Culled);

    public sealed record Pose(
        int Frame,
        int FrameOffset,
        byte[] FrameHeader,
        int[] OrientationQ30,
        int[] RasterMatrix,
        int[] RasterOrigin,
        Part[] Parts,
        Face[] Faces,
        int[] DrawOrder);

    public sealed record Lookahead(int Offset, byte[] Data, short DeltaU, short DeltaV);

    public sealed record Decision(
        int ObjectIndex,
        byte[] Data,
        int GateIndex,
        bool Enabled,
        int ProfileRelativeOffset,
        int ProfileOffset,
        byte[] ProfileData,
        string Predicate,
        Lookahead? Lookahead);

    public sealed record MaskResult(
        string Status,
        int[] TopLeft,
        int[] AlignedTopLeft,
        int LookupSize,
        int[] Phase,
        int[] Cell,
        int U,
        int Depth,
        Decision[] Visited,
        int? SelectedObject);

    public sealed record Metadata(
        string Name,
        int Level,
        int SceneWidth,
        int SceneHeight,
        ZodiacProjection.Profile ProjectionProfile,
        StartTable Starts,
        Start? SelectedStart,
        string PositionPolicy,
        uint RequestedStartMask,
        ZodiacNativeData.Point RawPosition,
        byte Heading,
        byte ActorState,
        ZodiacNativeData.Point VisualPosition,
        ZodiacProjection.ProjectedPoint Projection,
        byte[] InitializerGates,
        byte[] SelectedGates,
        string GatePolicy,
        ZodiacRiderAppearance.Outfit Outfit,
        ZodiacRiderAppearance.Board Board,
        Pose Pose,
        MaskResult Occlusion,
        string ActorRgbaSha256,
        string MaskSha256,
        string VisibleActorRgbaSha256,
        int CoveredActorPixels,
        int ReferencedCornersOutsideRaster);

    public sealed record RenderResult(
        Metadata Metadata,
        byte[] TextureRgba,
        byte[] ActorRgba,
        byte[] Mask,
        byte[] VisibleActorRgba);

    public sealed class Assets
    {

        private static StartTable ReadStartTable(byte[] image, ZodiacNativeData.Level level)
        {
            var offset = I32(image, level.HeaderOffset + 44);
            var limit = image.Length;
            for (var field = 8; field < 48; field += 4)
            {
                var other = I32(image, level.HeaderOffset + field);
                if (other > offset)
                {
                    limit = Math.Min(limit, other);
                }
            }

            var records = new List<Start>();
            var at = offset;
            while (true)
            {
                if (at < 0 || at > limit - 4 || records.Count >= 65536)
                {
                    throw new InvalidDataException("Unterminated Zodiac start table");
                }

                var flags = unchecked((uint)I32(image, at));
                if (flags == 0)
                {
                    break;
                }

                if (at > limit - 16)
                {
                    throw new InvalidDataException("Zodiac start record enters another native pool");
                }

                var stored = new ZodiacNativeData.Point(I16(image, at + 8), I16(image, at + 10), I16(image, at + 12));
                records.Add(new Start(records.Count, at, flags, image[at + 4], stored,
                    new ZodiacNativeData.Point(stored.X << 8, stored.Y << 8, stored.Z << 8),
                    image.AsSpan(at, 16).ToArray()));
                at += 16;
            }

            return new StartTable(level.Index, level.HeaderOffset, offset, at, records.ToArray(),
                image.AsSpan(offset, at - offset + 4).ToArray());
        }

        private static StartTable CopyStarts(StartTable table)
        {
            return table with
            {
                Data = table.Data.ToArray(),
                Records = table.Records.Select(record => record with { Data = record.Data.ToArray() }).ToArray()
            };
        }
        private readonly GbaThps4RiderModel.ModelInfo _model;
        private readonly ZodiacNativeData.Source _native;
        private readonly int[] _quarterWave;
        private readonly ZodiacProjection.SceneBinding[] _scenes;
        private readonly StartTable[] _starts;
        private readonly byte[] _textures;

        internal Assets(ZodiacNativeData.Source native, ZodiacProjection.SceneBinding[] scenes,
            GbaThps4RiderModel.ModelInfo model, byte[] textures)
        {
            _native = native;
            _scenes = scenes;
            _model = model;
            _textures = textures;
            _starts = native.Levels.Select(level => ReadStartTable(native.ArmImage, level)).ToArray();
            _quarterWave = Enumerable.Range(0, 1025).Select(index => I32(native.ArmImage, 0x91194 + index * 4))
                .ToArray();
        }

        public string TextureBankSha256 => Hash(_textures);
        public string ModelSha256 => Hash(_model.Data);

        public byte[] ReadModelPayload()
        {
            return _model.Data.ToArray();
        }

        public StartTable ReadStarts(int level)
        {
            return CopyStarts(_starts[(uint)level < 9 ? level : throw new ArgumentOutOfRangeException(nameof(level))]);
        }

        internal ZodiacProjection.SceneBinding Scene(int level)
        {
            return _scenes[(uint)level < 9 ? level : throw new ArgumentOutOfRangeException(nameof(level))];
        }

        public RenderResult Render(Options options, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(options);
            token.ThrowIfCancellationRequested();
            if ((uint)options.Level >= 9 || options.Level == 7)
            {
                throw new ArgumentOutOfRangeException(nameof(options),
                    "Choose a gameplay level 0..6 or 8; the shop image is an unmatched atlas");
            }

            if (options.StartMask == 0 || (uint)options.Frame >= _model.FrameCount)
            {
                throw new ArgumentOutOfRangeException(nameof(options),
                    "Start mask must be nonzero and frame must address the rider payload");
            }

            if (options is { RawPosition: not null, StartIndex: not null })
            {
                throw new ArgumentException("Explicit raw position and authored start index are mutually exclusive");
            }

            if (options is { RawPosition: not null, Heading: null })
            {
                throw new ArgumentException("An explicit raw position requires an explicit source heading byte");
            }

            var table = _starts[options.Level];
            Start? start = null;
            if (options.RawPosition == null)
            {
                start = options.StartIndex switch
                {
                    { } index when (uint)index < table.Records.Length => table.Records[index],
                    not null => throw new ArgumentOutOfRangeException(nameof(options), "Start index exceeds its source table"),
                    null => table.Records.FirstOrDefault(record => (record.Flags & options.StartMask) != 0)
                            ?? throw new InvalidDataException("No authored start matches the requested mask")
                };
            }

            var position = options.RawPosition ?? start!.RawPosition;
            var heading = options.Heading ?? start!.Heading;
            var appearance = ZodiacRiderAppearance.TryCreate(_model.Data, options.Outfit, options.Board)
                             ?? throw new NotSupportedException("Actor scene requires the verified playable rider");
            var texture = appearance.BuildPage(_textures).ToRgba();
            var orientation = HeadingMatrix(_quarterWave, heading);
            var pose = ReadPose(_model, appearance, options.Frame, orientation, token);
            var visual = ComputeVisualPosition(position, orientation, options.ActorState);
            var scene = _scenes[options.Level];
            var projected = scene.Projection.ProjectRaw(visual);
            var left = projected.ImageX - pose.RasterOrigin[0];
            var top = projected.ImageY - pose.RasterOrigin[1];
            // Native stores rectangle coordinates in signed shorts. Wrapping extreme
            // explicit positions would no longer describe a coherent exported image.
            if (left < short.MinValue || top < short.MinValue || left > short.MaxValue - 80 ||
                top > short.MaxValue - 80)
            {
                throw new NotSupportedException("Explicit actor position exceeds the signed native rectangle domain");
            }

            var gates = CreateInitializerGates();
            foreach (var pair in options.GateOverrides ?? new Dictionary<int, byte>())
            {
                if ((uint)pair.Key >= 32 || pair.Value > 1)
                {
                    throw new ArgumentException("Gate overrides require indices 0..31 and byte values 0 or 1");
                }

                gates[pair.Key] = pair.Value;
            }

            var (mask, coverage) = SelectMask(_native.Levels[options.Level].Mask, left, top,
                projected.ImageX, projected.RiderOcclusionDepth(options.ActorState), gates, token);
            var actor = RasterPreview(pose, texture, token);
            var visible = actor.ToArray();
            var covered = 0;
            for (var pixel = 0; pixel < coverage.Length; pixel++)
            {
                if (coverage[pixel] != 0)
                {
                    if (visible[pixel * 4 + 3] != 0)
                    {
                        covered++;
                    }

                    visible.AsSpan(pixel * 4, 4).Clear();
                }
            }

            var outside = pose.Faces.SelectMany(face => face.Corners)
                .Count(point => point[0] < 0 || point[0] >= 64 || point[1] < 0 || point[1] >= 64);
            return new RenderResult(new Metadata(scene.Projection.Name, options.Level, scene.Scene.Width,
                    scene.Scene.Height,
                    scene.Projection, CopyStarts(table),
                    start == null ? null : start with { Data = start.Data.ToArray() },
                    options.RawPosition == null ? "authored-start" : "explicit-raw-position",
                    options.StartMask, position, heading, options.ActorState, visual, projected, CreateInitializerGates(),
                    gates,
                    "Source constructor initializer, then literal explicit byte overrides; later paired runtime gate transitions are not simulated",
                    appearance.SelectedOutfit, appearance.SelectedBoard, pose, mask, Hash(actor), Hash(coverage),
                    Hash(visible), covered, outside),
                texture, actor, coverage, visible);
        }

        public ZodiacScene.RenderedImage RenderBackground(int level, CancellationToken token = default)
        {
            return ZodiacScene.Render(Scene(level).Scene, token: token);
        }
    }
}
