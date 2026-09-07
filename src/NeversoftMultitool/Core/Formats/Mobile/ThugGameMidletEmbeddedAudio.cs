using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>
/// Reconstructs audited constant byte-array initializers without executing
/// Java. Complete class SHA gates keep absolute Code offsets unambiguous;
/// unknown builds are explicitly unsupported, never heuristically scanned.
/// </summary>
public sealed record ThugGameMidletEmbeddedAudio(string SourceSha256, string Profile,
    IReadOnlyList<ThugGameMidletEmbeddedTone> Tones)
{
    public const string NokiaClassSha256 = "c79f5e88c6dd6e0da3b7a6193eda852b04bab8fb65d4ba9742398b33f89de5c7";
    public const string MidiClassSha256 = "7f738020270895b410c9c208dfe42479b59f0106453e8ea55ee83441f4e81518";
    public const int MaximumClassBytes = 1024 * 1024;
    public const int MethodCodeFileOffset = 55919;

    public static ThugGameMidletEmbeddedAudio Parse(ReadOnlySpan<byte> classBytes)
    {
        if (classBytes.Length > MaximumClassBytes)
            throw new InvalidDataException("GameMIDlet embedded-audio class exceeds one MiB.");
        var hash = Convert.ToHexStringLower(SHA256.HashData(classBytes));
        if (hash == MidiClassSha256)
            return new ThugGameMidletEmbeddedAudio(hash, "GameMIDlet 1.53: loose MIDI resources; no embedded Nokia tones", []);
        if (hash != NokiaClassSha256)
            throw new NotSupportedException("Embedded GameMIDlet audio requires an audited 1.53 or 1.68.0 h.class SHA-256.");
        var entries = new (string Field, int Start, int End, int Reference, int[] Cues)[]
        {
            ("db", 335, 427, 696, [2, 6]),
            ("dc", 427, 519, 697, [7]),
            ("dd", 519, 634, 695, [0, 3, 5])
        };
        var tones = new List<ThugGameMidletEmbeddedTone>(entries.Length);
        foreach (var entry in entries)
        {
            var offset = MethodCodeFileOffset + entry.Start;
            var bytes = ReconstructArray(classBytes.Slice(offset, entry.End - entry.Start), entry.Reference);
            tones.Add(new ThugGameMidletEmbeddedTone(entry.Field, entry.Start, entry.End, offset,
                entry.Reference, entry.Cues, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes));
        }
        return new ThugGameMidletEmbeddedAudio(hash, "GameMIDlet 1.68.0: Nokia FORMAT_TONE constant arrays", tones);
    }

    internal static byte[] ReconstructArray(ReadOnlySpan<byte> initializer, int fieldReference)
    {
        var reader = new ConstantReader(initializer);
        var length = reader.Integer();
        if (length is <= 0 or > 128 || reader.Byte() != 188 || reader.Byte() != 8)
            throw Invalid(); // newarray T_BYTE
        var bytes = new byte[length];
        for (var index = 0; index < length; index++)
        {
            if (reader.Byte() != 89 || reader.Integer() != index) throw Invalid(); // dup; array index
            var value = reader.Integer();
            if (value is < -128 or > 127 || reader.Byte() != 84) throw Invalid(); // bastore
            bytes[index] = unchecked((byte)value);
        }
        if (reader.Byte() != 179 || reader.U16() != fieldReference || !reader.IsEnd) throw Invalid();
        return bytes;
    }

    private static InvalidDataException Invalid() => new("GameMIDlet tone initializer is not an exact bounded constant byte-array assignment.");

    private ref struct ConstantReader(ReadOnlySpan<byte> bytes)
    {
        private readonly ReadOnlySpan<byte> _bytes = bytes;
        private int _position;
        public bool IsEnd => _position == _bytes.Length;
        public byte Byte() => _position < _bytes.Length ? _bytes[_position++] : throw Invalid();
        public ushort U16()
        {
            if (_bytes.Length - _position < 2) throw Invalid();
            var value = BinaryPrimitives.ReadUInt16BigEndian(_bytes[_position..]);
            _position += 2;
            return value;
        }
        public int Integer()
        {
            var opcode = Byte();
            return opcode switch
            {
                >= 2 and <= 8 => opcode - 3,
                16 => unchecked((sbyte)Byte()),
                17 => unchecked((short)U16()),
                _ => throw Invalid()
            };
        }
    }
}

public sealed record ThugGameMidletEmbeddedTone(string Field, int BytecodeOffset, int BytecodeEndExclusive,
    int ClassFileOffset, int FieldReference, IReadOnlyList<int> CueIds, string Sha256,
    [property: JsonIgnore] byte[] Bytes)
{
    public string FileName => $"embedded_{Field}.ott";
    public int Length => Bytes.Length;
    public string Method => "<clinit>()V";
    public int MethodCodeFileOffset => ThugGameMidletEmbeddedAudio.MethodCodeFileOffset;
}
