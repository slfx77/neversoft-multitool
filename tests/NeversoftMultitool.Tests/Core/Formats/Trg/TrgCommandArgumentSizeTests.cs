using System.Text;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Tests.Core.Formats.Trg;

/// <summary>
///     Pins the argument sizes of TRG commands to what the engines' command
///     interpreters consume, with hand-made command lists. Each list follows the
///     command under test with SendKill (0x0B, no arguments) words, so a size that
///     is too small shows up as extra SendKill commands and one that is too large
///     as missing ones.
/// </summary>
public sealed class TrgCommandArgumentSizeTests(TestPaths paths)
{
    private const string SpiderManFinalBuild = "Spider-Man (2000-9-1, PSX - Final)";
    private const int SendKill = 0x0B;
    private const int SendPulse = 0x03;
    private const int FillerWords = 8;

    private static readonly TrgBox FirstBox = new(-1200, 0, 300, -800, 512, 900);
    private static readonly TrgBox SecondBox = new(4096, -64, 70_000, 5000, 64, 71_000);

    [Theory]
    [InlineData(0x8A, 1)]
    [InlineData(0x9A, 1)]
    [InlineData(0xB1, 1)]
    [InlineData(0xB9, 1)]
    [InlineData(0xBA, 1)]
    [InlineData(0xBB, 1)]
    [InlineData(0xCE, 1)]
    [InlineData(0xCF, 1)]
    [InlineData(0xD3, 1)]
    [InlineData(0xD5, 1)]
    [InlineData(0xBC, 2)]
    [InlineData(0xD2, 2)]
    [InlineData(0xD4, 2)]
    [InlineData(0xDD, 2)]
    [InlineData(0x12F, 2)]
    [InlineData(0xB6, 3)]
    [InlineData(0xB7, 3)]
    [InlineData(0xB8, 3)]
    [InlineData(0xD6, 5)]
    [InlineData(0xD0, 8)]
    [InlineData(0xD7, 0)]
    [InlineData(0xD8, 0)]
    public void ParseCommandList_FixedWordCommand_ConsumesEngineWordCount(int opcode, int words)
    {
        var bytes = new CommandBytes().Words(opcode).Words(Enumerable.Repeat(SendKill, FillerWords).ToArray())
            .Words(0xFFFF).ToArray();

        foreach (var isSpiderMan in new bool?[] { true, false, null })
        {
            var commands = Parse(bytes, isSpiderMan);

            Assert.Equal(opcode, commands[0].Opcode);
            Assert.Equal(Enumerable.Repeat<object>((ushort)SendKill, words), commands[0].Args ?? []);
            Assert.Equal(1 + FillerWords - words, commands.Count);
            Assert.All(commands.Skip(1), static command => Assert.Equal(SendKill, command.Opcode));
        }
    }

    [Theory]
    [InlineData(0x8B, 3, 2, 2)]
    [InlineData(0x96, 0, 1, 1)]
    [InlineData(0xCD, 0, 1, 0)]
    [InlineData(0x12D, 0, 1, 0)]
    [InlineData(0x12E, 1, 0, 1)]
    public void ParseCommandList_FamilySpecificCommand_ConsumesThatFamilysWordCount(
        int opcode,
        int spiderManWords,
        int thpsWords,
        int undialectedWords)
    {
        var bytes = new CommandBytes().Words(opcode, SendKill, SendKill, SendKill, 0xFFFF).ToArray();

        AssertWords(Parse(bytes, true), spiderManWords);
        AssertWords(Parse(bytes, false), thpsWords);
        AssertWords(Parse(bytes, null), undialectedWords);

        void AssertWords(List<TrgCommand> commands, int words)
        {
            Assert.Equal(opcode, commands[0].Opcode);
            Assert.Equal(words, commands[0].Args?.Count ?? 0);
            Assert.Equal(1 + 3 - words, commands.Count);
        }
    }

    [Fact]
    public void ParseCommandList_KillEverythingInBox_ReadsAlignedBoxesUntilEndMarker()
    {
        var bytes = new CommandBytes().Words(0x85).PadTo4().Box(FirstBox).Box(SecondBox)
            .Words(0x00FF, SendPulse, 0xFFFF).ToArray();

        foreach (var isSpiderMan in new bool?[] { true, false, null })
        {
            var commands = Parse(bytes, isSpiderMan);

            Assert.Equal([0x85, SendPulse], commands.Select(static command => command.Opcode));
            Assert.Equal(-1200 / 4096.0, Assert.IsType<double>(commands[0].Args![0]));
            Assert.True(TrgBox.TryReadKillEverythingInBox(commands[0], out var boxes));
            Assert.Equal([FirstBox, SecondBox], boxes);
        }
    }

    [Fact]
    public void ParseCommandList_KillEverythingInBox_BoxCutByListEndIsNotRead()
    {
        var bytes = new CommandBytes().Words(0x85).PadTo4().Box(FirstBox).ToArray();

        var command = Assert.Single(Parse(bytes, true, 20));

        Assert.Null(command.Args);
        Assert.True(TrgBox.TryReadKillEverythingInBox(command, out var boxes));
        Assert.Empty(boxes);
    }

