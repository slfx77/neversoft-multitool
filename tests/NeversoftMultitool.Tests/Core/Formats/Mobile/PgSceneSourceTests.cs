using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class PgSceneSourceTests(TestPaths paths)
{
    [CorpusFact]
    public void All76OriginalsMatchIndependentClassProfilesBindingsAndAbsoluteResourceProvenance()
    {
        using var golden = Golden();
        var packages = 0;
        var cached = 0;
        var release = 0;
        var preload = 0;
        var revisions = new HashSet<string>();
        foreach (var row in golden.RootElement.GetProperty("variants").EnumerateArray())
        {
            var source = PgSceneSource.Read(Input(row), TestContext.Current.CancellationToken);
            Assert.Equal(row.GetProperty("package").GetString(), source.PackageSha256);
            Assert.True(source.IsKnownOriginalPackage);
            var profile = source.Profile;
            Assert.Equal(Integers(row.GetProperty("bindings")), new[]
            {
                profile.Bindings.MatrixResource,
                profile.Bindings.ImageBanksResource, profile.Bindings.ImageOffsetsResource,
                profile.Bindings.VisibilityResource
            });
            Assert.Equal(Integers(row.GetProperty("canvas")),
                new[] { profile.ViewportWidth, profile.ViewportHeight, profile.Projection });
            Assert.Equal(row.GetProperty("cached").GetBoolean(), profile.CachePointChains);
            Assert.Equal(row.GetProperty("release").GetBoolean(), profile.ReleaseUnrequestedImages);
            Assert.Equal(row.GetProperty("preload").GetBoolean(), profile.PreloadAllImages);
            var pickups = row.GetProperty("collectibles").EnumerateArray().ToArray();
            Assert.Equal(pickups.Length, profile.Bindings.Collectibles.Count);
            for (var i = 0; i < pickups.Length; i++)
            {
                var binding = profile.Bindings.Collectibles[i];
                Assert.Equal(Integers(pickups[i]), new[] { binding.Slot, binding.GlobalSlot, binding.ResourceId });
            }

            var classes = row.GetProperty("classes").EnumerateArray().ToArray();
            Assert.Equal(classes.Length, profile.Classes.Count);
            for (var i = 0; i < classes.Length; i++)
            {
                Assert.Equal(classes[i].GetProperty("entry").GetString(), profile.Classes[i].Entry);
                Assert.Equal(classes[i].GetProperty("sha256").GetString(), profile.Classes[i].Sha256);
            }

            var resources = row.GetProperty("sources").EnumerateArray().ToArray();
            Assert.Equal(resources.Length, source.Resources.Count);
            Assert.Equal(resources.Length, source.Data.Resources.Count);
            for (var i = 0; i < resources.Length; i++)
            {
                var expected = resources[i];
                var actual = source.Resources[i];
                var data = source.Data.Resources[i];
                Assert.Equal(expected.GetProperty("id").GetInt32(), actual.ResourceId);
                Assert.Equal(expected.GetProperty("archive").GetString(), actual.Archive);
                Assert.Equal(expected.GetProperty("offset").GetInt64(), actual.ArchiveOffset);
                Assert.Equal(expected.GetProperty("length").GetInt32(), actual.Length);
                Assert.Equal(expected.GetProperty("sha256").GetString(), actual.Sha256);
                Assert.Equal((actual.ResourceId, actual.Sha256, actual.Length),
                    (data.ResourceId, data.Sha256, data.Bytes.Length));
                Assert.Equal(actual.Sha256, Hash(data.Bytes));
            }

            revisions.Add(profile.RevisionSha256);
            packages++;
            if (profile.CachePointChains)
            {
                cached++;
            }

            if (profile.ReleaseUnrequestedImages)
            {
                release++;
            }

            if (profile.PreloadAllImages)
            {
                preload++;
            }
        }

        Assert.Equal((76, 62, 21, 61, 1), (packages, revisions.Count, cached, release, preload));
    }

    [CorpusFact]
    public void MissingChangedAndAdditionalOriginalClassesAreRejectedIncludingExternalFrameworkHelpers()
    {
        using var golden = Golden();
        var rows = golden.RootElement.GetProperty("variants").EnumerateArray().ToArray();
        foreach (var (prefix, target) in new[] { ("06fc", "p.class"), ("bde8", "w.class"), ("da88", "w.class") })
        {
            var row = rows.Single(r =>
                r.GetProperty("package").GetString()!.StartsWith(prefix, StringComparison.Ordinal));
            WithTemporaryDirectory(directory =>
            {
                var input = Input(row);
                var original = File.ReadAllBytes(input);
                var missing = Repack(input, directory, "missing.jar", entries => entries.Remove(target));
                Assert.Contains("class profile",
                    Assert.Throws<InvalidDataException>(() => PgSceneSource.Read(missing)).Message);
                var changed = Repack(input, directory, "changed.jar", entries => entries[target][^1] ^= 1);
                Assert.Contains("class profile",
                    Assert.Throws<InvalidDataException>(() => PgSceneSource.Read(changed)).Message);
                var extra = Repack(input, directory, "extra.jar",
                    entries => entries.Add("uninspected.class", entries[target]));
                Assert.Contains("class profile",
                    Assert.Throws<InvalidDataException>(() => PgSceneSource.Read(extra)).Message);
                Assert.Equal(original, File.ReadAllBytes(input));
            });
        }
    }

    [CorpusFact]
    public void RepackedKnownClassesKeepTypedLoadingSeparateFromOriginalIdentityAndRejectDuplicateOrMalformedBundles()
    {
        using var golden = Golden();
        var input = Input(golden.RootElement.GetProperty("variants")[0]);
        WithTemporaryDirectory(directory =>
        {
            var control = Repack(input, directory, "control.jar", entries => entries["META-INF/MANIFEST.MF"] =
            [
                .. entries["META-INF/MANIFEST.MF"], .. "\r\nX-Research-Identity: control\r\n"u8.ToArray()
            ]);
            var actual = PgSceneSource.Read(control);
            Assert.False(actual.IsKnownOriginalPackage);
            Assert.Equal((12, 82), (actual.Data.Areas.Count, actual.Resources.Count));
            const string extraBundle = "res255.raw";
            Assert.True(J2MeResourceArchive.IsResourceFileName(extraBundle));
            var duplicate = Repack(input, directory, "duplicate.jar", entries =>
            {
                var bundle = entries["res.raw"];
                Assert.True(J2MeResourceArchive.IsArchive(bundle));
                entries.Add(extraBundle, bundle);
            });
            Assert.Contains("duplicated",
                Assert.Throws<InvalidDataException>(() => PgSceneSource.Read(duplicate)).Message);
            var malformed = Repack(input, directory, "malformed.jar", entries => entries.Add(extraBundle, new byte[5]));
            Assert.Contains("Malformed source resource archive",
                Assert.Throws<InvalidDataException>(() => PgSceneSource.Read(malformed)).Message);
            var oversized = Repack(input, directory, "oversized.jar",
                entries => entries.Add(extraBundle, new byte[16 * 1024 * 1024 + 1]));
            Assert.Contains("Nested archives exceed",
                Assert.Throws<InvalidDataException>(() => PgSceneSource.Read(oversized)).Message);
        });
    }

    [Fact]
    public void PrecancelledAndOversizedInputsFailBeforeArchiveParsing()
    {
        Assert.Throws<OperationCanceledException>(() =>
            PgSceneSource.Read("absent-pg-source.jar", new CancellationToken(true)));
        WithTemporaryDirectory(directory =>
        {
            var input = Path.Combine(directory, "oversized.jar");
            using (var file = File.Create(input))
            {
                file.SetLength(16 * 1024 * 1024 + 1);
            }

            Assert.Contains("16 MiB", Assert.Throws<InvalidDataException>(() => PgSceneSource.Read(input, TestContext.Current.CancellationToken)).Message);
        });
    }

    private JsonDocument Golden()
    {
        Assert.SkipUnless(paths.HasSampleBuilds && paths.HasGoldenFiles, "Mobile corpus and golden files required.");
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "MobilePgSceneSources.json")));
    }

    private string Input(JsonElement row)
    {
        return Path.Combine(paths.SampleBuildsDir!, row.GetProperty("outputPath").GetString()!, "original.jar");
    }

    private static int[] Integers(JsonElement row)
    {
        return row.EnumerateArray().Select(value => value.GetInt32()).ToArray();
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static string Repack(string input, string directory, string name, Action<Dictionary<string, byte[]>> change)
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using (var archive = ZipFile.OpenRead(input))
        {
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName.EndsWith('/'))
                {
                    continue;
                }

                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                entries.Add(entry.FullName, buffer.ToArray());
            }
        }

        change(entries);
        var output = Path.Combine(directory, name);
        using (var archive = ZipFile.Open(output, ZipArchiveMode.Create))
        {
            foreach (var (path, bytes) in entries)
            {
                using var stream = archive.CreateEntry(path).Open();
                stream.Write(bytes);
            }
        }

        return output;
    }

    private static void WithTemporaryDirectory([JetBrains.Annotations.InstantHandle] Action<string> action)
    {
        var directory = Path.Combine(Path.GetTempPath(), "pg-source-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            action(directory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}