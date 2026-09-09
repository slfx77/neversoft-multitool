using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Exact-source Zodiac pedestrian sprites, authored 2D clips and placement records.</summary>
public sealed class ZodiacPedestrianBank
{
    public const string SupportedBankSha256 = "4e90aa6733d9710af9dfb4b1220400bd6e88a6d1e5536dbced607c53fd33660f";
    public const int PaletteOffset = 0x92198;
    public const int MaximumSamples = 4096;
    public const int MaximumUpdate = 65536;

    public const string RasterPolicy =
        "Explicit origin zero and XY flip flags; unscaled native indexed tiles with authored bounds and reverse component painting. Native RGB555-to-RGB565 conversion followed by channel bit replication; no gameplay state inferred.";

    public const string NativeTimingPolicy =
        "Separate native 2D signed-step 8.8 cursor per explicit update; one endpoint adjustment discards fractional overshoot. No inferred FPS or simultaneous scene spawning.";

    private readonly byte[] _arm;
    private readonly byte[] _bank;
    private readonly Config[] _configs;
    private readonly Frame[] _frames;
    private readonly PaletteColor[] _palette;
    private readonly FrameTable[] _tables;

    private ZodiacPedestrianBank(byte[] arm, byte[] bank, int resourceOffset, int resourceSize, CancellationToken token)
    {
        _arm = arm;
        _bank = bank;
        ArmResourceOffset = resourceOffset;
        ArmResourceSize = resourceSize;
        var tableRows = new List<(int Loader, int Literal, int Table, int[] Offsets)>();
        for (var loader = 0x62368; loader < 0x62C20; loader += 0x48)
        {
            token.ThrowIfCancellationRequested();
            var count = (int)(U32(arm, loader) & 255);
            if ((U32(arm, loader) & 0xFFFFFF00) != 0xE3A06000 || count == 0)
            {
                throw new InvalidDataException("Unverified pedestrian frame relocation loop");
            }

            var load = loader + 16;
            if ((U32(arm, load) & 0xFFFFF000) != 0xE59F0000)
            {
                throw new InvalidDataException("Unverified pedestrian table literal");
            }

            var literal = load + 8 + (int)(U32(arm, load) & 4095);
            var table = ReadOffset(arm, U32(arm, literal), count * 4);
            var offsets = Enumerable.Range(0, count).Select(index => ReadOffset(bank, U32(arm, table + index * 4), 8))
                .ToArray();
            tableRows.Add((loader, literal, table, offsets));
        }

        var starts = tableRows.SelectMany(table => table.Offsets).Distinct().Order().ToArray();
        if (tableRows.Count != 31 || starts.Length != 583 || starts[0] != 0 ||
            tableRows.Sum(table => table.Offsets.Length) != 934)
        {
            throw new InvalidDataException("Unexpected pedestrian source census");
        }

        _frames = starts.Select((start, index) => ParseFrame(bank, index, start,
            index + 1 < starts.Length ? starts[index + 1] : bank.Length)).ToArray();
        var byOffset = _frames.ToDictionary(frame => frame.Source.Offset, frame => frame.Index);
        _tables = tableRows.Select((table, index) => new FrameTable(index, new SourceBytes(arm, table.Loader, 0x48),
            table.Literal,
            new SourceBytes(arm, table.Table, table.Offsets.Length * 4), ReadOnly(table.Offsets),
            ReadOnly(table.Offsets.Select(offset => byOffset[offset]).ToArray()))).ToArray();
        var literals = Enumerable.Range(0, 31)
            .ToDictionary(index => (int)U32(arm, 0x62258 + index * 4), index => 0x62258 + index * 4);
        if (!literals.Keys.Order().SequenceEqual(Enumerable.Range(0, 31).Select(index => 0x9B8F4 + index * 24)))
        {
            throw new InvalidDataException("Unexpected pedestrian configuration directory");
        }

        var poolStarts = literals.Keys.SelectMany(offset => new[] { (int)U32(arm, offset), (int)U32(arm, offset + 4) })
            .Distinct().Order().ToArray();
        _configs = new Config[31];
        for (var index = 0; index < _configs.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var offset = 0x9B8F4 + index * 24;
            var frameTable = _tables.Single(table => table.Source.Offset == U32(arm, offset));
            var clipsAt = ReadOffset(arm, U32(arm, offset + 4), 12);
            var end = poolStarts.First(start => start > clipsAt);
            var paletteIndex = (int)U32(arm, offset + 8);
            if ((end - clipsAt) % 12 != 0 || paletteIndex is < 5 or > 9)
            {
                throw new InvalidDataException("Unexpected pedestrian clip table or palette");
            }

            var clips = new List<Clip>();
            for (var at = clipsAt; at < end; at += 12)
            {
                var step = I16(arm, at);
                var first = I16(arm, at + 2);
                var count = I16(arm, at + 4);
                var restart = I16(arm, at + 6);
                var flags = U32(arm, at + 8);
                if (first < 0 || count <= 0 || first + count > frameTable.FrameOffsets.Count || restart < 0 ||
                    restart >= count
                    || step <= 0 || step >= 256 || (flags & ~0x30000000U) != 0)
                {
                    throw new InvalidDataException("Unbounded pedestrian clip interval");
                }

                clips.Add(new Clip(clips.Count, new SourceBytes(arm, at, 12), step, first, count, restart, flags));
            }

            _configs[index] = new Config(index, new SourceBytes(arm, offset, 24), literals[offset], frameTable.Index,
                frameTable.Source.Offset, clipsAt, paletteIndex, clips.AsReadOnly());
        }

        if (_configs.Sum(config => config.Clips.Count) != 236)
        {
            throw new InvalidDataException("Unexpected pedestrian clip count");
        }

        _palette = Enumerable.Range(0, 160).Select(index => ConvertColor(U16(arm, PaletteOffset + index * 2))).ToArray();
        PaletteSource = new SourceBytes(arm, PaletteOffset, 320);
        Configs = ReadOnly(_configs);
        FrameTables = ReadOnly(_tables);
        Frames = ReadOnly(_frames);
        Palette = ReadOnly(_palette);
        Placements = ReadPlacements(token);
    }

