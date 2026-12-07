// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>Checks the level-table row reader on executables built byte by byte.</summary>
public sealed class PsxLevelNameTableTests
{
    private const int SpiderManStride = 0x14;
    private const int SkaterLevelStride = 0x74;

    /// <summary>Spider-Man rows are read up to the row with an empty trigger, and the first repeated trigger wins.</summary>
    [Fact]
    public void ReadsSpiderManRowsUpToTheEmptyTrigger()
    {
        var exe = new FakeExecutable();
        string[] names = ["Get to the Bank!", "Bank Approach", "Hostage Situation", "Hostage Again", "Artist test"];
        string[] triggers = ["l1a1_t", "l1a2_t", "L1A3_T", "l1a3_t", "zart_t"];
        var namePointers = names.Select(exe.Text).ToArray();
        var triggerPointers = triggers.Select(exe.Text).ToArray();
        var empty = exe.Text("");
        exe.Words(new uint[SpiderManStride / 4]);
        for (var i = 0; i < names.Length; i++)
        {
            exe.Words(namePointers[i], triggerPointers[i], 1, 0, 0x180);
        }
        exe.Words(empty, empty, 0, 0, 0);

        var rows = ThpsPsxLevelCatalog.ReadNames(exe.Build());

        Assert.Equal(Enumerable.Range(0, 5), rows.Select(row => row.Index));
        Assert.Equal(names, rows.Select(row => row.Name));
        Assert.Equal(["l1a1_g.psx", "l1a2_g.psx", "l1a3_g.psx", "l1a3_g.psx", "zart_g.psx"],
            rows.Select(row => row.GeometryFile));
        Assert.True(ThpsPsxLevelCatalog.TryMatchName(rows, "L1A3_G.PSX", out var match));
        Assert.Equal(2, match.Index);
        Assert.Equal("Hostage Situation (L1A3_G.PSX)", PsxLevelName.Title(match.Name, "L1A3_G.PSX"));
        Assert.False(ThpsPsxLevelCatalog.TryMatchName(rows, "l1a3_o.psx", out _));
        Assert.False(ThpsPsxLevelCatalog.TryMatchName(rows, "l1a3.psx", out _));
    }

    /// <summary>THPS level rows of any size are read up to the first row without a trigger.</summary>
    [Fact]
    public void ReadsSkaterLevelRowsUpToTheRowWithoutATrigger()
    {
        var exe = new FakeExecutable();
        (string Name, string City, string Trigger)[] levels =
        [
            ("Marseille", "France", "SkMar_T"), ("SkateStreet", "Ventura", "SkSS_T"),
            ("Venice Beach", "California", "SkVen_T"), ("The Hangar", "", "SkVen_T"), ("demo park", "", "")
        ];
        var pointers = levels.Select(level => (Name: exe.Text(level.Name), City: exe.Text(level.City),
            Trigger: exe.Text(level.Trigger))).ToArray();
        var vab = exe.Text("ware");
        var image = exe.Text("levna.bmp");
        var empty = exe.Text("");
        exe.Words(new uint[SkaterLevelStride / 4]);
        foreach (var (name, city, trigger) in pointers)
        {
            // Name, city, VAB, isCompetition, isLocked, trigger, three scores, image.
            var row = new uint[SkaterLevelStride / 4];
            (row[0], row[1], row[2], row[5], row[9]) = (name, city, vab, trigger, image);
            row[4] = trigger == empty ? 1u : 0u;
            exe.Words(row);
        }

        var rows = ThpsPsxLevelCatalog.ReadNames(exe.Build());

        Assert.Equal(["Marseille", "SkateStreet", "Venice Beach", "The Hangar"], rows.Select(row => row.Name));
        Assert.Equal(["skmar.psx", "skss.psx", "skven.psx", "skven.psx"], rows.Select(row => row.GeometryFile));
        Assert.True(ThpsPsxLevelCatalog.TryMatchName(rows, "SkVen.psx", out var venice));
        Assert.Equal("Venice Beach", venice.Name);
        Assert.Empty(ThpsPsxLevelCatalog.Read(exe.Build()));
    }

