// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Slfx77.Multitool.Core.IO;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Qb;

internal sealed record DhjWiiCourseLight(uint StartupChecksum, uint ScriptChecksum, uint StateChecksum,
    int Pitch, int Heading, float Ambient, float SpecularPower);

/// <summary>Reads the stock Wii head-zone startup script's explicit temporary time-of-day light.</summary>
internal static class DhjWiiCourseLighting
{
    private const string PackageSuffix = ".pak.ngc";
    private const int MaximumScriptBytes = 128 * 1024;
    private const byte InlineStruct = 0x4A;
    private const byte StringIndex = 0x4B;
    private static readonly uint ScriptType = Key.HashLower(".sqb");
    private static readonly uint SpawnScript = Key.HashLower("SpawnScript");
    private static readonly uint SetTempTod = Key.HashLower("TODManager_SetTempTOD");

    internal static DhjWiiCourseLight? Read(DhjWiiZoneSection head, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(head);
        token.ThrowIfCancellationRequested();
        var package = Path.GetFileName(head.PackagePath);
        if (!package.EndsWith(PackageSuffix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The original Wii course light requires its standalone head-zone package.");
        }

        var zone = package[..^PackageSuffix.Length];
        using var input = File.OpenRead(head.PackagePath);
        return Read(input, PakArchive.GetHeaderRelativeWiiPrimaryFileList(input, token), zone, token);
    }

    internal static DhjWiiCourseLight? Read(Stream input, IReadOnlyList<ArchiveEntry> entries, string zone,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(entries);
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(zone) || !DhjWiiZoneSection.IsZone(zone))
        {
            throw new InvalidDataException("The original Wii head-zone name is invalid.");
        }

        var asset = $"worlds/worldzones/{zone}/{zone}_scripts.qb";
        var path = asset + ".ngc";
        var checksum = Key.HashLower(asset.Replace('/', '\\'));
        ArchiveEntry? script = null;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var pathMatches = entry.FullName.Replace('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase);
            if (!pathMatches && entry.PakAssetChecksum != checksum)
            {
                continue;
            }

            if (script is not null || !pathMatches || entry.PakAssetChecksum != checksum
                || entry.PakTypeHash != ScriptType || entry.InCompanion || entry.IsCompressed)
            {
                throw new InvalidDataException($"The original Wii course script '{path}' is ambiguous or invalid.");
            }

            script = entry;
        }

        return script is null
            ? null
            : Read(DhjWiiGhostAppearance.ReadMember(input, script, MaximumScriptBytes), path, zone, token);
    }