    public string ArmSha256 => ZodiacNativeData.SupportedArmSha256;
    public string BankSha256 => SupportedBankSha256;
    public int ArmResourceOffset { get; }
    public int ArmResourceSize { get; }
    public int BankSize => _bank.Length;
    public IReadOnlyList<Config> Configs { get; }
    public IReadOnlyList<FrameTable> FrameTables { get; }
    public IReadOnlyList<Frame> Frames { get; }
    public IReadOnlyList<PaletteColor> Palette { get; }
    public SourceBytes PaletteSource { get; }
    public IReadOnlyList<LevelPlacements> Placements { get; }

    public byte[] ReadBankBytes()
    {
        return _bank.ToArray();
    }

    public static ZodiacPedestrianBank Load(byte[] prc, byte[] decodedBank, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(prc);
        ArgumentNullException.ThrowIfNull(decodedBank);
        token.ThrowIfCancellationRequested();
        if (prc.Length > 16 * 1024 * 1024 || decodedBank.Length != 347456)
        {
            throw new InvalidDataException("Zodiac pedestrian carrier exceeds its verified size");
        }

        var prcCopy = prc.ToArray();
        var bankCopy = decodedBank.ToArray();
        var (arm, offset, size) = ZodiacNativeData.ReadArmResource(prcCopy, token);
        if (Hash(arm) != ZodiacNativeData.SupportedArmSha256 || Hash(bankCopy) != SupportedBankSha256)
        {
            throw new NotSupportedException("Unverified Zodiac pedestrian native or bank revision");
        }

        return new ZodiacPedestrianBank(arm, bankCopy, offset, size, token);
    }

