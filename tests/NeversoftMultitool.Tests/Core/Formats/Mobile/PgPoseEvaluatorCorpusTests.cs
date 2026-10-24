using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class PgPoseEvaluatorCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void All76OriginalsMatchEveryIndependentJointOrderAndInterpolationDecision()
    {
        Assert.SkipUnless(paths.HasSampleBuilds && paths.HasGoldenFiles, "Mobile corpus and golden files required.");
        using var document =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "MobilePgPoseJoints.json")));
        var streams = document.RootElement.GetProperty("streams").EnumerateArray()
            .ToDictionary(row => row.GetProperty("stream").GetString()!);
        var packages = 0;
        var samples = 0;
        var undefined = 0;
        foreach (var row in document.RootElement.GetProperty("variants").EnumerateArray())
        {
            var file = PgBodyFile.Read(MobileCorpus.Package(paths.SampleBuildsDir, row.GetProperty("package").GetString()!),
                TestContext.Current.CancellationToken);
            Assert.Equal(row.GetProperty("package").GetString(), file.Data.Package);
            var stream = streams[row.GetProperty("stream").GetString()!];
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var item in stream.GetProperty("cases").EnumerateArray())
            {
                var pose = PgPoseEvaluator.Sample(file.Data, item[0].GetInt32(), item[1].GetInt32(),
                    item[2].GetBoolean(), TestContext.Current.CancellationToken);
                hash.AppendData(Canonical(pose));
                samples++;
            }

            Assert.Equal(stream.GetProperty("canonicalSha256").GetString(),
                Convert.ToHexStringLower(hash.GetHashAndReset()));
            foreach (var item in stream.GetProperty("undefined").EnumerateArray())
            {
                var error = Assert.Throws<InvalidDataException>(() => PgPoseEvaluator.Sample(file.Data,
                    item[0].GetInt32(), item[1].GetInt32(), item[2].GetBoolean(),
                    TestContext.Current.CancellationToken));
                Assert.Contains("zero denominator", error.Message);
                undefined++;
            }

            packages++;
        }

        Assert.Equal(76, packages);
        Assert.Equal(304, undefined);
        Assert.Equal(189504, samples);
    }

    internal static byte[] Canonical(PgEvaluatedPose pose)
    {
        var text = new StringBuilder();
        Row(pose.ClipId, pose.RequestedPhase, pose.Mirror ? 1 : 0, pose.Phase, pose.FirstKeyIndex, pose.NextKeyIndex,
            pose.Wrap ? 1 : 0, pose.Fraction256, pose.OrderKey, pose.OrderIndex, string.Join(',', pose.Components));
        foreach (var item in pose.PositionsQ8)
        {
            Row(item.Joint, item.X, item.Y);
        }

        foreach (var item in pose.Decisions)
        {
            Row(item.Joint, item.Selector, item.SourceAngle, item.TargetAngle,
                item.SourceRadius256, item.TargetRadius256, item.Fraction256, item.OffsetXQ8, item.OffsetYQ8);
        }

        return Encoding.ASCII.GetBytes(text.ToString());

        void Row(params object[] values)
        {
            text.AppendJoin('|',
                values.Select(value =>
                    value is IFormattable f ? f.ToString(null, CultureInfo.InvariantCulture) : value.ToString()));
            text.Append('\n');
        }
    }
}