    /// <summary>A run that the game would not search the same way, or a second candidate table, yields no names.</summary>
    [Theory]
    [InlineData(5, true, 1u, 1, 5)]
    [InlineData(41, true, 1u, 1, 41)]
    // Fewer rows than a level table holds.
    [InlineData(3, true, 1u, 1, 0)]
    // No closing row with an empty trigger.
    [InlineData(5, false, 1u, 1, 0)]
    // A trailing word that addresses the image is not a flag.
    [InlineData(5, true, 0x80010000u, 1, 0)]
    // Two candidate tables are ambiguous.
    [InlineData(5, true, 1u, 2, 0)]
    // Longer than the 41 rows either game's search walks.
    [InlineData(42, true, 1u, 1, 0)]
    public void AcceptsOnlyOneClosedRunOfAtMostFortyOneRows(int count, bool closed, uint flag, int copies, int expected)
    {
        var exe = new FakeExecutable();
        var names = Enumerable.Range(0, count).Select(i => exe.Text($"Level {i}")).ToArray();
        var triggers = Enumerable.Range(0, count).Select(i => exe.Text($"l{i:D2}_t")).ToArray();
        var empty = exe.Text("");
        for (var copy = 0; copy < copies; copy++)
        {
            exe.Words(new uint[SpiderManStride / 4]);
            for (var i = 0; i < count; i++)
            {
                exe.Words(names[i], triggers[i], flag, 0, 0);
            }
            exe.Words(closed ? empty : 0, closed ? empty : 0, 0, 0, 0);
        }

        var rows = ThpsPsxLevelCatalog.ReadNames(exe.Build());

        Assert.Equal(expected, rows.Count);
        Assert.Equal(Enumerable.Range(0, expected).Select(i => $"l{i:D2}_g.psx"), rows.Select(row => row.GeometryFile));
    }

    /// <summary>Files that are not a PS-X EXE loaded at 0x80010000 give no names.</summary>
    [Fact]
    public void RejectsOtherHeaders()
    {
        var exe = new FakeExecutable();
        var name = exe.Text("Get to the Bank!");
        var trigger = exe.Text("l1a1_t");
        var empty = exe.Text("");
        exe.Words(new uint[SpiderManStride / 4]);
        for (var i = 0; i < 4; i++)
        {
            exe.Words(name, trigger, 1, 0, 0);
        }
        exe.Words(empty, empty, 0, 0, 0);
        var bytes = exe.Build();
        Assert.Equal(4, ThpsPsxLevelCatalog.ReadNames(bytes).Count);

        var wrongMagic = (byte[])bytes.Clone();
        wrongMagic[0] = (byte)'X';
        var wrongAddress = (byte[])bytes.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(wrongAddress.AsSpan(0x18), 0x80020000);
        var truncated = bytes.AsSpan(0, bytes.Length - 4).ToArray();
        Assert.Empty(ThpsPsxLevelCatalog.ReadNames(wrongMagic));
        Assert.Empty(ThpsPsxLevelCatalog.ReadNames(wrongAddress));
        Assert.Empty(ThpsPsxLevelCatalog.ReadNames(truncated));
    }

    /// <summary>The disc's SYSTEM.CNF names the boot executable with its device and version.</summary>
    [Theory]
    [InlineData("BOOT=cdrom:\\SLUS_008.75;1", "SLUS_008.75")]
    [InlineData("BOOT = cdrom:\\SLUS_900.86;1", "SLUS_900.86")]
    [InlineData("BOOT = cdrom:\\SPIDEY\\SPIDEY.EXE;1", "SPIDEY/SPIDEY.EXE")]
    [InlineData("BOOT2 = cdrom0:\\SLUS_203.34;1", null)]
    [InlineData("TCB = 4", null)]
    public void ReadsTheBootPath(string line, string? expected)
    {
        Assert.Equal(expected, PsxLevelNameInstall.BootPath([line, "EVENT = 10"]));
    }

    /// <summary>Builds a PS-X EXE whose image holds strings followed by pointer rows.</summary>
    private sealed class FakeExecutable
    {
        private const uint LoadAddress = 0x80010000;
        private const int ImageOffset = 0x800;
        private readonly List<byte> _bytes = [.. new byte[ImageOffset]];
        private readonly Dictionary<string, uint> _strings = new(StringComparer.Ordinal);

        /// <summary>Stores a string once, word aligned, and returns its address.</summary>
        internal uint Text(string text)
        {
            if (_strings.TryGetValue(text, out var address))
            {
                return address;
            }
            address = LoadAddress + (uint)(_bytes.Count - ImageOffset);
            _bytes.AddRange(Encoding.ASCII.GetBytes(text));
            _bytes.Add(0);
            while (_bytes.Count % 4 != 0)
            {
                _bytes.Add(0);
            }
            _strings.Add(text, address);
            return address;
        }

        /// <summary>Appends little-endian words.</summary>
        internal void Words(params uint[] words)
        {
            var bytes = new byte[words.Length * 4];
            for (var i = 0; i < words.Length; i++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), words[i]);
            }
            _bytes.AddRange(bytes);
        }

        /// <summary>Writes the header over the first 0x800 bytes.</summary>
        internal byte[] Build()
        {
            var bytes = _bytes.ToArray();
            "PS-X EXE"u8.CopyTo(bytes);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x18), LoadAddress);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x1C), (uint)(bytes.Length - ImageOffset));
            return bytes;
        }
    }
}