    public RenderedFrame Render(int configIndex, int frameReferenceIndex, uint drawFlags = 0,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var config = GetConfig(configIndex);
        var table = _tables[config.FrameTableIndex];
        if ((uint)frameReferenceIndex >= table.PhysicalFrames.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(frameReferenceIndex));
        }

        if ((drawFlags & ~0x30000000U) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(drawFlags),
                "Only explicit XY flip flags 0x30000000 are supported");
        }

        var frame = _frames[table.PhysicalFrames[frameReferenceIndex]];
        var flipX = (drawFlags & 0x10000000) != 0;
        var flipY = (drawFlags & 0x20000000) != 0;
        var draws = new List<TileDraw>(frame.TileCount);
        foreach (var component in frame.Components)
        {
            var sx = component.Attribute1 & 511;
            var sy = component.Attribute0 & 255;
            var x = (flipX ? frame.WidthTiles * 8 - sx : sx) & 511;
            var y = (flipY ? frame.HeightTiles * 8 - sy : sy) & 255;
            if (x >= 376)
            {
                x -= 512;
            }

            if (y >= 208)
            {
                y -= 256;
            }

            for (var row = 0; row < component.TileHeight; row++)
            {
                for (var column = 0; column < component.TileWidth; column++)
                {
                    draws.Add(new TileDraw(component.Index, row, column,
                    component.TileOffset + (row * component.TileWidth + column) * 32,
                    x + column * (flipX ? -8 : 8), y + row * (flipY ? -8 : 8), flipX, flipY));
                }
            }
        }

        var left = draws.Min(draw => draw.X);
        var top = draws.Min(draw => draw.Y);
        var width = draws.Max(draw => draw.X + 8) - left;
        var height = draws.Max(draw => draw.Y + 8) - top;
        if (width is <= 0 or > 512 || height is <= 0 or > 256)
        {
            throw new InvalidDataException("Unbounded pedestrian raster");
        }

        var rgba = new byte[checked(width * height * 4)];
        // Source queue entries are components: visit them backwards, retaining
        // forward tile row/column iteration inside each component.
        var drawEnd = draws.Count;
        for (var componentIndex = frame.Components.Count - 1; componentIndex >= 0; componentIndex--)
        {
            var drawBegin = drawEnd - frame.Components[componentIndex].TileCount;
            for (var drawIndex = drawBegin; drawIndex < drawEnd; drawIndex++)
            {
                token.ThrowIfCancellationRequested();
                var draw = draws[drawIndex];
                for (var py = 0; py < 8; py++)
                {
                    for (var px = 0; px < 8; px++)
                    {
                        var pixel = (flipY ? 7 - py : py) * 8 + (flipX ? 7 - px : px);
                        var index = (_bank[draw.SourceOffset + pixel / 2] >> (pixel % 2 * 4)) & 15;
                        if (index == 0)
                        {
                            continue;
                        }

                        var color = _palette[config.PaletteIndex * 16 + index];
                        var at = ((draw.Y + py - top) * width + draw.X + px - left) * 4;
                        rgba[at] = color.R;
                        rgba[at + 1] = color.G;
                        rgba[at + 2] = color.B;
                        rgba[at + 3] = 255;
                    }
                }
            }

            drawEnd = drawBegin;
        }

        return new RenderedFrame(configIndex, frameReferenceIndex, frame.Index, drawFlags,
            new Bounds(left, top, width, height), rgba, draws.AsReadOnly());
    }

    public Timeline SampleClip(int configIndex, int clipIndex, IReadOnlyList<int> updates, int? stepOverride = null,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(updates);
        token.ThrowIfCancellationRequested();
        var config = GetConfig(configIndex);
        if ((uint)clipIndex >= config.Clips.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(clipIndex));
        }

        var sampleCount = updates.Count;
        if (sampleCount is < 1 or > MaximumSamples)
        {
            throw new ArgumentOutOfRangeException(nameof(updates));
        }

        if (stepOverride is < short.MinValue or > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(stepOverride));
        }

        var snapshot = new List<int>(sampleCount);
        foreach (var update in updates)
        {
            token.ThrowIfCancellationRequested();
            if (snapshot.Count >= MaximumSamples)
            {
                throw new ArgumentException("Update enumeration exceeds 4096 samples", nameof(updates));
            }

            snapshot.Add(update);
        }

        if (snapshot.Count == 0)
        {
            throw new ArgumentException("Update enumeration must not be empty", nameof(updates));
        }

        var requested = snapshot.ToArray();
        for (var i = 0; i < requested.Length; i++)
        {
            if ((uint)requested[i] > MaximumUpdate || (i > 0 && requested[i] < requested[i - 1]))
            {
                throw new ArgumentException("Updates must be nondecreasing and within 0..65536", nameof(updates));
            }
        }

        var clip = config.Clips[clipIndex];
        var table = _tables[config.FrameTableIndex];
        var state = new ClockState(0, (short)(stepOverride ?? clip.Step), false);
        var current = 0;
        var samples = new Sample[requested.Length];
        for (var i = 0; i < requested.Length; i++)
        {
            while (current < requested[i])
            {
                if ((current & 255) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }

                state = Advance(state, clip.TickCount, clip.RestartTick);
                current++;
            }

            var tick = state.Cursor >> 8;
            var reference = unchecked(clip.FirstFrameReference + tick);
            var available = (uint)reference < table.FrameOffsets.Count;
            samples[i] = new Sample(requested[i], state, tick, reference,
                available ? table.PhysicalFrames[reference] : null,
                available ? table.FrameOffsets[reference] : null, (uint)tick < clip.TickCount,
                clip.DrawFlags, available ? "selected" : "unavailable-native-frame");
        }

        return new Timeline(configIndex, clipIndex, state.Step, stepOverride.HasValue, NativeTimingPolicy, ReadOnly(samples));
    }

    internal static ClockState Advance(ClockState state, short count, short restart)
    {
        if (count == 0)
        {
            return state;
        }

        var cursor = unchecked(state.Cursor + state.Step);
        var tick = cursor >> 8;
        var crossed = tick >= count;
        if (crossed)
        {
            cursor = unchecked((tick - count + restart) << 8);
        }

        return new ClockState(cursor, state.Step, crossed);
    }

    private Config GetConfig(int index)
    {
        return (uint)index < _configs.Length ? _configs[index] : throw new ArgumentOutOfRangeException(nameof(index));
    }

    private static Frame ParseFrame(byte[] bank, int index, int start, int end)
    {
        Range(bank, start, end - start);
        var count = bank[start + 3];
        var tiles = bank[start + 2];
        if (count == 0 || tiles == 0 || end - start != 8 + count * 8 + tiles * 32)
        {
            throw new InvalidDataException("Invalid pedestrian frame extent");
        }

        var components = new List<SpriteComponent>();
        var consumed = 0;
        for (var component = 0; component < count; component++)
        {
            var at = start + 8 + component * 8;
            var width = bank[at];
            var height = bank[at + 1];
            var size = bank[at + 2];
            var order = bank[at + 3];
            var a0 = U16(bank, at + 4);
            var a1 = U16(bank, at + 6);
            var dimensions = (a0 >> 14, a1 >> 14) switch
            {
                (0, 0) => (1, 1),
                (0, 1) => (2, 2),
                (0, 2) => (4, 4),
                (0, 3) => (8, 8),
                (1, 0) => (2, 1),
                (1, 1) => (4, 1),
                (1, 2) => (4, 2),
                (1, 3) => (8, 4),
                (2, 0) => (1, 2),
                (2, 1) => (1, 4),
                (2, 2) => (2, 4),
                (2, 3) => (4, 8),
                _ => throw new InvalidDataException("Unknown pedestrian component dimensions")
            };
            if (width * height != size || (width, height) != dimensions || order != count - component - 1
                || (a0 & 0x3F00) != 0 || (a1 & 0x3000) != 0)
            {
                throw new InvalidDataException("Unsupported pedestrian component attributes or order");
            }

            var tileAt = start + 8 + count * 8 + consumed * 32;
            Range(bank, tileAt, size * 32);
            components.Add(new SpriteComponent(component, new SourceBytes(bank, at, 8), width, height, size, order, a0, a1,
                tileAt));
            consumed += size;
        }

        if (consumed != tiles)
        {
            throw new InvalidDataException("Unaccounted pedestrian tile bytes");
        }

        return new Frame(index, new SourceBytes(bank, start, end - start), bank[start], bank[start + 1], tiles, count,
            U32(bank, start + 4), components.AsReadOnly());
    }

    private ReadOnlyCollection<LevelPlacements> ReadPlacements(CancellationToken token)
    {
        string[] names = ["cal_coll", "alcatraz", "kona", "shipyard", "zoo", "london", "zone", "skatshop", "cellblock"];
        var headers = Enumerable.Range(0, 9).Select(index => ReadOffset(_arm, U32(_arm, 0xA39D0 + index * 60 + 52), 48))
            .ToArray();
        var pointers = headers
            .SelectMany(header => Enumerable.Range(0, 10).Select(index => (int)U32(_arm, header + 8 + index * 4)))
            .ToArray();
        var levels = new List<LevelPlacements>();
        for (var index = 0; index < 9; index++)
        {
            token.ThrowIfCancellationRequested();
            if (U32(_arm, 0xA39D0 + index * 60 + 48) != PaletteOffset)
            {
                throw new InvalidDataException("Unverified pedestrian level palette");
            }

            var start = ReadOffset(_arm, U32(_arm, headers[index] + 40), 36);
            var end = pointers.Where(pointer => pointer > start).DefaultIfEmpty(_arm.Length).Min();
            var at = start;
            var records = new List<Placement>();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (at > end - 36 || records.Count >= 4096)
                {
                    throw new InvalidDataException("Unbounded pedestrian placement table");
                }

                var configAt = U32(_arm, at + 32);
                if (configAt == 0)
                {
                    break;
                }

                var config = _configs.SingleOrDefault(config => config.Source.Offset == configAt)
                             ?? throw new InvalidDataException("Unknown authored pedestrian configuration");
                records.Add(new Placement(records.Count, new SourceBytes(_arm, at, 36), config.Index, _arm[at + 1],
                    U16(_arm, at + 8),
                    I16(_arm, at + 20), I16(_arm, at + 22), I16(_arm, at + 24), U32(_arm, at + 28)));
                at += 36;
            }

            levels.Add(new LevelPlacements(index, names[index], 0xA39D0 + index * 60, headers[index],
                new SourceBytes(_arm, start, at + 36 - start), new SourceBytes(_arm, at, 36), records.AsReadOnly()));
        }

        return levels.AsReadOnly();
    }

    private static PaletteColor ConvertColor(ushort raw)
    {
        var red = raw & 31;
        var green = (raw >> 5) & 31;
        var blue = (raw >> 10) & 31;
        var g6 = green << 1;
        return new PaletteColor(raw, (ushort)((red << 11) | (green << 6) | blue), (byte)((red << 3) | (red >> 2)),
            (byte)((g6 << 2) | (g6 >> 4)), (byte)((blue << 3) | (blue >> 2)));
    }

    private static ReadOnlyCollection<T> ReadOnly<T>(T[] source)
    {
        return Array.AsReadOnly(source);
    }

    private static int ReadOffset(byte[] data, uint offset, int size)
    {
        if (offset > int.MaxValue)
        {
            throw new InvalidDataException("Invalid pedestrian source offset");
        }

        Range(data, (int)offset, size);
        return (int)offset;
    }

    private static void Range(byte[] data, int offset, int size)
    {
        if (offset < 0 || size < 0 || offset > data.Length - size)
        {
            throw new InvalidDataException("Pedestrian source range exceeds its carrier");
        }
    }

    private static uint U32(byte[] data, int at)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at, 4));
    }

    private static ushort U16(byte[] data, int at)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at, 2));
    }

    private static short I16(byte[] data, int at)
    {
        return BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(at, 2));
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    /// <summary>Data returns a fresh copy; neither source carrier is exposed for mutation.</summary>
    public sealed class SourceBytes
    {
        private readonly byte[] _carrier;

        internal SourceBytes(byte[] carrier, int offset, int size)
        {
            _carrier = carrier;
            Offset = offset;
            Size = size;
            Sha256 = Hash(carrier.AsSpan(offset, size));
        }

        public int Offset { get; }
        public int Size { get; }
        public string Sha256 { get; }
        public byte[] Data => _carrier.AsSpan(Offset, Size).ToArray();
    }

    public sealed record FrameTable(
        int Index,
        SourceBytes Loader,
        int LoaderLiteralOffset,
        SourceBytes Source,
        IReadOnlyList<int> FrameOffsets,
        IReadOnlyList<int> PhysicalFrames);

    public sealed record SpriteComponent(
        int Index,
        SourceBytes Source,
        byte TileWidth,
        byte TileHeight,
        byte TileCount,
        byte StoredOrder,
        ushort Attribute0,
        ushort Attribute1,
        int TileOffset);

    public sealed record Frame(
        int Index,
        SourceBytes Source,
        byte WidthTiles,
        byte HeightTiles,
        byte TileCount,
        byte ComponentCount,
        uint OpaqueHeaderWord,
        IReadOnlyList<SpriteComponent> Components);

    public sealed record Clip(
        int Index,
        SourceBytes Source,
        short Step,
        short FirstFrameReference,
        short TickCount,
        short RestartTick,
        uint DrawFlags);

    public sealed record Config(
        int Index,
        SourceBytes Source,
        int LoaderLiteralOffset,
        int FrameTableIndex,
        int FrameTableOffset,
        int ClipTableOffset,
        int PaletteIndex,
        IReadOnlyList<Clip> Clips);

    public readonly record struct PaletteColor(ushort Rgb555, ushort Rgb565, byte R, byte G, byte B);

    public readonly record struct Bounds(int Left, int Top, int Width, int Height);

    public readonly record struct TileDraw(
        int Component,
        int Row,
        int Column,
        int SourceOffset,
        int X,
        int Y,
        bool FlipX,
        bool FlipY);

    public sealed record RenderedFrame(
        int ConfigIndex,
        int FrameReferenceIndex,
        int PhysicalFrameIndex,
        uint DrawFlags,
        Bounds Bounds,
        byte[] Rgba,
        IReadOnlyList<TileDraw> Draws);

    public readonly record struct ClockState(int Cursor, short Step, bool CrossedEnd);

    public sealed record Sample(
        int Update,
        ClockState State,
        int Tick,
        int FrameReferenceIndex,
        int? PhysicalFrameIndex,
        int? FrameOffset,
        bool WithinClip,
        uint DrawFlags,
        string Status);

    public sealed record Timeline(
        int ConfigIndex,
        int ClipIndex,
        short Step,
        bool StepOverridden,
        string TimingPolicy,
        IReadOnlyList<Sample> Samples);

    public sealed record Placement(
        int Index,
        SourceBytes Source,
        int ConfigIndex,
        byte SelectorByte1,
        ushort SelectorHalfword8,
        short StoredX,
        short StoredY,
        short StoredZ,
        uint Word28)
    {
        public int RawX => StoredX << 8;
        public int RawY => StoredY << 8;
        public int RawZ => StoredZ << 8;
    }

    public sealed record LevelPlacements(
        int Index,
        string Name,
        int ParentOffset,
        int HeaderOffset,
        SourceBytes Source,
        SourceBytes Terminator,
        IReadOnlyList<Placement> Records);
}
