// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Collision;

/// <summary>Reads the section and relocation tables of console Havok collision packfiles.</summary>
internal sealed class HavokCollisionPackfile
{
    private const int SectionTableEnd = 0xD0;
    private const int NamesSection = 0;
    private const int ObjectSection = 1;
    private readonly ReadOnlyMemory<byte> _bytes;
    private readonly Section[] _sections;
    private readonly Dictionary<int, Address> _pointers = [];
    private readonly Dictionary<int, string> _classes = [];

    private readonly record struct Address(int Section, int Offset);
    private readonly record struct Section(int Start, int Local, int Global, int Virtual, int Exports, int End);

    private HavokCollisionPackfile(ReadOnlyMemory<byte> bytes, Section[] sections, bool isProvingGround, bool isXbox360)
    {
        _bytes = bytes;
        _sections = sections;
        IsProvingGround = isProvingGround;
        IsXbox360 = isXbox360;
    }

    internal bool IsProvingGround { get; }
    internal bool IsXbox360 { get; }

    internal static HavokCollisionPackfile Read(ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var data = bytes.Span;
        if (data.Length < SectionTableEnd)
        {
            throw new InvalidDataException("The Havok packfile header or section table is truncated.");
        }
        if (!HasSupportedProfile(data))
        {
            throw new NotSupportedException("This collision packfile requires a supported console Havok layout.");
        }

        var sections = new[]
        {
            ReadSection(data, 0x40, "__classnames__\0"u8),
            ReadSection(data, 0x70, "__data__\0"u8),
            ReadSection(data, 0xA0, "__types__\0"u8)
        };
        for (var i = 1; i < sections.Length; i++)
        {
            if (sections[i - 1].Start + sections[i - 1].End > sections[i].Start)
            {
                throw new InvalidDataException("The Havok packfile sections overlap.");
            }
        }

        var packfile = new HavokCollisionPackfile(bytes, sections, data.Slice(8, 4).SequenceEqual("xnkh"u8),
            isXbox360: data[0x12] == 0);
        var objects = sections[ObjectSection];
        packfile.ReadFixups(objects.Local, objects.Global, 8, false, token);
        packfile.ReadFixups(objects.Global, objects.Virtual, 12, false, token);
        packfile.ReadFixups(objects.Virtual, objects.Exports, 12, true, token);
        var expectedRoot = packfile.IsProvingGround ? "hkPhysicsData" : "hkRootLevelContainer";
        if (packfile.ReadClassName(ReadInt(data[0x24..])) != expectedRoot || packfile.ClassAt(0) != expectedRoot)
        {
            throw new NotSupportedException($"Havok collision root must be {expectedRoot}.");
        }
        return packfile;
    }

    internal static bool HasSupportedProfile(ReadOnlySpan<byte> data) =>
        data.Length >= 0x38 && ReadInt(data) == 0x57E0E057 && ReadInt(data[4..]) == 0x10C0C010 &&
        ReadInt(data[0x0C..]) == 4 && (ReadInt(data[0x10..]) is 0x04000101 or 0x04000001) &&
        ReadInt(data[0x14..]) == 3 &&
        ReadInt(data[0x18..]) == ObjectSection && ReadInt(data[0x1C..]) == 0 &&
        ReadInt(data[0x20..]) == NamesSection &&
        ((data.Slice(8, 4).SequenceEqual("pans"u8) && data[0x28..].StartsWith("Havok-4.0.0-r1\0"u8)) ||
         (data.Slice(8, 4).SequenceEqual("xnkh"u8) && data[0x28..].StartsWith("Havok-4.6.0-r1\0"u8)));

    internal ReadOnlySpan<byte> Data(int offset, int length) => SectionBytes(ObjectSection, offset, length);

    internal string? ClassAt(int offset) => _classes.GetValueOrDefault(offset);

