using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ZodiacModelBankTests(TestPaths paths)
{
    private static readonly int[] ExpectedFrameIndices = [0, 1];

    [Fact]
    public void Parse_RawAndNestedLz77ModelsRetainSourceRangesAndDecodedPayload()
    {
        var raw = ZodiacCorpus.MinimalModel(2);
        var compressed = ZodiacCorpus.LiteralLz77(raw);
        var models = ZodiacModelBank.Parse(ZodiacCorpus.Bank(raw, compressed), TestContext.Current.CancellationToken);
        Assert.Equal(2, models.Count);
        Assert.Equal(raw, models[0].Model.Data);
        Assert.Equal(raw, models[1].Model.Data);
        Assert.False(models[0].Model.Compressed);
        Assert.True(models[1].Model.Compressed);
        Assert.Equal(8 + raw.Length, models[1].Offset);
        Assert.Equal(compressed.Length - 3, models[1].EncodedSize);
        Assert.Equal(2, models[0].Model.FrameCount);
        Assert.Equal(ExpectedFrameIndices,
            GbaThps4RiderModel.ClipFrames(models[0].Model, GbaThps4RiderModel.ReadClips(models[0].Model)[0]));
    }

    [Fact]
    public void Parse_RejectsUnorderedOffsetsTruncationAndNonzeroLzPadding()
    {
        var raw = ZodiacCorpus.MinimalModel(2);
        var valid = ZodiacCorpus.Bank(raw, ZodiacCorpus.LiteralLz77(raw));
        var unordered = valid.ToArray();
        ZodiacCorpus.Word(unordered, 4, 8);
        var unaligned = valid.ToArray();
        ZodiacCorpus.Word(unaligned, 4, 9);
        var oversized = valid.ToArray();
        ZodiacCorpus.Word(oversized, 0, uint.MaxValue);
        var padding = valid.ToArray();
        padding[^1] = 1;
        foreach (var malformed in new[] { unordered, unaligned, oversized, padding, valid[..^1], valid[..7] })
        {
            Assert.Throws<InvalidDataException>(() => ZodiacModelBank.Parse(malformed, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public void TryParsePayload_RejectsOverflowingSectionsBadStaticVerticesAndClipRanges()
    {
        var valid = ZodiacCorpus.MinimalModel();
        Assert.NotNull(GbaThps4RiderModel.TryParsePayload(valid));
        foreach (var offset in new[] { 4, 8, 12, 24, 28, 36, 40, 56, 72 })
        {
            var malformed = valid.ToArray();
            ZodiacCorpus.Word(malformed, offset, uint.MaxValue);
            Assert.Null(GbaThps4RiderModel.TryParsePayload(malformed));
        }

        var badClip = valid.ToArray();
        badClip[126] = 3;
        Assert.Null(GbaThps4RiderModel.TryParsePayload(badClip));
        Assert.Null(GbaThps4RiderModel.TryParsePayload(valid[..^1]));
        var badFace = valid.ToArray();
        badFace[76] = 3;
        Assert.Null(GbaThps4RiderModel.TryParsePayload(badFace));
    }

    [Fact]
    public void Parse_PreCancelledDoesNotStartDecoding()
    {
        Assert.Throws<OperationCanceledException>(() =>
            ZodiacModelBank.Parse([], new CancellationToken(true)));
    }

    [Fact]
    public void Corpus_AllSixModelsAreByteIdenticalToExistingGbaParser()
    {
        var entries = ZodiacModelBank.Parse(ZodiacCorpus.ReadMember(paths, "modldata.lvc"),
            TestContext.Current.CancellationToken);
        var gba = GbaThps4RiderModel.TryLocate(ZodiacCorpus.ReadGbaRom(paths));
        Assert.NotNull(gba);
        Assert.Equal(6, entries.Count);
        Assert.Equal(6, gba.Models.Count);
        string[] hashes =
        [
            "cb6f692b6515643585f983ff3ae8f178a42b8a5eb1963c6ced31e0f1589cf82b",
            "f2e6ac1bec46b12eecb96bcfd18498a35b44d15f64e7a86d8fa7e8b034596cf9",
            "955456f5b810dcc23d15fd1bca736e3ce5ae8bc6917cec096026cae94ffb3f86",
            "9f03629c9c530ac744eab97b05dca8d4da0bf424500d7625b64ce40b792ba9a3",
            "b4be25855b205aacc5dfa11a17690dfde2ba9efd90df49338edbc3c9fb599f9f",
            "edad0a3ff81f475b21557be8c245cbffb2c607251dffa14238e98da86a55e3e0"
        ];
        for (var i = 0; i < entries.Count; i++)
        {
            var actual = entries[i].Model;
            var expected = gba.Models[i];
            Assert.Equal(hashes[i], Convert.ToHexStringLower(SHA256.HashData(actual.Data)));
            Assert.Equal(expected.Data, actual.Data);
            Assert.Equal(expected.Parts, actual.Parts);
            Assert.Equal(expected.FrameCount, actual.FrameCount);
            Assert.Equal(GbaThps4RiderModel.ReadFaces(expected), GbaThps4RiderModel.ReadFaces(actual));
            Assert.Equal(GbaThps4RiderModel.ReadClips(expected), GbaThps4RiderModel.ReadClips(actual));
            foreach (var clip in GbaThps4RiderModel.ReadClips(actual))
            {
                Assert.Equal(GbaThps4RiderModel.ClipFrames(expected, clip),
                    GbaThps4RiderModel.ClipFrames(actual, clip));
            }

            foreach (var part in actual.Parts)
            {
                foreach (var frame in new[] { 0, actual.FrameCount - 1 })
                {
                    Assert.Equal(GbaThps4RiderModel.ReadPartVertices(expected, part.Index, frame),
                        GbaThps4RiderModel.ReadPartVertices(actual, part.Index, frame));
                    Assert.Equal(GbaThps4RiderModel.ReadRigidPose(expected, part.Index, frame),
                        GbaThps4RiderModel.ReadRigidPose(actual, part.Index, frame));
                }
            }
        }
    }
}