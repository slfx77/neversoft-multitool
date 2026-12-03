using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

/// <summary>Source-image retention and ownership, not native GE LOD or rendered minification parity.</summary>
public sealed class PspLevelMipTests(TestPaths paths)
{
    [Theory]
    [InlineData(4, 2, 64, 16)]
    [InlineData(4, 4, 64, 8)]
    [InlineData(4, 4, 128, 8)]
    [InlineData(5, 3, 64, 16)]
    [InlineData(5, 4, 128, 8)]
    public void Parse_RetainsEveryFixedTileMipAndExactBaseAliases(int format, int count, int width, int height)
    {
        var fixture = Create(format, count, width, height);
        var before = SHA256.HashData(fixture.Bytes);
        var parsed = PspLevelFile.Parse(fixture.Bytes);
        var texture = Assert.Single(parsed.Textures);
        Assert.Equal(count, texture.MipCount);
        Assert.Equal(count, texture.MipLevels.Count);
        Assert.Equal((width, height, format), (texture.Width, texture.Height, texture.PixelFormat));
        Assert.Same(texture.MipLevels[0].Rgba, texture.Rgba);
        Assert.Throws<NotSupportedException>(() => ((IList<PspGeMeshTextureMip>)texture.MipLevels).Clear());
        for (var level = 0; level < count; level++)
        {
            var actual = texture.MipLevels[level];
            var expected = fixture.Expected[0][level];
            Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
            Assert.Equal(expected.Pixels, actual.Rgba);
            AssertPng(expected, actual.GetPngBytes());
        }

        Assert.Equal(texture.MipLevels[0].GetPngBytes(), parsed.ResolveTexture(texture.Checksum));
        AssertPng(fixture.Expected[0][0], parsed.ResolveTexture(texture.Checksum)!);
        Assert.True(PspLevelFile.TryInspect(fixture.Bytes, out var summary, out var error), error);
        Assert.Equal(parsed.Summary, summary);
        Assert.Equal(before, SHA256.HashData(fixture.Bytes));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public void LowerMipPaletteIndex_IsValidatedByParseAndNoPixelInspect(int format)
    {
        var fixture = Create(format, 3, 64, 16, paletteEntries: 8);
        Assert.True(PspLevelFile.TryInspect(fixture.Bytes, out _, out _));
        // The base is valid. Only a logical texel in mip two references a
        // palette entry outside the source LOADCLUT extent.
        fixture.Bytes[0x40 + fixture.Pointers[0][2]] = 8;
        AssertRejected(fixture.Bytes, "palette");
    }

    [Fact]
    public void LowerMipUnusedRowPadding_IsNotMistakenForAuthoredPaletteIndices()
    {
        var fixture = Create(4, 3, 64, 16, paletteEntries: 8);
        // Mip two is 16x4 T4: only eight bytes of each 16-byte row
        // are sampled. Padding is source data, not sixteen extra texels.
        fixture.Bytes[0x40 + fixture.Pointers[0][2] + FixedTileOffset(8, 0, 16)] = 0xFF;
        Assert.True(PspLevelFile.TryInspect(fixture.Bytes, out _, out var error), error);
        var texture = Assert.Single(PspLevelFile.Parse(fixture.Bytes).Textures);
        Assert.Equal(fixture.Expected[0][2].Pixels, texture.MipLevels[2].Rgba);
    }

    [Theory]
    [InlineData("missingAddress")]
    [InlineData("tooMany")]
    [InlineData("wrongDimensions")]
    [InlineData("smallBufferWidth")]
    [InlineData("range")]
    [InlineData("extraSlot")]
    public void MalformedLowerChain_RejectsWithoutFallingBackToTheBase(string damage)
    {
        var fixture = Create(5, 3, 64, 16);
        var expected = damage switch
        {
            "missingAddress" => "omits mip 2",
            "tooMany" => "1-4 mip",
            "wrongDimensions" => "dimensions",
            "smallBufferWidth" => "buffer width",
            "range" => "mip 2",
            _ => "beyond"
        };
        switch (damage)
        {
            case "missingAddress": SetCommand(fixture, 0, 0xA2, 0xCB, 0); break;
            case "tooMany": SetCommand(fixture, 0, 0xC2, 0xC2, 0x40001); break;
            case "wrongDimensions": SetCommand(fixture, 0, 0xBA, 0xBA, 0x0205); break;
            case "smallBufferWidth": SetCommand(fixture, 0, 0xAA, 0xAA, 1); break;
            case "range": SetCommand(fixture, 0, 0xA2, 0xA2, (uint)fixture.BlobBytes - 8); break;
            case "extraSlot": SetCommand(fixture, 0, 0xC2, 0xC2, 0x10001); break;
        }

        AssertRejected(fixture.Bytes, expected);
    }

    [Fact]
    public void ShortWideMip_RejectsMissingFixedTileTailEvenWhenLogicalRowsFit()
    {
        var fixture = Create(5, 2, 128, 8);
        const int logicalLowerBytes = 64 * 4;
        // A 64-byte-wide, four-row mip reaches offset 447 in fixed GE tiles,
        // not 255. Merely checking rowBytes*height accepts this bad source.
        SetCommand(fixture, 0, 0xA1, 0xA1, (uint)(fixture.BlobBytes - logicalLowerBytes));
        AssertRejected(fixture.Bytes, "mip 1");
    }

    [Fact]
    public void SameBaseDifferentLowerImages_RemainDistinctThroughStandaloneGlbAndBlendPackage()
    {
        var fixture = Create(5, 3, 64, 16, 2);
        var parsed = PspLevelFile.Parse(fixture.Bytes);
        Assert.Equal(2, parsed.Textures.Count);
        Assert.Equal(parsed.Textures[0].Rgba, parsed.Textures[1].Rgba);
        Assert.NotEqual(parsed.Textures[0].Checksum, parsed.Textures[1].Checksum);
        Assert.False(parsed.Textures[0].MipLevels[1].Rgba!.AsSpan()
            .SequenceEqual(parsed.Textures[1].MipLevels[1].Rgba));
        using var directory = new Scratch(FindOutputRoot());
        var file = directory.Write("standalone.psp_level", fixture.Bytes);
        var document = ParseDocument(file);
        Assert.Empty(document.NativeMetadata.OfType<PspLevelCompositionMetadata>());
        Assert.Equal(2, document.TriangleCount);
        Assert.Equal(2, document.Textures.Count);
        AssertDocumentChains(document, fixture.Expected);
        AssertExports(document);
        Assert.Equal(fixture.Bytes, File.ReadAllBytes(file));
    }

    [CorpusFact]
    public void RealManifestCompositions_KeepSameLocalChecksumAndBaseSeparateForSkyAndLevel()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "PSP source ownership manifests unavailable");
        var builds = new[]
        {
            ("Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)", "levels/tr/tr.psp_level"),
            ("Tony Hawk's Project 8 (2006-10-15, PSP - Final)", "worlds/worldzones/z_dj/z_dj.psp_level"),
            ("Tony Hawk's Project 8 (2007-2-17, PSP - Rev1)", "worlds/worldzones/z_dj/z_dj.psp_level")
        };
        foreach (var (build, relative) in builds)
        {
            var datap = Path.Combine(paths.SampleBuildsDir!, build, "PSP_GAME", "USRDIR", "datap");
            var original = Path.Combine(datap, relative);
            Assert.True(PspLevelCompositionManifest.TryResolve(original, out var owner), original);
            Assert.NotNull(owner!.SkyScenePath);
            var manifestBytes = File.ReadAllBytes(owner.ManifestPath);
            var manifestHash = SHA256.HashData(manifestBytes);
            using var directory = new Scratch(FindOutputRoot());
            directory.Write(Path.Combine("datap", Path.GetRelativePath(datap, owner.ManifestPath)), manifestBytes);
            var main = Create(4, 4, 64, 8, seed: 1);
            var sky = Create(4, 4, 64, 8, seed: 2);
            var mainPath = directory.Write(Path.Combine("datap", relative), main.Bytes);
            directory.Write(Path.Combine("datap", Path.GetRelativePath(datap, owner.SkyScenePath!)), sky.Bytes);
            var document = ParseDocument(mainPath);
            Assert.Single(document.NativeMetadata.OfType<PspLevelCompositionMetadata>());
            Assert.Equal(2, document.TriangleCount);
            Assert.Equal(2, document.Textures.Count);
            foreach (var texture in document.Textures)
            {
                var isSky = texture.Name.StartsWith("sky__", StringComparison.Ordinal);
                Assert.True(isSky || texture.Name.StartsWith("level__", StringComparison.Ordinal));
                var expected = isSky ? sky.Expected[0] : main.Expected[0];
                AssertTextureChain(texture, expected);
            }

            // Both source containers use the same generated local checksum and
            // byte-identical base PNG. Only exact source ownership distinguishes
            // their independently authored lower images.
            Assert.Equal(document.Textures[0].NativeChecksum, document.Textures[1].NativeChecksum);
            Assert.Equal(document.Textures[0].PngBytes, document.Textures[1].PngBytes);
            Assert.False(document.Textures[0].NativePspMipLevels![1].Rgba!.AsSpan()
                .SequenceEqual(document.Textures[1].NativePspMipLevels![1].Rgba));
            AssertExports(document);
            Assert.Equal(manifestHash, SHA256.HashData(File.ReadAllBytes(owner.ManifestPath)));
        }
    }

    [Fact]
    public void RealProject8ShortWideImages_MatchIndependentFixedTileBaseAndLowerGoldens()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "PSP source images unavailable");
        const string build = "Tony Hawk's Project 8 (2006-10-15, PSP - Final)";
        (string Zone, int Resource, int Format, string SourceSha, (int Width, int Height)[] Shapes, string[] Hashes)[] cases =
        [
            (Zone: "z_hi", Resource: 653, Format: 4,
                SourceSha: "5DB4F7C554CCC5D521764FBD1224C66F5C30DA9F86369D2F92F7B8E6EF933EAD",
                Shapes: [(64, 4), (32, 2), (16, 1)],
                Hashes: [
                    "AF2D5F0C706B77F98868A164AD24CEA2CB8A7CD56FA3093CF567E15FD7B83CEA",
                    "C4902494D3309F8F0A9D915AED07C780961766F79A2979215B9E1943131B0C94",
                    "4F466CB6895D6F0744752AEBF335DC72BE8BC7AC180018BA302B2C0BD9A16DF5"
               ]),
            (Zone: "z_funpark", Resource: 225, Format: 5,
                SourceSha: "907F62C9C7EFECE53420FCB58A2F0AF07C90F169AF5C00BCC0F41B1C5C68DD39",
                Shapes: [(64, 8), (32, 4), (16, 2), (8, 1)],
                Hashes: [
                    "19AE22CD4D4906FB0C36220F86FA637CEE89C51C6AB48AD5126FC2CCD08A7644",
                    "C9300D694483B2E85A9E887AAB34C0070A893D05E32745E86AF379F8212B85C5",
                    "17EA75F885E5C364257E657E4375BFF7FC8673999EAD7CFF1052449FD26847B9",
                    "82BBB338C1B3E4B66AFCE2548669175FF08BE6152A1875A55B2C1242B053385A"
               ])
        ];
        foreach (var item in cases)
        {
            var path = Path.Combine(paths.SampleBuildsDir!, build, "PSP_GAME", "USRDIR", "datap",
                "worlds", "worldzones", item.Zone, item.Zone + ".psp_level");
            var bytes = File.ReadAllBytes(path);
            Assert.Equal(item.SourceSha, Convert.ToHexString(SHA256.HashData(bytes)));
            var parsed = PspLevelFile.Parse(bytes);
            var texture = parsed.Textures[item.Resource];
            Assert.Equal(item.Format, texture.PixelFormat);
            Assert.Equal(item.Hashes.Length, texture.MipLevels.Count);
            for (var level = 0; level < item.Hashes.Length; level++)
            {
                var mip = texture.MipLevels[level];
                Assert.Equal(item.Shapes[level], (mip.Width, mip.Height));
                Assert.Equal(item.Hashes[level], Convert.ToHexString(SHA256.HashData(mip.Rgba!)));
            }

            AssertPng(new ExpectedMip(texture.Width, texture.Height, texture.Rgba!),
                parsed.ResolveTexture(texture.Checksum)!);
            Assert.Equal(item.SourceSha, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
        }
    }

    [CorpusFact]
    public void Corpus_EveryPspLevelMatchesTheIndependentMipPixelManifest()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "All three PSP builds are required for the exact mip gate");
        // Frozen independent raw-byte oracle, not hashes generated by this
        // parser: TestOutput/psp-lvl-mips-20260906-f18d037b/golden-01.json.
        // Protocol is UTF8/no BOM, ordinal slash-normalized repository paths,
        // decimal integers, uppercase SHA256 and LF/tab delimiters.
        // OracleName is the directory name the manifest was recorded under. Two
        // of these builds were re-dated afterwards, and the manifest hashes the
        // path of every file, so the recorded names must be used to address the
        // frozen oracle rather than re-recording it from this parser.
        var builds = new[]
        {
            (Name: "Tony Hawk's Project 8 (2006-10-15, PSP - Final)",
                OracleName: "Tony Hawk's Project 8 (2006-10-14, PSP - Final)", Count: 294,
                Hash: "0008BC291664DDE223CCD758545244034267B3397AF3AF63B08AFCC12DA8B596"),
            (Name: "Tony Hawk's Project 8 (2007-2-17, PSP - Rev1)",
                OracleName: "Tony Hawk's Project 8 (2007-2-16, PSP - Rev1)", Count: 294,
                Hash: "EEF1D6950F16CCB7175F985ADCD112D1ABEB42B793448360A136C06891E35110"),
            (Name: "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)",
                OracleName: "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)", Count: 80,
                Hash: "053BEC92115B9EE09503A74016610746EB9AAD48AACC84E419DF04A7DB84B56E")
        };
        using var aggregate = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var fileCount = 0;
        var resources = 0;
        var mips = 0;
        long sourceBytes = 0, pixels = 0;
        foreach (var build in builds)
        {
            var root = Path.Combine(paths.SampleBuildsDir!, build.Name);
            Assert.True(Directory.Exists(root), build.Name);
            var files = Directory.EnumerateFiles(root, "*.psp_level", SearchOption.AllDirectories)
                .Select(file => (Path: file,
                    Relative: "Sample/Builds/" + build.OracleName + "/" +
                              Path.GetRelativePath(root, file).Replace('\\', '/')))
                .OrderBy(file => file.Relative, StringComparer.Ordinal).ToArray();
            Assert.Equal(build.Count, files.Length);
            using var buildHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            void Append(string text)
            {
                var encoded = Encoding.UTF8.GetBytes(text);
                aggregate.AppendData(encoded);
                buildHash.AppendData(encoded);
            }

            foreach (var file in files)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                var bytes = File.ReadAllBytes(file.Path);
                var sha = Convert.ToHexString(SHA256.HashData(bytes));
                Append(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"F\t{file.Relative}\t{bytes.Length}\t{sha}\n"));
                var parsed = PspLevelFile.Parse(bytes);
                fileCount++;
                sourceBytes += bytes.Length;
                resources += parsed.Textures.Count;
                for (var resource = 0; resource < parsed.Textures.Count; resource++)
                {
                    var texture = parsed.Textures[resource];
                    Append(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"R\t{resource}\t{texture.PixelFormat}\t{texture.MipCount}\n"));
                    for (var level = 0; level < texture.MipLevels.Count; level++)
                    {
                        var mip = texture.MipLevels[level];
                        Assert.NotNull(mip.Rgba);
                        Assert.Equal(mip.Width * mip.Height * 4, mip.Rgba.Length);
                        var rgbaSha = Convert.ToHexString(SHA256.HashData(mip.Rgba));
                        Append(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"M\t{level}\t{mip.Width}\t{mip.Height}\t{rgbaSha}\n"));
                        mips++;
                        pixels += (long)mip.Width * mip.Height;
                    }
                }

                Assert.Equal(sha, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file.Path))));
            }

            Assert.Equal(build.Hash, Convert.ToHexString(buildHash.GetHashAndReset()));
        }

        Assert.Equal((668, 42_376, 168_489), (fileCount, resources, mips));
        Assert.Equal(203_305_594L, sourceBytes);
        Assert.Equal(128_669_682L, pixels);
        Assert.Equal("0E21B0E4F79121F7BA4AB0D0851B0BED6280499882D15384040EB96B581B7392",
            Convert.ToHexString(aggregate.GetHashAndReset()));
    }

    private static void AssertRejected(byte[] data, string reason)
    {
        Assert.False(PspLevelFile.TryInspect(data, out _, out var inspectError));
        Assert.Contains(reason, inspectError, StringComparison.OrdinalIgnoreCase);
        Assert.False(PspLevelFile.TryParse(data, out var parsed, out var parseError));
        Assert.Null(parsed);
        Assert.Contains(reason, parseError, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertDocumentChains(ModelDocument document, IReadOnlyList<ExpectedMip[]> expected)
    {
        Assert.Equal(expected.Count, document.Textures.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            AssertTextureChain(document.Textures[i], expected[i]);
        }
    }

    private static void AssertTextureChain(ModelTexture texture, IReadOnlyList<ExpectedMip> expected)
    {
        Assert.NotNull(texture.NativePspMipLevels);
        Assert.Equal(expected.Count, texture.NativePspMipLevels.Count);
        AssertPng(expected[0], texture.PngBytes!);
        for (var level = 0; level < expected.Count; level++)
        {
            var actual = texture.NativePspMipLevels[level];
            Assert.Equal((expected[level].Width, expected[level].Height), (actual.Width, actual.Height));
            Assert.Equal(expected[level].Pixels, actual.Rgba);
        }
    }

    private static void AssertExports(ModelDocument document)
    {
        var (glb, triangles) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(glb);
        Assert.Equal(document.TriangleCount, triangles);
        using var json = JsonDocument.Parse(glb.AsMemory(20, BitConverter.ToInt32(glb, 12)));
        var root = json.RootElement;
        var chains = root.GetProperty("scenes")[0].GetProperty("extras")
            .GetProperty(PspGeMipChainExport.LibraryKey).GetProperty("chains");
        Assert.Equal(document.Textures.Count, chains.GetArrayLength());
        foreach (var chain in chains.EnumerateArray())
        {
            var id = chain.GetProperty("id").GetInt32();
            var expected = document.Textures[id].NativePspMipLevels!;
            var levels = chain.GetProperty("levels");
            Assert.Equal(expected.Count, levels.GetArrayLength());
            for (var level = 0; level < expected.Count; level++)
            {
                Assert.Equal(expected[level].GetPngBytes(),
                    Convert.FromBase64String(levels[level].GetProperty("png").GetString()!));
            }
        }

        Assert.Equal(Enumerable.Range(0, document.Textures.Count), root.GetProperty("materials").EnumerateArray()
            .Select(material => material.GetProperty("extras").GetProperty(PspGeMipChainExport.MaterialKey).GetInt32())
            .Order());
        using var stream = new MemoryStream();
        BlendPackageWriter.Write(document, stream, "mips.blend");
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        using var manifest = JsonDocument.Parse(Read(zip, "manifest.json"));
        var textures = manifest.RootElement.GetProperty("Textures");
        Assert.Equal(document.Textures.Count, textures.GetArrayLength());
        for (var i = 0; i < document.Textures.Count; i++)
        {
            var expected = document.Textures[i].NativePspMipLevels!;
            var levels = textures[i].GetProperty("NativePspMipLevels");
            Assert.Equal(expected.Count, levels.GetArrayLength());
            Assert.Equal(textures[i].GetProperty("RgbaPath").GetString(),
                levels[0].GetProperty("RgbaPath").GetString());
            for (var level = 0; level < expected.Count; level++)
            {
                Assert.Equal(level, levels[level].GetProperty("Level").GetInt32());
                Assert.Equal(expected[level].Rgba, Read(zip, levels[level].GetProperty("RgbaPath").GetString()!));
            }
        }
    }

    private static byte[] Read(ZipArchive zip, string path)
    {
        using var input = zip.GetEntry(path)!.Open();
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    private static void AssertPng(ExpectedMip expected, byte[] png)
    {
        using var image = Image.Load<Rgba32>(png);
        Assert.Equal((expected.Width, expected.Height), (image.Width, image.Height));
        var pixels = new byte[expected.Pixels.Length];
        image.CopyPixelDataTo(pixels);
        Assert.Equal(expected.Pixels, pixels);
    }

    private static ModelDocument ParseDocument(string path)
    {
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = Path.GetFileName(path),
            OutputStem = Path.GetFileNameWithoutExtension(path),
            SourceKind = ModelSourceKind.XbxScene
        });
    }

    private static Fixture Create(int format, int count, int width, int height, int resourceCount = 1,
        int seed = 0, int? paletteEntries = null)
    {
        var colors = paletteEntries ?? (format == 4 ? 16 : 256);
        var blob = new List<byte>();
        for (var i = 0; i < colors; i++)
        {
            blob.AddRange([(byte)i, (byte)(i * 3), (byte)(255 - i), (byte)(i == 1 ? 128 : 255)]);
        }

        var pointers = new List<int[]>();
        var expected = new List<ExpectedMip[]>();
        for (var resource = 0; resource < resourceCount; resource++)
        {
            var chainPointers = new int[count];
            var chain = new ExpectedMip[count];
            for (var level = 0; level < count; level++)
            {
                if (resource > 0 && level == 0)
                {
                    chainPointers[level] = pointers[0][0];
                    chain[level] = expected[0][0];
                    continue;
                }

                var w = Math.Max(1, width >> level);
                var h = Math.Max(1, height >> level);
                var rowBytes = ((w * (format == 4 ? 4 : 8) + 7) / 8 + 15) & ~15;
                // Independent fixed-tile source layout: not the production
                // decoder, and not a compacted final partial tile.
                var length = FixedTileOffset(rowBytes - 1, h - 1, rowBytes) + 1;
                var packed = new byte[length];
                var pixels = new byte[w * h * 4];
                for (var y = 0; y < h; y++)
                {
                    for (var x = 0; x < w; x++)
                    {
                        var index = (x * 3 + y * 5 + level * 7 + (level == 0 ? 0 : (seed + resource) * 11)) % colors;
                        var at = FixedTileOffset(format == 4 ? x / 2 : x, y, rowBytes);
                        if (format == 4)
                        {
                            packed[at] |= (byte)(index << ((x & 1) * 4));
                        }
                        else
                        {
                            packed[at] = (byte)index;
                        }

                        for (var channel = 0; channel < 4; channel++)
                        {
                            pixels[(y * w + x) * 4 + channel] = blob[index * 4 + channel];
                        }
                    }
                }

                chainPointers[level] = blob.Count;
                blob.AddRange(packed);
                chain[level] = new ExpectedMip(w, h, pixels);
            }

            pointers.Add(chainPointers);
            expected.Add(chain);
        }

        var commands = new List<uint>();
        var locations = new List<Dictionary<byte, int>>();
        var starts = new List<int>();
        for (var resource = 0; resource < resourceCount; resource++)
        {
            starts.Add(commands.Count);
            var map = new Dictionary<byte, int>();
            locations.Add(map);

            void Command(byte op, uint value)
            {
                map[op] = commands.Count;
                commands.Add(((uint)op << 24) | value);
            }

            Command(0xB0, 0);
            Command(0xC4, (uint)(colors * 4 / 32));
            for (var level = 0; level < count; level++)
            {
                Command((byte)(0xA0 + level), (uint)pointers[resource][level]);
                Command((byte)(0xA8 + level), (uint)Math.Max(1, width >> level));
                Command((byte)(0xB8 + level), (uint)(BitOperations.Log2((uint)Math.Max(1, width >> level))
                                                     | (BitOperations.Log2((uint)Math.Max(1, height >> level)) << 8)));
            }

            Command(0xC2, (uint)(((count - 1) << 16) | 1));
            Command(0xC3, (uint)format);
            Command(0x1D, 0);
            Command(0xC7, 0);
            Command(0xC6, 0x107);
            Command(0xDB, 0xFF0007);
            Command(0x21, 0);
            Command(0xCB, 0);
            Command(0x0B, 0);
        }

        var primitiveShorts = resourceCount + (resourceCount - 1) * 2 + 2;
        var vertices = 0x40 + blob.Count + 16;
        var commandOffset = vertices + resourceCount * 36 + 4;
        var primitiveOffset = commandOffset + commands.Count * 4 + 8;
        var bytes = new byte[primitiveOffset + primitiveShorts * 2];
        Write(bytes, 0, PspLevelFile.Version);
        Write(bytes, 8, (uint)blob.Count);
        Write(bytes, 12, 1);
        Write(bytes, 16, (uint)(resourceCount * 36));
        Write(bytes, 20, (uint)commands.Count);
        Write(bytes, 36, (uint)primitiveShorts);
        Write(bytes, 52, (uint)primitiveShorts);
        Write(bytes, 56, (uint)(resourceCount * 36));
        Write(bytes, 60, PspLevelFile.HeaderSentinel);
        blob.CopyTo(bytes, 0x40);
        for (var resource = 0; resource < resourceCount; resource++)
        {
            for (var vertex = 0; vertex < 3; vertex++)
            {
                var at = vertices + resource * 36 + vertex * 12;
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), (ushort)(vertex == 1 ? 32768 : 0));
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at + 2), (ushort)(vertex == 2 ? 32768 : 0));
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at + 4), 0xFFFF);
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(at + 6),
                    (short)(resource * 8 + (vertex == 1 ? 4 : 0)));
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(at + 10), (short)(vertex == 2 ? 4 : 0));
            }
        }

        Write(bytes, commandOffset - 4, 0x0B000000);
        for (var i = 0; i < commands.Count; i++)
        {
            Write(bytes, commandOffset + i * 4, commands[i]);
        }

        var shortOffset = primitiveOffset;
        for (var resource = 0; resource < resourceCount; resource++)
        {
            if (resource > 0)
            {
                shortOffset += 2;
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(shortOffset), checked((ushort)starts[resource]));
                shortOffset += 2;
            }

            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(shortOffset), (3 << 11) | 2);
            shortOffset += 2;
        }

        return new Fixture(bytes, blob.Count, commandOffset, locations, pointers, expected);
    }

    private static int FixedTileOffset(int xByte, int y, int rowBytes)
    {
        return ((y / 8) * (rowBytes / 16) + xByte / 16) * 128 + (y % 8) * 16 + xByte % 16;
    }

    private static void Write(byte[] bytes, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    }

    private static void SetCommand(Fixture fixture, int resource, byte oldOp, byte newOp, uint value)
    {
        Write(fixture.Bytes, fixture.CommandsOffset + fixture.Commands[resource][oldOp] * 4, (uint)newOp << 24 | value);
    }

    private string FindOutputRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory != null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
            {
                return Path.Combine(directory.FullName, "TestOutput");
            }
        }

        return paths.TestOutputDir ?? Path.Combine(AppContext.BaseDirectory, "TestOutput");
    }

    private sealed record ExpectedMip(int Width, int Height, byte[] Pixels);

    private sealed record Fixture(
        byte[] Bytes,
        int BlobBytes,
        int CommandsOffset,
        IReadOnlyList<Dictionary<byte, int>> Commands,
        IReadOnlyList<int[]> Pointers,
        IReadOnlyList<ExpectedMip[]> Expected);

    private sealed class Scratch(string outputRoot) : IDisposable
    {
        private readonly string _path =
            Path.GetFullPath(Path.Combine(outputRoot, "psp-lvl-mip-" + Guid.NewGuid().ToString("N")[..12]));

        // Retain synthetic carriers and copied ownership manifests as evidence.
        public void Dispose()
        {
        }

        public string Write(string relative, byte[] bytes)
        {
            var file = Path.GetFullPath(Path.Combine(_path, relative));
            if (!file.StartsWith(_path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Synthetic output must stay inside its unique scratch directory");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, bytes);
            return file;
        }
    }
}