    internal int? DataPointerAt(int offset)
    {
        if (!_pointers.TryGetValue(offset, out var pointer))
        {
            return null;
        }
        if (pointer.Section != ObjectSection)
        {
            throw new InvalidDataException("The collision pointer targets another Havok section.");
        }
        return pointer.Offset;
    }

    private static Section ReadSection(ReadOnlySpan<byte> file, int offset, ReadOnlySpan<byte> tag)
    {
        var descriptor = file.Slice(offset, 48);
        if (!descriptor.StartsWith(tag))
        {
            throw new InvalidDataException("Unexpected Havok packfile section name.");
        }
        var start = ReadInt(descriptor[20..]);
        var local = ReadInt(descriptor[24..]);
        var global = ReadInt(descriptor[28..]);
        var virtualFixups = ReadInt(descriptor[32..]);
        var exports = ReadInt(descriptor[36..]);
        var imports = ReadInt(descriptor[40..]);
        var end = ReadInt(descriptor[44..]);
        if (start < SectionTableEnd || start > file.Length || local < 0 || global < local || virtualFixups < global ||
            exports < virtualFixups || imports != exports || end != imports || end > file.Length - start)
        {
            throw new InvalidDataException("Invalid Havok section bounds or external references.");
        }
        return new Section(start, local, global, virtualFixups, exports, end);
    }

    private void ReadFixups(int start, int end, int stride, bool isVirtual, CancellationToken token)
    {
        var bytes = _bytes.Span.Slice(_sections[ObjectSection].Start + start, end - start);
        while (bytes.Length >= stride && ReadInt(bytes) != -1)
        {
            token.ThrowIfCancellationRequested();
            var origin = ReadInt(bytes);
            var targetSection = stride == 8 ? ObjectSection : ReadInt(bytes[4..]);
            var destination = ReadInt(bytes[(stride - 4)..]);
            if ((uint)targetSection >= _sections.Length || (origin & 3) != 0)
            {
                throw new InvalidDataException("Invalid Havok fixup section or field alignment.");
            }
            _ = Data(origin, sizeof(int));
            if (isVirtual)
            {
                if (targetSection != NamesSection || !_classes.TryAdd(origin, ReadClassName(destination)))
                {
                    throw new InvalidDataException("Invalid or duplicate Havok class relocation.");
                }
            }
            else
            {
                _ = SectionBytes(targetSection, destination, 1);
                if (ReadInt(Data(origin, sizeof(int))) != 0 || !_pointers.TryAdd(origin, new Address(targetSection, destination)))
                {
                    throw new InvalidDataException("Invalid or duplicate Havok pointer relocation.");
                }
            }
            bytes = bytes[stride..];
        }
        if (bytes.ContainsAnyExcept(byte.MaxValue))
        {
            throw new InvalidDataException("The Havok fixup table contains a partial record.");
        }
    }

    private string ReadClassName(int offset)
    {
        if (offset <= 0 || offset >= _sections[NamesSection].Local || SectionBytes(NamesSection, offset - 1, 1)[0] != 9)
        {
            throw new InvalidDataException("Invalid Havok class-name location.");
        }
        var remaining = Math.Min(128, _sections[NamesSection].Local - offset);
        var contents = SectionBytes(NamesSection, offset, remaining);
        var length = contents.IndexOf((byte)0);
        if (length <= 0)
        {
            throw new InvalidDataException("The Havok class name is empty or unterminated.");
        }
        return Encoding.ASCII.GetString(contents[..length]);
    }

    private ReadOnlySpan<byte> SectionBytes(int sectionIndex, int offset, int length)
    {
        var section = _sections[sectionIndex];
        if (offset < 0 || length < 0 || offset > section.Local || length > section.Local - offset)
        {
            throw new InvalidDataException("The Havok address is outside the section's object data.");
        }
        return _bytes.Span.Slice(section.Start + offset, length);
    }

    internal static int ReadInt(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt32BigEndian(data);
}
