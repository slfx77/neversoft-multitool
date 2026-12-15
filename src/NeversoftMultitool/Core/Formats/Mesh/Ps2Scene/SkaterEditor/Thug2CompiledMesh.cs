// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>Reads which triangles the vertex unit's program for an Underground 2 part draws.</summary>
/// <remarks>
///     A batch unpacks its corners once and names the output slots each one fills, three quadwords apart. Slots in rising order
///     are the strip. The top bit of a slot's name keeps it from drawing. A row of pairs after the corners copies filled slots,
///     also those of the batch before, to further ones.
/// </remarks>
internal static class Thug2CompiledMesh
{
    private const int RecordBytes = 0x50;
    private const int OffsetField = 0x0C;
    private const int SlotStep = 3;
    private const int NoDraw = 0x8000;

    // A corner with several joints keeps its weight in the bits above.
    private const int SlotMask = 0x1FF;

    private const byte UnpackPositions = 0x69;
    private const byte UnpackRows = 0x6D;

    /// <summary>An output slot that draws a triangle.</summary>
    /// <param name="Offset">Where the file names the slot.</param>
    /// <param name="Triangle">The corners of the triangle.</param>
    internal readonly record struct Slot(int Offset, Thug2CompiledSkin.Triangle Triangle);

    private sealed record Batch(int Corners, int Positions, int Rows, int Copies, int CopyRows);

    /// <summary>Finds the program of every mesh.</summary>
    /// <param name="data">The compiled model.</param>
    /// <param name="meshes">How many meshes the source model has.</param>
    internal static int[] Find(ReadOnlySpan<byte> data, int meshes)
    {
        for (var table = 0x30; meshes > 0 && table + meshes * RecordBytes < data.Length; table += 16)
        {
            var programs = new int[meshes];
            var end = table + meshes * RecordBytes;
            for (var i = 0; i < meshes; i++)
            {
                // The programs follow the table without a gap and fill the file.
                programs[i] = Word(data, table + i * RecordBytes + OffsetField);
                end = programs[i] == end ? End(data, end) : -1;
            }

            if (end == data.Length)
            {
                return programs;
            }
        }

        throw new InvalidDataException("The compiled part does not hold the meshes of its source.");
    }

    /// <summary>Lists the slots of a mesh that draw.</summary>
    internal static List<Slot> Read(ReadOnlySpan<byte> data, int program)
    {
        var drawn = new List<Slot>();
        var memory = new Dictionary<int, Thug2CompiledSkin.Corner>();
        foreach (var batch in Batches(data, program))
        {
            Read(data, batch, memory, drawn);
        }

        return drawn;
    }

    private static void Read(ReadOnlySpan<byte> data, Batch batch, Dictionary<int, Thug2CompiledSkin.Corner> memory, List<Slot> drawn)
    {
        var (count, start) = Head(data, batch);
        var names = new Dictionary<int, int>();
        for (var i = 0; i < batch.Corners; i++)
        {
            var at = batch.Positions + i * 6;
            var corner = new Thug2CompiledSkin.Corner((short)Half(data, at), (short)Half(data, at + 2), (short)Half(data, at + 4));
            // Both names can be the same slot. Then the first one decides whether it draws.
            Fill(batch.Rows + i * 8 + 6, corner, data);
            Fill(batch.Rows + i * 8 + 4, corner, data);
        }

        for (var offset = batch.Copies; offset < batch.Copies + batch.CopyRows * 8; offset += 4)
        {
            var from = Half(data, offset);
            if (from != 0 && (from & NoDraw) == 0)
            {
                var slot = Half(data, offset + 2) & ~NoDraw;
                names[slot] = offset + 2;
                memory[slot] = memory.TryGetValue(from, out var corner) ? corner : throw Broken();
            }
        }

        for (var i = 0; i < count; i++)
        {
            var slot = start + 1 + i * SlotStep;
            if (!names.Remove(slot, out var offset))
            {
                throw Broken();
            }

            if ((Half(data, offset) & NoDraw) == 0)
            {
                drawn.Add(i >= 2
                    ? new Slot(offset, new Thug2CompiledSkin.Triangle(memory[slot - 2 * SlotStep], memory[slot - SlotStep], memory[slot]))
                    : throw Broken());
            }
        }

        if (names.Count != 0)
        {
            throw Broken();
        }

        return;

        void Fill(int offset, Thug2CompiledSkin.Corner corner, ReadOnlySpan<byte> file)
        {
            var slot = start + ((Half(file, offset) - start) & SlotMask);
            names[slot] = offset;
            memory[slot] = corner;
        }
    }

    /// <summary>The pair among the copies that heads the packet: how many slots it has, and where it starts.</summary>
    private static (int Count, int Start) Head(ReadOnlySpan<byte> data, Batch batch)
    {
        for (var offset = batch.Copies; offset < batch.Copies + batch.CopyRows * 8; offset += 4)
        {
            if ((Half(data, offset) & NoDraw) != 0)
            {
                return (Half(data, offset) & ~NoDraw, Half(data, offset + 2));
            }
        }

        throw Broken();
    }

    private static List<Batch> Batches(ReadOnlySpan<byte> data, int program)
    {
        var batches = new List<Batch>();
        var end = End(data, program);
        var (corners, positions, rows) = (0, 0, 0);
        for (var at = program + 8; at < end;)
        {
            var code = Word(data, at);
            var (command, number, immediate) = ((byte)(code >> 24 & 0x7F), code >> 16 & 0xFF, code & 0xFFFF);
            at += 4;
            switch (command)
            {
                case UnpackPositions:
                    (corners, positions, rows) = (number, at, 0);
                    break;
                case UnpackRows when rows == 0 && number == corners:
                    rows = at;
                    break;
                case UnpackRows when rows != 0:
                    batches.Add(new Batch(corners, positions, rows, at, number));
                    break;
            }

            at += Size(command, number, immediate);
        }

        return batches;
    }

    /// <summary>How many bytes follow a command of the vertex unit's interface.</summary>
    private static int Size(byte command, int number, int immediate) => command switch
    {
        0x50 or 0x51 => immediate * 16,
        0x20 => 4,
        0x30 or 0x31 => 16,
        >= 0x60 => ((command >> 2 & 3) + 1) * (4 >> (command & 3)) * number + 3 & ~3,
        _ => 0
    };

    // A program is one block: its head names the quadwords that follow.
    private static int End(ReadOnlySpan<byte> data, int program) =>
        program <= data.Length - 16 && (uint)Word(data, program) >> 28 == 6
            ? program + 16 + (Word(data, program) & 0xFFFF) * 16
            : -1;

    private static int Word(ReadOnlySpan<byte> data, int offset) => offset >= 0 && offset <= data.Length - 4
        ? BinaryPrimitives.ReadInt32LittleEndian(data[offset..])
        : throw Broken();

    private static int Half(ReadOnlySpan<byte> data, int offset) => offset >= 0 && offset <= data.Length - 2
        ? BinaryPrimitives.ReadUInt16LittleEndian(data[offset..])
        : throw Broken();

    private static InvalidDataException Broken() => new("The compiled part cannot be read.");
}