    [Fact]
    public void ParseCommandList_SpiderManVisibilityInBox_ReadsVisibleInAndBoxes()
    {
        var bytes = new CommandBytes().Words(0x8D, 1, 1).PadTo4().Box(FirstBox)
            .Words(0x00FF, SendPulse, 0xFFFF).ToArray();

        var commands = Parse(bytes, true);

        Assert.Equal([0x8D, SendPulse], commands.Select(static command => command.Opcode));
        Assert.True(TrgVisibilityInBox.TryRead(commands[0], out var visibility));
        Assert.Equal((ushort)1, visibility.Visible);
        Assert.Equal((ushort)1, visibility.In);
        Assert.Equal([FirstBox], visibility.Boxes);
    }

    [Fact]
    public void ParseCommandList_ThpsVisibilityInBoxWithInFlag_ReadsBothFlags()
    {
        var bytes = new CommandBytes().Words(0x8D, 0, 1).PadTo4().Box(FirstBox)
            .Words(0x00FF, SendPulse, 0xFFFF).ToArray();

        foreach (var isSpiderMan in new bool?[] { false, null })
        {
            var commands = Parse(bytes, isSpiderMan);

            Assert.Equal([0x8D, SendPulse], commands.Select(static command => command.Opcode));
            Assert.True(TrgVisibilityInBox.TryRead(commands[0], out var visibility));
            Assert.Equal((ushort)0, visibility.Visible);
            Assert.Equal((ushort)1, visibility.In);
            Assert.Equal([FirstBox], visibility.Boxes);
        }
    }

    [Fact]
    public void ParseCommandList_OneFlagVisibilityInBox_ReadsVisibleThenBoxes()
    {
        // Apocalypse and the THPS1 1999-1-4 prototype read only the visible flag:
        // the box loop starts at the next halfword, here already 4-aligned.
        var box = new TrgBox(0x12345, -20, 30, 0x12400, 40, 60);
        var bytes = new CommandBytes().Words(0x8D, 1).Box(box).Words(0x00FF, SendPulse, 0xFFFF).ToArray();

        foreach (var isSpiderMan in new bool?[] { false, null })
        {
            var commands = Parse(bytes, isSpiderMan);

            Assert.Equal([0x8D, SendPulse], commands.Select(static command => command.Opcode));
            Assert.True(TrgVisibilityInBox.TryRead(commands[0], out var visibility));
            Assert.Equal((ushort)1, visibility.Visible);
            Assert.Null(visibility.In);
            Assert.Equal([box], visibility.Boxes);
        }
    }

    [Theory]
    [InlineData(0xC0)]
    [InlineData(0xD1)]
    public void ParseCommandList_SpiderManVisibilityVariants_ReadTwoFlagsAndBoxLoop(int opcode)
    {
        var bytes = new CommandBytes().Words(opcode, 0, 1, 0x00FF, SendPulse, 0xFFFF).ToArray();

        foreach (var isSpiderMan in new bool?[] { true, false, null })
        {
            var commands = Parse(bytes, isSpiderMan);

            Assert.Equal([opcode, SendPulse], commands.Select(static command => command.Opcode));
            Assert.True(TrgVisibilityInBox.TryRead(commands[0], out var visibility));
            Assert.Equal((ushort)0, visibility.Visible);
            Assert.Equal((ushort)1, visibility.In);
            Assert.Empty(visibility.Boxes);
        }
    }

    [Fact]
    public void TryRead_OtherOpcodes_AreRejected()
    {
        var kill = new TrgCommand { Opcode = 0x85, Args = [(ushort)1] };
        var visibility = new TrgCommand { Opcode = 0x8D, Args = [(ushort)1, 1.5] };

        Assert.False(TrgVisibilityInBox.TryRead(kill, out _));
        Assert.False(TrgBox.TryReadKillEverythingInBox(visibility, out _));
        Assert.False(TrgVisibilityInBox.TryRead(visibility, out _));
    }

    [Fact]
    public void ParseCommandList_TextMessage_ReadsStringAndThreeWords()
    {
        var bytes = new CommandBytes().Words(0xC6).Text("Hi").Words(1, 2, 3, SendKill, 0xFFFF).ToArray();

        var commands = Parse(bytes, true);

        Assert.Equal([0xC6, SendKill], commands.Select(static command => command.Opcode));
        Assert.Equal(["Hi", (ushort)1, (ushort)2, (ushort)3], commands[0].Args);
    }

    [Fact]
    public void ParseCommandList_Opcode77_ReadsOneString()
    {
        var bytes = new CommandBytes().Words(0x77).Text("ab").Words(SendKill, 0xFFFF).ToArray();

        var commands = Parse(bytes, false);

        Assert.Equal([0x77, SendKill], commands.Select(static command => command.Opcode));
        Assert.Equal(["ab"], commands[0].Args);
    }

