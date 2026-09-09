using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class SeqFileValidationTests(TestPaths paths)
{
    private const string ApocalypseBuild = "Apocalypse (1998-11-17, PSX - Final)";

    [Fact]
    public void Parse_RejectsEveryTruncationOfACompleteMixedEventSong()
    {
        var data = BuildSong(
        [
            0, 0xC0, 60,
            0, 0x90, 60, 100,
            0x81, 0, 60, 0,
            0, 0xB0, 7, 127,
            0, 0xE0, 0, 64,
            0, 0xA0, 60, 1,
            0, 0xD0, 1,
            0, 0xFF, 0x51, 3, 0x07, 0xA1, 0x20,
            0, 0xFF, 1, 3, 0xFF, 0x2F, 0,
            0, 0xF0, 4, 0, 0xFF, 0x2F, 0,
            0, 0xF7, 1, 0,
            0, 0xFF, 0x2F, 0
        ]);
        var original = data.ToArray();
        Assert.NotNull(SeqFile.Parse(data, cancellationToken: TestContext.Current.CancellationToken));
        for (var length = 0; length < data.Length; length++)
        {
            Assert.Null(SeqFile.Parse(data.AsSpan(0, length), cancellationToken: TestContext.Current.CancellationToken));
        }

        Assert.Equal(original, data);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Parse_AcceptsSilentEotOnlySongWithOptionalAuthoredDuplicate(bool duplicate)
    {
        var data = BuildSong(duplicate ? [0, 0xFF, 0x2F, 0, 0, 0xFF, 0x2F, 0] : [0, 0xFF, 0x2F, 0]);
        var parsed = SeqFile.Parse(data, TestContext.Current.CancellationToken);
        Assert.NotNull(parsed);
        Assert.Equal(0, parsed.TotalTicks);
        Assert.Equal(SeqEventType.EndOfTrack, Assert.Single(parsed.Events).Type);
    }

    [Theory]
    [InlineData("")]
    [InlineData("00903C64")]
    [InlineData("00FF")]
    [InlineData("00FF2F")]
    [InlineData("00FF2F0100")]
    [InlineData("00FF2F020000")]
    [InlineData("00FF2F0000")]
    [InlineData("00FF2F0000903C64")]
    [InlineData("00FF2F0001FF2F00")]
    [InlineData("00FF2F0000FF2F0000FF2F00")]
    public void Parse_RejectsMissingMalformedOrNonterminalEot(string eventHex)
    {
        Assert.Null(SeqFile.Parse(BuildSong(Convert.FromHexString(eventHex)), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Parse_RejectsEveryPartialOrMutatedRedundantTerminator()
    {
        var firstEnd = BuildSong([0, 0x90, 60, 100, 48, 0xFF, 0x2F, 0]);
        byte[] duplicate = [0, 0xFF, 0x2F, 0];
        Assert.NotNull(SeqFile.Parse(firstEnd, cancellationToken: TestContext.Current.CancellationToken));
        Assert.NotNull(SeqFile.Parse([.. firstEnd, .. duplicate], cancellationToken: TestContext.Current.CancellationToken));
        for (var length = 1; length < duplicate.Length; length++)
        {
            Assert.Null(SeqFile.Parse([.. firstEnd, .. duplicate.AsSpan(0, length)], cancellationToken: TestContext.Current.CancellationToken));
        }

        for (var index = 0; index < duplicate.Length; index++)
        {
            for (var replacement = 0; replacement <= byte.MaxValue; replacement++)
            {
                if (replacement == duplicate[index])
                {
                    continue;
                }

                var changed = duplicate.ToArray();
                changed[index] = (byte)replacement;
                Assert.Null(SeqFile.Parse([.. firstEnd, .. changed], cancellationToken: TestContext.Current.CancellationToken));
            }
        }
    }

    [Fact]
    public void Parse_RejectsHighBitDataForEveryChannelVoiceStatus()
    {
        for (var status = 0x80; status < 0xF0; status++)
        {
            var dataCount = (status & 0xF0) is 0xC0 or 0xD0 ? 1 : 2;
            var channelEvent = new byte[dataCount + 2];
            channelEvent[1] = (byte)status;
            Array.Fill(channelEvent, (byte)127, 2, dataCount);
            Assert.NotNull(SeqFile.Parse(BuildSong([.. channelEvent, 0, 0xFF, 0x2F, 0]), cancellationToken: TestContext.Current.CancellationToken));
            for (var index = 2; index < channelEvent.Length; index++)
            {
                for (var value = 128; value <= byte.MaxValue; value++)
                {
                    var changed = channelEvent.ToArray();
                    changed[index] = (byte)value;
                    Assert.Null(SeqFile.Parse(BuildSong([.. changed, 0, 0xFF, 0x2F, 0]), cancellationToken: TestContext.Current.CancellationToken));
                }
            }
        }

        // The second byte also remains data when the channel status is implicit.
        Assert.Null(SeqFile.Parse(BuildSong([0, 0x90, 60, 100, 0, 61, 0x80, 0, 0xFF, 0x2F, 0]), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Parse_RejectsUnsupportedSystemStatusesInsteadOfTreatingThemAsChannelEvents()
    {
        for (var status = 0xF1; status <= 0xFE; status++)
        {
            if (status == 0xF7)
            {
                continue; // Length-framed continuation remains supported.
            }

            Assert.Null(SeqFile.Parse(BuildSong([0, (byte)status, 0, 0, 0, 0xFF, 0x2F, 0]), cancellationToken: TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public void Parse_PreservesExistingRunningStatusAcrossMetadataAndSystemExclusiveEvents()
    {
        var parsed = SeqFile.Parse(BuildSong(
        [
            0, 0x90, 60, 100,
            0, 0xFF, 1, 2, 0x80, 0xFF,
            0, 61, 101,
            0, 0xF0, 2, 0x7F, 0xF7,
            0, 62, 102,
            0, 0xF7, 1, 0,
            0, 63, 103,
            0, 0xFF, 0x51, 3, 0x07, 0xA1, 0x20,
            0, 64, 104,
            0, 0xFF, 0x2F, 0
        ]), TestContext.Current.CancellationToken);
        Assert.NotNull(parsed);
        Assert.Equal(new byte[] { 60, 61, 62, 63, 64 },
            parsed.Events.Where(e => e.Type == SeqEventType.NoteOn).Select(e => e.Data));
        Assert.Single(parsed.Events, e => e.Type == SeqEventType.Tempo);
        Assert.Null(SeqFile.Parse(BuildSong([0, 60, 100, 0, 0xFF, 0x2F, 0]), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(SeqFile.Parse(BuildSong([0, 0xFF, 1, 0, 0, 60, 100, 0, 0xFF, 0x2F, 0]), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Parse_RequiresExactlyThreePositiveTempoBytes()
    {
        foreach (var length in new byte[] { 0, 1, 2, 4, 127 })
        {
            var payload = Enumerable.Repeat((byte)1, length).ToArray();
            Assert.Null(SeqFile.Parse(BuildSong([0, 0xFF, 0x51, length, .. payload, 0, 0xFF, 0x2F, 0]), cancellationToken: TestContext.Current.CancellationToken));
        }

        Assert.Null(SeqFile.Parse(BuildSong([0, 0xFF, 0x51, 3, 0, 0, 0, 0, 0xFF, 0x2F, 0]), cancellationToken: TestContext.Current.CancellationToken));
        foreach (var tempo in new[] { 1, 500_000, 0xFFFFFF })
        {
            var parsed = SeqFile.Parse(BuildSong(
                [0, 0xFF, 0x51, 3, (byte)(tempo >> 16), (byte)(tempo >> 8), (byte)tempo, 0, 0xFF, 0x2F, 0]), TestContext.Current.CancellationToken);
            Assert.NotNull(parsed);
            Assert.Equal(tempo, Assert.Single(parsed.Events, e => e.Type == SeqEventType.Tempo).Value);
        }
    }

    [Theory]
    [InlineData("808080800000FF2F00")]
    [InlineData("00FF01808080800000FF2F00")]
    [InlineData("00FF01FFFFFF7F00FF2F00")]
    [InlineData("00F0FFFFFF7F00FF2F00")]
    [InlineData("00F001")]
    [InlineData("00F701")]
    [InlineData("00FF0101")]
    public void Parse_RejectsOverlongVlqsAndTruncatedPayloads(string eventHex)
    {
        Assert.Null(SeqFile.Parse(BuildSong(Convert.FromHexString(eventHex)), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Parse_AcceptsMaximumFourByteDeltaWithoutAShortDurationLimit()
    {
        var parsed = SeqFile.Parse(BuildSong([0xFF, 0xFF, 0xFF, 0x7F, 0xFF, 0x2F, 0]), TestContext.Current.CancellationToken);
        Assert.NotNull(parsed);
        Assert.Equal(0x0FFFFFFF, parsed.TotalTicks);
        Assert.Single(parsed.Events);
    }

    [Fact]
    public void Parse_PreCanceledTokenWinsEvenForForeignOrIncompleteInput()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        byte[][] candidates = [[], "foreign"u8.ToArray(), BuildSong([0, 0xFF, 0x2F, 0])];
        foreach (var data in candidates)
        {
            Assert.Throws<OperationCanceledException>(() => SeqFile.Parse(data, cancellation.Token));
        }
    }

    [Theory]
    [InlineData("backwall.seq", 6691, 119729L, 122.452335879,
        "3414E1A18D27D7A90B35BE658A749AB7CD304C2344894771C589556DD19D84BD")]
    [InlineData("city.seq", 12948, 1049453L, 1049.453,
        "5FC5D4BB543401A4B8F773887A2E93118B104CA64557AB02DEB41DCDC4B62BEA")]
    public void Parse_ExactApocalypseWitnessKeepsAuthoredTimelineAndDuplicateEot(
        string name, int length, long ticks, double seconds, string sha256)
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "Sample builds are unavailable");
        var path = Path.Combine(paths.SampleBuildsDir!, ApocalypseBuild, "CD", name);
        Assert.SkipWhen(!File.Exists(path), "Exact Apocalypse SEQ witness is unavailable");
        var data = File.ReadAllBytes(path);
        var original = data.ToArray();
        Assert.Equal(length, data.Length);
        Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(data)));
        Assert.True(data.AsSpan().EndsWith<byte>([0, 0xFF, 0x2F, 0, 0, 0xFF, 0x2F, 0]));

        var parsed = SeqFile.Parse(data, TestContext.Current.CancellationToken);

        Assert.NotNull(parsed);
        Assert.Equal(ticks, parsed.TotalTicks);
        Assert.Equal(SeqEventType.EndOfTrack, parsed.Events[^1].Type);
        Assert.Single(parsed.Events, e => e.Type == SeqEventType.EndOfTrack);
        Assert.DoesNotContain(parsed.Events, e => e.Type == SeqEventType.Tempo);
        Assert.Equal(seconds, ticks * (parsed.InitialTempoMicroseconds / 1_000_000.0 / parsed.Resolution), 6);
        Assert.Equal(parsed.Events, SeqFile.Parse(data.AsSpan(0, data.Length - 4), TestContext.Current.CancellationToken)!.Events);
        Assert.Equal(original, data);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [CorpusFact]
    public void Parse_AllRecognizedNonGbaPhysicalSongsRetainPinnedIdentityAndTermination()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds are unavailable");
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [$"{ApocalypseBuild}/CD/backwall.seq"] = "3414E1A18D27D7A90B35BE658A749AB7CD304C2344894771C589556DD19D84BD",
            [$"{ApocalypseBuild}/CD/beast.seq"] = "DF2CCC3DE5ACAFDCC9724278530E0ADF119D28EDA32BE51371E918F31D9D8DAF",
            [$"{ApocalypseBuild}/CD/cemetary.seq"] = "A35A44E157F048770E962B212B5946BD372B5D7B136C6504BEC661749A886371",
            [$"{ApocalypseBuild}/CD/city.seq"] = "5FC5D4BB543401A4B8F773887A2E93118B104CA64557AB02DEB41DCDC4B62BEA",
            [$"{ApocalypseBuild}/CD/death.seq"] = "EA5E4533893BDCA34DA11ABCF0A9981026CF4E9B52CED6C83529E3AEE3E77678",
            [$"{ApocalypseBuild}/CD/plague.seq"] = "1000DEB1DBF6529B0191228723E68600A9BDFA956DC4937DFAC59787DF09646D",
            [$"{ApocalypseBuild}/CD/prison.seq"] = "77CC3276749CB8A3B089CC1452E025E38004EC2073E0ED7503B5FCAF79C47B71",
            [$"{ApocalypseBuild}/CD/rooftops.seq"] = "3C5357C5364DC821059E427B815EF02E2C74C25797602BA1219554B126391FE0",
            [$"{ApocalypseBuild}/CD/sewer.seq"] = "067ECBDA7D0BB4E1F6258A6A11ECB03EB082346545190539797CFB09831775FB",
            [$"{ApocalypseBuild}/CD/warboss.seq"] = "B3C5B302A821D6E04E2954532F7E01836CC7A1136FD17CBC7391B82BD7BD0C07",
            [$"{ApocalypseBuild}/CD/warfact.seq"] = "D16C272BC8E91B18E0D1E675AD8A68F467251A3FA4772714D96CAE2FAB4F7669",
            ["Tony Hawk's Pro Skater 2 (2000-11-15, DC - Final)/SKATE.SEQ"] =
                "B3C5B302A821D6E04E2954532F7E01836CC7A1136FD17CBC7391B82BD7BD0C07",
            ["Tony Hawk's Pro Skater 2X (2001-11-15, Xbox - Final)/skate.seq"] =
                "B3C5B302A821D6E04E2954532F7E01836CC7A1136FD17CBC7391B82BD7BD0C07"
        };
        var found = new HashSet<string>(StringComparer.Ordinal);
        var duplicates = 0;
        var header = new byte[15];
        foreach (var build in Directory.EnumerateDirectories(paths.SampleBuildsDir!))
        {
            if (Path.GetFileName(build).Contains("GBA", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var path in Directory.EnumerateFiles(build, "*", SearchOption.AllDirectories))
            {
                if (!Path.GetExtension(path).Equals(".seq", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                using (var source = File.OpenRead(path))
                {
                    if (source.Length < header.Length)
                    {
                        continue;
                    }

                    source.ReadExactly(header);
                }

                if (!SeqFile.IsSeq(header))
                {
                    continue;
                }

                var relative = Path.GetRelativePath(paths.SampleBuildsDir!, path).Replace('\\', '/');
                Assert.True(expected.TryGetValue(relative, out var expectedHash), $"Unpinned pQES source: {relative}");
                Assert.True(found.Add(relative));
                var data = File.ReadAllBytes(path);
                Assert.Equal(expectedHash, Convert.ToHexString(SHA256.HashData(data)));
                var parsed = SeqFile.Parse(data);
                Assert.NotNull(parsed);
                Assert.Single(parsed.Events, e => e.Type == SeqEventType.EndOfTrack);
                var hasDuplicate = data.AsSpan().EndsWith<byte>([0, 0xFF, 0x2F, 0, 0, 0xFF, 0x2F, 0]);
                Assert.Equal(!relative.EndsWith("/sewer.seq", StringComparison.Ordinal), hasDuplicate);
                if (hasDuplicate)
                {
                    duplicates++;
                }
            }
        }

        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
        Assert.Equal(12, duplicates);
    }

    private static byte[] BuildSong(byte[] events)
    {
        return
        [
            (byte)'p', (byte)'Q', (byte)'E', (byte)'S', 0, 0, 0, 1,
            0x01, 0xE0, 0x07, 0xA1, 0x20, 4, 2,
            .. events
        ];
    }
}