    internal static DhjWiiCourseLight? Read(byte[] bytes, string path, string zone, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!QbSectionParser.IsSectionedQb(bytes) || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(4)) != bytes.Length)
        {
            throw new InvalidDataException($"The Wii course script '{path}' is not a complete big-endian sectioned QB.");
        }

        var scripts = new Dictionary<uint, ScriptBody>();
        var tokens = QbSectionParser.ParseLiteralGlobals(new BorrowedBinaryReader(bytes, token), path,
            (key, offset, size, stored) =>
            {
                if (!scripts.TryAdd(key, new ScriptBody(checked((int)offset), size, stored)))
                {
                    throw new InvalidDataException($"Duplicate script {key:X8} in '{path}'.");
                }
            });
        var startupKey = Key.HashLower(zone + "_startup");
        if (!scripts.TryGetValue(startupKey, out var startup))
        {
            return null;
        }

        var startupBody = startup.Decode(bytes, path);
        var stateKey = ReadTempTodState(startupBody, path);
        var scriptKey = startupKey;
        if (!stateKey.HasValue && ReadSpawnScripts(startupBody) is { } calls)
        {
            foreach (var call in calls)
            {
                token.ThrowIfCancellationRequested();
                if (!scripts.TryGetValue(call, out var callback)
                    || ReadTempTodState(callback.Decode(bytes, path), path) is not { } candidate)
                {
                    continue;
                }

                if (stateKey.HasValue)
                {
                    throw new InvalidDataException($"Multiple startup TOD callbacks in '{path}'.");
                }

                stateKey = candidate;
                scriptKey = call;
            }
        }

        if (stateKey is not { } selected)
        {
            return null;
        }

        var script = new Thps3ProQb(new QbFile { FileName = path, Tokens = tokens }, token);
        if (script.Global(selected) is not { Kind: QbTokenType.StartStruct } state)
        {
            throw script.Bad($"Startup TOD state {selected:X8} is missing or invalid.");
        }

        if (state.Field("bumpLight_pitch") is not { } pitch || state.Field("bumpLight_heading") is not { } heading
            || state.Field("bumpLight_ambient") is not { } ambient
            || state.Field("bumpLight_specularPower") is not { } specularPower)
        {
            // The retail state is eligible for the bump-light selector only if all four values exist.
            return null;
        }

        if (ambient.Kind != QbTokenType.Float || ambient.Number is < 0 or > 1 || specularPower.Number < 0)
        {
            throw script.Bad("Startup TOD light has invalid ambient or specular inputs.");
        }

        return new(startupKey, scriptKey, selected, pitch.Integer, heading.Integer, ambient.Number, specularPower.Number);
    }

    private static uint? ReadTempTodState(ReadOnlySpan<byte> body, string path)
    {
        // Literal callback form: SetTempTOD { stateKey }. The bytecode command is little-endian.
        // The sole unnamed QbKey argument lives in a big-endian inline structure.
        if (body.Length != 38 || body[0] != (byte)QbTokenType.EndOfLine || body[1] != (byte)QbTokenType.Name
            || BinaryPrimitives.ReadUInt32LittleEndian(body[2..]) != SetTempTod)
        {
            return null;
        }

        if (body[6] != InlineStruct || BinaryPrimitives.ReadUInt16LittleEndian(body[7..]) != 24
            || body[9..12].IndexOfAnyExcept((byte)0) >= 0
            || BinaryPrimitives.ReadUInt32BigEndian(body[12..]) != 0x00000100
            || BinaryPrimitives.ReadUInt32BigEndian(body[16..]) != 8
            || BinaryPrimitives.ReadUInt32BigEndian(body[20..]) != 0x008D0000
            || BinaryPrimitives.ReadUInt32BigEndian(body[24..]) != 0
            || BinaryPrimitives.ReadUInt32BigEndian(body[32..]) != 0
            || body[36] != (byte)QbTokenType.EndOfLine || body[37] != (byte)QbTokenType.KeywordEndScript)
        {
            throw new InvalidDataException($"The startup SetTempTOD callback in '{path}' is not a single literal state call.");
        }

        return BinaryPrimitives.ReadUInt32BigEndian(body[28..]);
    }

    private static List<uint>? ReadSpawnScripts(ReadOnlySpan<byte> body)
    {
        var calls = new List<uint>();
        var position = 0;
        while (position < body.Length && body[position++] == (byte)QbTokenType.EndOfLine)
        {
            if (position + 1 == body.Length && body[position] == (byte)QbTokenType.KeywordEndScript)
            {
                return calls;
            }

            if (!TryReadName(body, ref position, out var command))
            {
                return null;
            }

            if (command == SpawnScript)
            {
                if (!TryReadName(body, ref position, out var callback) || position >= body.Length
                    || body[position] != (byte)QbTokenType.EndOfLine)
                {
                    return null;
                }

                calls.Add(callback);
                continue;
            }

            while (position < body.Length && body[position] != (byte)QbTokenType.EndOfLine)
            {
                position = NextLiteralArgument(body, position);
                if (position < 0)
                {
                    return null;
                }
            }
        }

        return null;
    }

    private static int NextLiteralArgument(ReadOnlySpan<byte> body, int position)
    {
        switch (body[position])
        {
            case (byte)QbTokenType.Equals:
                return position + 1;
            case (byte)QbTokenType.Name:
            case (byte)QbTokenType.Integer:
            case (byte)QbTokenType.Float:
            case StringIndex:
                return position <= body.Length - 5 ? position + 5 : -1;
            case InlineStruct when position <= body.Length - 3:
                var size = BinaryPrimitives.ReadUInt16LittleEndian(body[(position + 1)..]);
                var start = (position + 6) & ~3;
                return size >= 8 && start <= body.Length - size ? start + size : -1;
            default:
                return -1;
        }
    }

    private static bool TryReadName(ReadOnlySpan<byte> body, ref int position, out uint checksum)
    {
        if (position <= body.Length - 5 && body[position] == (byte)QbTokenType.Name)
        {
            checksum = BinaryPrimitives.ReadUInt32LittleEndian(body[(position + 1)..]);
            position += 5;
            return true;
        }

        checksum = 0;
        return false;
    }

    private readonly record struct ScriptBody(int Offset, uint Size, uint StoredSize)
    {
        internal byte[] Decode(byte[] source, string path)
        {
            if (StoredSize > Size || Size > MaximumScriptBytes)
            {
                throw new InvalidDataException($"A startup script body in '{path}' has an invalid size.");
            }

            var stored = source.AsSpan(Offset, (int)StoredSize);
            return StoredSize == Size ? stored.ToArray() : LzssDecoder.Decode(stored, (int)Size);
        }
    }
}