    [Fact]
    public void ParseCommandList_CutSceneScript_ReadsRunsUntilZeroThenEndMarker()
    {
        var bytes = new CommandBytes().Words(0xC7, 5, 3, 0, 7, 0, 0x00FF, SendKill, 0xFFFF).ToArray();

        var commands = Parse(bytes, true);

        Assert.Equal([0xC7, SendKill], commands.Select(static command => command.Opcode));
        Assert.Equal([(ushort)5, (ushort)3, (ushort)0, (ushort)7], commands[0].Args);
    }

    [Theory]
    [InlineData(0xC1)]
    [InlineData(0xC2)]
    public void ParseCommandList_ValueAndChecksumList_ReadsCountedAlignedChecksums(int opcode)
    {
        var bytes = new CommandBytes().Words(opcode, 0xFFFE, 2).PadTo4().UInt32(0x11223344, 0xAABBCCDD)
            .Words(SendKill, 0xFFFF).ToArray();

        var commands = Parse(bytes, true);

        Assert.Equal([opcode, SendKill], commands.Select(static command => command.Opcode));
        Assert.Equal([(short)-2, (ushort)2, "0x11223344", "0xAABBCCDD"], commands[0].Args);
    }

    [Fact]
    public void Parse_SpiderManL1a1Restart_ReadsSkyFogAndColourCommands()
    {
        var path = paths.FindSampleFile(SpiderManFinalBuild, "l1a1_t.trg");
        Assert.SkipWhen(path is null, $"{SpiderManFinalBuild}/CD/l1a1_t.trg is not available.");
        Assert.Equal(12_884, new FileInfo(path).Length);

        var trg = TrgFile.Parse(path);
        var restart = Assert.Single(trg.Nodes, static node => node is { Index: 14, Type: "RESTART" });
        Assert.Equal("Re_Restart01", restart.Name);
        var commands = restart.Commands!;

        // 0xD5 takes one word. Read without it, its argument 0x7D surfaced as a
        // phantom command ahead of the sky commands.
        Assert.Equal(
            [0xD5, 0xAB, 0xAB, 0x68, 0xCA, 0xC8, 0x8D, 0x12E, SendPulse],
            commands.Select(static command => command.Opcode));
        Assert.Equal([(ushort)125], commands[0].Args);
        Assert.Equal(["0xDE834642", (ushort)0, (ushort)90, (ushort)0], commands[1].Args);
        Assert.Equal(["0x160FC566", (ushort)0, (ushort)90, (ushort)0], commands[2].Args);
        Assert.Equal([(ushort)10, (ushort)8000, (ushort)4096], commands[3].Args);
        Assert.Equal([(ushort)255, (ushort)64924], commands[4].Args);
        Assert.Equal([(ushort)767, (ushort)65535], commands[5].Args);
        Assert.True(TrgVisibilityInBox.TryRead(commands[6], out var visibility));
        Assert.Equal((ushort)0, visibility.Visible);
        Assert.Equal((ushort)1, visibility.In);
        Assert.Empty(visibility.Boxes);
        Assert.Equal([(ushort)224], commands[7].Args);
        Assert.Null(commands[8].Args);
    }

    private static List<TrgCommand> Parse(byte[] bytes, bool? isSpiderMan, int? maxBytes = null)
    {
        using var stream = new MemoryStream(bytes, false);
        using var reader = new EndianBinaryReader(stream, false);
        var length = maxBytes ?? bytes.Length;
        return isSpiderMan is { } spiderMan
            ? TrgCommandList.ParseCommandList(reader, length, spiderMan)
            : TrgCommandList.ParseCommandList(reader, length);
    }

    /// <summary>Little-endian command-list bytes, laid out from stream position 0.</summary>
    private sealed class CommandBytes
    {
        private readonly List<byte> _bytes = [];

        public CommandBytes Words(params int[] values)
        {
            foreach (var value in values)
            {
                _bytes.Add(unchecked((byte)value));
                _bytes.Add(unchecked((byte)(value >> 8)));
            }

            return this;
        }

        public CommandBytes UInt32(params uint[] values)
        {
            foreach (var value in values)
            {
                Int32(unchecked((int)value));
            }

            return this;
        }

        public CommandBytes Box(TrgBox box)
        {
            foreach (var bound in new[] { box.MinX, box.MinY, box.MinZ, box.MaxX, box.MaxY, box.MaxZ })
            {
                Int32(bound);
            }

            return this;
        }

        public CommandBytes PadTo4()
        {
            while (_bytes.Count % 4 != 0)
            {
                _bytes.Add(0);
            }

            return this;
        }

        public CommandBytes Text(string value)
        {
            _bytes.AddRange(Encoding.ASCII.GetBytes(value));
            _bytes.Add(0);
            if (_bytes.Count % 2 != 0)
            {
                _bytes.Add(0);
            }

            return this;
        }

        public byte[] ToArray()
        {
            return [.. _bytes];
        }

        private void Int32(int value)
        {
            for (var shift = 0; shift < 32; shift += 8)
            {
                _bytes.Add(unchecked((byte)(value >> shift)));
            }
        }
    }
}
