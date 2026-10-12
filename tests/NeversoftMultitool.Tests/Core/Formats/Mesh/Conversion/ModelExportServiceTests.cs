using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks actual model outputs and confirmed writer boundaries without changing the production writer policy.</summary>
/// <param name="paths">The existing repository test-output locations.</param>
/// <param name="testOutput">Receives compact actual Khronos validation results.</param>
public sealed class ModelExportServiceTests(TestPaths paths, ITestOutputHelper testOutput)
{
    private const string PublicationDirectoryPrefix = "model-export-publication-";
    private static readonly string[] PublicationOrder = ["glb-returned", "glb-observed", "blend-started", "blend-observed"];

    /// <summary>The generated-byte publisher retains the exact selected path, borrowed memory range and existing readable output handle.</summary>
    /// <returns>Completion after the selected path contains the unchanged real GLB and every owned stage has retired.</returns>
    [Fact]
    public async Task PublishGlbBytes_ReplacesCompleteOutputWithoutChangingPayloadOrExistingReader()
    {
        var directory = CreatePublicationDirectory();
        var output = Path.Combine(directory, "picked.[\u03B2].glb");
        var (built, triangles) = ModelExportService.BuildGlbBytes(CreateTriangleDocument());
        var expected = Assert.IsType<byte[]>(built);
        Assert.Equal(1, triangles);
        var padded = new byte[expected.Length + 16];
        expected.CopyTo(padded, 7);
        var original = padded.ToArray();
        var previous = "prior complete output"u8.ToArray();
        try
        {
            await File.WriteAllBytesAsync(output, previous, TestContext.Current.CancellationToken);
            await using var reader = new FileStream(output, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous);

            await ModelExportService.PublishGlbBytesAsync(output, padded.AsMemory(7, expected.Length),
                TestContext.Current.CancellationToken);

            Assert.Equal(expected, await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
            var oldReaderBytes = new byte[previous.Length];
            await reader.ReadExactlyAsync(oldReaderBytes, TestContext.Current.CancellationToken);
            Assert.Equal(previous, oldReaderBytes);
            Assert.Equal(original, padded);
            AssertPublishedTriangle(output);
            Assert.Equal(output, Assert.Single(Directory.GetFiles(directory)));
        }
        finally
        {
            RemovePublicationOutput(directory, output);
        }
    }

    /// <summary>Pre-cancellation creates no owned stage and leaves an existing destination or absent path unchanged.</summary>
    /// <param name="existingOutput">Whether a previous complete output already occupies the selected path.</param>
    /// <returns>Completion after the original token and unchanged destination state are verified.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishGlbBytes_PreCancelledDoesNotTouchDestination(bool existingOutput)
    {
        var directory = CreatePublicationDirectory();
        var output = Path.Combine(directory, "picked.glb");
        var previous = "prior complete output"u8.ToArray();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var validated = false;
        try
        {
            if (existingOutput)
            {
                await File.WriteAllBytesAsync(output, previous, TestContext.Current.CancellationToken);
            }
            await cancellation.CancelAsync();

            var failure = await Assert.ThrowsAsync<OperationCanceledException>(() =>
                ModelExportService.PublishGlbBytesAsync(output, "unused payload"u8.ToArray(),
                    () => validated = true, cancellation.Token));

            Assert.Equal(cancellation.Token, failure.CancellationToken);
            Assert.False(validated);
            if (existingOutput)
            {
                Assert.Equal(previous, await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
                Assert.Equal(output, Assert.Single(Directory.GetFiles(directory)));
            }
            else
            {
                Assert.False(File.Exists(output));
                Assert.Empty(Directory.GetFiles(directory));
            }
        }
        finally
        {
            RemovePublicationOutput(directory, output);
        }
    }

    /// <summary>Final validation sees a complete closed stage and can fail or cancel without replacing the previous destination.</summary>
    /// <param name="cancelBeforePublish">Whether validation cancels the original token instead of raising an I/O error.</param>
    /// <returns>Completion after preserving the original failure or token and removing the uncommitted stage.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishGlbBytes_FinalValidationPreservesPreviousOutputAndCleansStage(bool cancelBeforePublish)
    {
        var directory = CreatePublicationDirectory();
        var output = Path.Combine(directory, "picked.glb");
        var (built, _) = ModelExportService.BuildGlbBytes(CreateTriangleDocument());
        var payload = Assert.IsType<byte[]>(built);
        var previous = "prior complete output"u8.ToArray();
        var expected = new IOException("Final captured destination policy rejected publication.");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var validations = 0;
        try
        {
            await File.WriteAllBytesAsync(output, previous, TestContext.Current.CancellationToken);
            var failure = await Record.ExceptionAsync(() => ModelExportService.PublishGlbBytesAsync(output, payload,
                () =>
                {
                    validations++;
                    var stage = Assert.Single(Directory.GetFiles(directory, ".multitool-export-*.tmp"));
                    Assert.Equal(payload, File.ReadAllBytes(stage));
                    Assert.Equal(previous, File.ReadAllBytes(output));
                    if (cancelBeforePublish)
                    {
                        cancellation.Cancel(); // The final policy callback is synchronous.
                    }
                    else
                    {
                        throw expected;
                    }
                }, cancellation.Token));

            Assert.Equal(1, validations);
            if (cancelBeforePublish)
            {
                Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(failure).CancellationToken);
            }
            else
            {
                Assert.Same(expected, failure);
            }
            Assert.Equal(previous, await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
            Assert.Equal(output, Assert.Single(Directory.GetFiles(directory)));
        }
        finally
        {
            RemovePublicationOutput(directory, output);
        }
    }

    /// <summary>The existing source-alias guard can reject the captured source path at the staged publication boundary.</summary>
    /// <returns>Completion after preserving the source bytes and removing the complete but rejected stage.</returns>
    [Fact]
    public async Task PublishGlbBytes_CapturedSourceAliasGuardProtectsOriginalFile()
    {
        var directory = CreatePublicationDirectory();
        var sourcePath = Path.Combine(directory, "captured-source.glb");
        var sourceBytes = "original captured input"u8.ToArray();
        try
        {
            await File.WriteAllBytesAsync(sourcePath, sourceBytes, TestContext.Current.CancellationToken);

            await Assert.ThrowsAsync<InvalidDataException>(() => ModelExportService.PublishGlbBytesAsync(sourcePath,
                "prepared output"u8.ToArray(), () => TransactionalOutputFile.RejectSourceAliases(sourcePath, sourcePath),
                TestContext.Current.CancellationToken));

            Assert.Equal(sourceBytes, await File.ReadAllBytesAsync(sourcePath, TestContext.Current.CancellationToken));
            Assert.Equal(sourcePath, Assert.Single(Directory.GetFiles(directory)));
        }
        finally
        {
            RemovePublicationOutput(directory, sourcePath);
        }
    }

    /// <summary>Registered Both export reports a real GLB before the borrowed second writer fails or cancels.</summary>
    /// <param name="cancelSecondWriter">Whether the second writer raises the original own-token cancellation.</param>
    /// <returns>Completion after independent validation of the retained first output and original failure identity.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Registry_BothKeepsConfirmedGlbBeforeOriginalSecondWriterFailure(bool cancelSecondWriter)
    {
        var validator = RequireValidator();
        var directory = CreatePublicationDirectory();
        var output = Path.Combine(directory, "triangle.glb");
        var document = CreateTriangleDocument();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var request = new MeshExportRequest
        {
            OutputDirectory = directory, Format = MeshOutputFormat.Both, CancellationToken = cancellation.Token
        };
        Exception expected = cancelSecondWriter
            ? new OperationCanceledException("Registered second writer canceled after GLB publication.", cancellation.Token)
            : new IOException("Registered second writer failed after GLB publication.");
        var publications = new List<MeshExportResult>();
        var secondWriterCalls = 0;
        var blend = new ModelExportTestExporter((actualDocument, actualRequest) =>
        {
            secondWriterCalls++;
            Assert.Same(document, actualDocument);
            Assert.Same(request, actualRequest);
            Assert.Equal(cancellation.Token, actualRequest.CancellationToken);
            Assert.Equal(output, Assert.Single(Assert.Single(publications).OutputPaths));
            Assert.True(File.Exists(output));
            if (cancelSecondWriter)
            {
                cancellation.Cancel(); // The borrowed exporter remains a synchronous writer.
            }
            throw expected;
        });
        var registry = new CapabilityRegistry();
        ModelExportOperations.Register(registry, new GltfModelExporter(), blend);
        try
        {
            var failure = await Record.ExceptionAsync(() =>
                registry.ExecuteAsync<ModelExportOperationRequest, MeshExportResult>("model.export.both",
                    new ModelExportOperationRequest(document, request, publications.Add), cancellation.Token));

            Assert.Same(expected, failure);
            Assert.Equal(1, secondWriterCalls);
            if (cancelSecondWriter)
            {
                Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(failure).CancellationToken);
            }
            var published = Assert.Single(publications);
            Assert.Equal(output, Assert.Single(published.OutputPaths));
            Assert.Equal((1, 1), (published.Triangles, published.MaterialCount));
            AssertPublishedTriangle(output);
            Assert.Equal(output, Assert.Single(Directory.GetFiles(directory)));
            await AssertKhronosCleanAsync(validator, output);
        }
        finally
        {
            RemovePublicationOutput(directory, output);
        }
    }

    [Fact]
    public void Export_Glb_WritesSyntheticTriangle()
    {
        using var temp = new TempDirectory();
        var document = CreateTriangleDocument();

        var result = ModelExportService.Export(
            document,
            new MeshExportRequest
            {
                OutputDirectory = temp.Path,
                Format = MeshOutputFormat.Glb
            });

        var outputPath = Assert.Single(result.OutputPaths);
        Assert.True(File.Exists(outputPath));
        Assert.Equal(1, result.Triangles);
        Assert.Equal(1, result.MaterialCount);
    }

    [Theory]
    [InlineData(MeshOutputFormat.Glb)]
    [InlineData(MeshOutputFormat.Blend)]
    [InlineData(MeshOutputFormat.Both)]
    public void Export_PathBearingExplicitStem_RejectsBeforeExporterSideEffects(MeshOutputFormat format)
    {
        using var temp = new TempDirectory();
        var outputDirectory = Path.Combine(temp.Path, "output");
        var document = CreateTriangleDocument();

        var ex = Assert.Throws<ArgumentException>(() =>
            ModelExportService.Export(
                document,
                new MeshExportRequest
                {
                    OutputDirectory = outputDirectory,
                    OutputStem = "../escaped",
                    Format = format,
                    BlenderHelperPath = Path.Combine(temp.Path, "missing-blender.exe")
                }));

        Assert.Equal("request", ex.ParamName);
        Assert.StartsWith(
            "effective output stem must be a non-empty file-name stem without path components.",
            ex.Message,
            StringComparison.Ordinal);
        Assert.False(Directory.Exists(outputDirectory));
        Assert.False(File.Exists(Path.Combine(temp.Path, "escaped.glb")));
        Assert.False(File.Exists(Path.Combine(temp.Path, "escaped.blend")));
    }

    [Fact]
    public void Export_InvalidFallbackDocumentName_RejectsBeforeExporterSideEffects()
    {
        using var temp = new TempDirectory();
        var outputDirectory = Path.Combine(temp.Path, "output");
        var document = CreateTriangleDocument("..");

        var ex = Assert.Throws<ArgumentException>(() =>
            ModelExportService.Export(
                document,
                new MeshExportRequest
                {
                    OutputDirectory = outputDirectory,
                    Format = MeshOutputFormat.Glb
                }));

        Assert.Equal("document", ex.ParamName);
        Assert.StartsWith(
            "effective output stem must be a non-empty file-name stem without path components.",
            ex.Message,
            StringComparison.Ordinal);
        Assert.False(Directory.Exists(outputDirectory));
    }

    [Fact]
    public void Export_RootedExplicitStem_RejectsBeforeExporterSideEffects()
    {
        using var temp = new TempDirectory();
        var outputDirectory = Path.Combine(temp.Path, "output");
        var rootedStem = Path.Combine(temp.Path, "rooted");
        var document = CreateTriangleDocument();

        var ex = Assert.Throws<ArgumentException>(() =>
            ModelExportService.Export(
                document,
                new MeshExportRequest
                {
                    OutputDirectory = outputDirectory,
                    OutputStem = rootedStem,
                    Format = MeshOutputFormat.Glb
                }));

        Assert.Equal("request", ex.ParamName);
        Assert.False(Directory.Exists(outputDirectory));
        Assert.False(File.Exists(rootedStem + ".glb"));
    }

    [Fact]
    public void Export_Glb_EmbedsTextureSamplerAndAlphaMode()
    {
        using var temp = new TempDirectory();
        var document = CreateTriangleDocument();
        document.Textures.Add(new ModelTexture
        {
            Name = "unit_texture",
            PngBytes = CreatePngBytes(new Rgba32(10, 20, 30, 128)),
            WrapU = ModelTextureWrap.ClampToEdge,
            WrapV = ModelTextureWrap.Repeat
        });
        document.Materials[0].TextureIndex = 0;
        document.Materials[0].AlphaMode = ModelAlphaMode.Blend;

        var result = ModelExportService.Export(
            document,
            new MeshExportRequest
            {
                OutputDirectory = temp.Path,
                Format = MeshOutputFormat.Glb
            });

        var outputPath = Assert.Single(result.OutputPaths);
        var (jsonBytes, binBytes) = ReadGlbChunks(outputPath);
        using var gltf = JsonDocument.Parse(jsonBytes);
        var root = gltf.RootElement;

        Assert.Equal(1, result.TextureCount);
        Assert.Equal(1, root.GetProperty("images").GetArrayLength());
        Assert.Equal(1, root.GetProperty("textures").GetArrayLength());

        var material = root.GetProperty("materials")[0];
        Assert.Equal("BLEND", material.GetProperty("alphaMode").GetString());
        Assert.Equal(0, material
            .GetProperty("pbrMetallicRoughness")
            .GetProperty("baseColorTexture")
            .GetProperty("index")
            .GetInt32());

        var texture = root.GetProperty("textures")[0];
        var samplerIndex = texture.GetProperty("sampler").GetInt32();
        var sampler = root.GetProperty("samplers")[samplerIndex];
        Assert.Equal(33071, ReadSamplerWrap(sampler, "wrapS"));
        Assert.Equal(10497, ReadSamplerWrap(sampler, "wrapT"));

        var pixel = ReadEmbeddedImageFirstPixel(root, binBytes);
        Assert.Equal(new Rgba32(10, 20, 30, 128), pixel);
    }

    [Fact]
    public void Export_Glb_UsesPs2AdditiveTextureApproximationWithoutMutatingDocument()
    {
        using var temp = new TempDirectory();
        var originalPixel = new Rgba32(128, 64, 0, 255);
        var document = CreateTriangleDocument();
        document.Textures.Add(new ModelTexture
        {
            Name = "additive_texture",
            PngBytes = CreatePngBytes(originalPixel)
        });
        document.Materials[0].TextureIndex = 0;
        document.Materials[0].AlphaMode = ModelAlphaMode.Blend;
        document.Materials[0].NativeMetadata.Add(MakePs2GsMetadata(0x48));

        var result = ModelExportService.Export(
            document,
            new MeshExportRequest
            {
                OutputDirectory = temp.Path,
                Format = MeshOutputFormat.Glb
            });

        var outputPath = Assert.Single(result.OutputPaths);
        var (jsonBytes, binBytes) = ReadGlbChunks(outputPath);
        using var gltf = JsonDocument.Parse(jsonBytes);
        var pixel = ReadEmbeddedImageFirstPixel(gltf.RootElement, binBytes);

        Assert.Equal(new Rgba32(255, 127, 0, 128), pixel);
        Assert.Equal(originalPixel, ReadPngFirstPixel(document.Textures[0].PngBytes!));
    }

    [Fact]
    public void Export_Glb_UsesPs2SubtractiveTextureApproximationWithoutMutatingDocument()
    {
        using var temp = new TempDirectory();
        var originalPixel = new Rgba32(100, 200, 50, 255);
        var document = CreateTriangleDocument();
        document.Textures.Add(new ModelTexture
        {
            Name = "subtractive_texture",
            PngBytes = CreatePngBytes(originalPixel)
        });
        document.Materials[0].TextureIndex = 0;
        document.Materials[0].AlphaMode = ModelAlphaMode.Blend;
        document.Materials[0].NativeMetadata.Add(MakePs2GsMetadata(0x42));

        var result = ModelExportService.Export(
            document,
            new MeshExportRequest
            {
                OutputDirectory = temp.Path,
                Format = MeshOutputFormat.Glb
            });

        var outputPath = Assert.Single(result.OutputPaths);
        var (jsonBytes, binBytes) = ReadGlbChunks(outputPath);
        using var gltf = JsonDocument.Parse(jsonBytes);
        var pixel = ReadEmbeddedImageFirstPixel(gltf.RootElement, binBytes);

        Assert.Equal(new Rgba32(0, 0, 0, 60), pixel);
        Assert.Equal(originalPixel, ReadPngFirstPixel(document.Textures[0].PngBytes!));
    }

    [Fact]
    public void Export_BlendWithoutHelper_FailsWithActionableError()
    {
        using var temp = new TempDirectory();
        var document = CreateTriangleDocument();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            ModelExportService.Export(
                document,
                new MeshExportRequest
                {
                    OutputDirectory = temp.Path,
                    Format = MeshOutputFormat.Blend,
                    BlenderHelperPath = Path.Combine(temp.Path, "missing-blender.exe")
                }));

        // An explicitly-passed path that doesn't exist must fail naming that
        // path, not silently fall through to some other Blender install.
        Assert.Contains("Blender was not found", ex.Message);
        Assert.Contains("missing-blender.exe", ex.Message);
    }

    [Fact]
    public void Export_Blend_WithConfiguredHelper_WritesBlend()
    {
        var helperPath = Environment.GetEnvironmentVariable("NEVERSOFT_BLENDER_HELPER");
        var scriptPath = Path.Combine(AppContext.BaseDirectory, "BlenderExporter", "import_package.py");
        if (string.IsNullOrWhiteSpace(helperPath) || !File.Exists(helperPath) || !File.Exists(scriptPath))
        {
            Assert.Skip(
                "Set NEVERSOFT_BLENDER_HELPER and ensure BlenderExporter/import_package.py is copied to run this smoke test.");
        }

        using var temp = new TempDirectory();
        var document = CreateTriangleDocument();
        document.Textures.Add(new ModelTexture
        {
            Name = "animated_texture",
            PngBytes = CreatePngBytes(new Rgba32(10, 20, 30, 255))
        });
        document.Materials[0].TextureIndex = 0;
        var primitive = Assert.Single(Assert.Single(document.Meshes).Primitives);
        primitive.Vertices[0] = primitive.Vertices[0] with
        {
            TextureWibble = new ModelTextureWibble(
                4096,
                -2048,
                595,
                7,
                3,
                11,
                9,
                64,
                128)
        };

        var result = ModelExportService.Export(
            document,
            new MeshExportRequest
            {
                OutputDirectory = temp.Path,
                Format = MeshOutputFormat.Blend,
                BlenderHelperPath = helperPath
            });

        var outputPath = Assert.Single(result.OutputPaths);
        Assert.True(File.Exists(outputPath));
        Assert.Equal(1, result.Triangles);
    }

    [Fact]
    public void BlendManifest_PreservesTypedNativeMaterialMetadata()
    {
        var document = CreateTriangleDocument();
        document.Materials[0].NativeMetadata.Add(new Ps2GsRenderMetadata(
            0x44,
            0x13,
            0x1234,
            null,
            0x80,
            0x05,
            0xDEADBEEF,
            0xCAFEBABE,
            64,
            "unit",
            0xFF000000000A0000));

        var manifest = BlendPackageManifest.FromDocument(document, "triangle.blend");

        var metadata = Assert.Single(Assert.Single(manifest.Materials).NativeMetadata);
        Assert.Equal("ps2_gs", metadata["kind"]);
        Assert.Equal(0x44UL, metadata["alpha"]);
        Assert.Equal(0xFF000000000A0000UL, metadata["frame"]);
        Assert.Equal(0xDEADBEEFu, metadata["textureChecksum"]);
        Assert.Equal(64, metadata["alphaRef"]);
    }

    [Fact]
    public void BlendPackageWriter_WritesDirectArchivePayloadWithoutGlbManifestEntry()
    {
        var document = CreateTriangleDocument();
        document.Textures.Add(new ModelTexture
        {
            Name = "unit_texture",
            PngBytes = CreatePngBytes(new Rgba32(10, 20, 30, 255))
        });
        document.Materials[0].TextureIndex = 0;
        using var payload = new MemoryStream();

        BlendPackageWriter.Write(
            document,
            payload,
            Path.Combine(Path.GetTempPath(), "triangle.blend"));

        payload.Position = 0;
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
        var manifestEntry = archive.GetEntry("manifest.json");
        Assert.NotNull(manifestEntry);
        using var manifestStream = manifestEntry.Open();
        using var reader = new StreamReader(manifestStream);
        var manifestJson = reader.ReadToEnd();
        Assert.DoesNotContain("GlbPath", manifestJson);
        Assert.Contains("VertexBuffer", manifestJson);
        Assert.Contains("RgbaPath", manifestJson);
        Assert.NotNull(archive.GetEntry("buffers/mesh_0000_prim_0000.vertices.bin"));
        Assert.NotNull(archive.GetEntry("buffers/mesh_0000_prim_0000.indices.bin"));
        Assert.NotNull(archive.GetEntry("textures/0000_unit_texture.rgba"));
    }

    [Fact]
    public void BlendPackageWriter_WritesParallelPsxTextureWibbleBuffer()
    {
        var document = CreateTriangleDocument();
        var primitive = Assert.Single(Assert.Single(document.Meshes).Primitives);
        primitive.Vertices[1] = primitive.Vertices[1] with
        {
            TextureWibble = new ModelTextureWibble(
                4096,
                -2048,
                595,
                7,
                3,
                11,
                9,
                64,
                128)
        };
        using var payload = new MemoryStream();

        BlendPackageWriter.Write(document, payload, "triangle.blend");

        payload.Position = 0;
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
        var entry = archive.GetEntry("buffers/mesh_0000_prim_0000.wibble.bin");
        Assert.NotNull(entry);
        Assert.Equal(3 * 10 * sizeof(float), entry.Length);

        using var stream = entry.Open();
        using var reader = new BinaryReader(stream);
        for (var i = 0; i < 10; i++)
        {
            _ = reader.ReadSingle();
        }

        Assert.Equal(4096f, reader.ReadSingle());
        Assert.Equal(-2048f, reader.ReadSingle());
        Assert.Equal(595f, reader.ReadSingle());
        Assert.Equal(1f, reader.ReadSingle());
        Assert.Equal(7f, reader.ReadSingle());
        Assert.Equal(3f, reader.ReadSingle());
        Assert.Equal(11f, reader.ReadSingle());
        Assert.Equal(9f, reader.ReadSingle());
        Assert.Equal(64f, reader.ReadSingle());
        Assert.Equal(128f, reader.ReadSingle());
    }

    /// <summary>A real completed GLB is observed before a second writer fails with its original I/O or cancellation error.</summary>
    /// <param name="cancelSecondWriter">Whether the second writer cancels the active token instead of failing with I/O.</param>
    /// <returns>Completion after independently reading and validating the retained first publication.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportBothObservesRealGlbBeforeOriginalSecondWriterFailure(bool cancelSecondWriter)
    {
        var validator = RequireValidator();
        var directory = CreatePublicationDirectory();
        var output = Path.Combine(directory, "triangle.glb");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Exception expected = cancelSecondWriter
            ? new OperationCanceledException("Second writer canceled after GLB publication.", cancellation.Token)
            : new IOException("Second writer failed after GLB publication.");
        var publications = new List<MeshExportResult>();
        var document = CreateTriangleDocument();
        var request = new MeshExportRequest
        {
            OutputDirectory = directory,
            Format = MeshOutputFormat.Both,
            CancellationToken = cancellation.Token
        };
        var blend = new ModelExportTestExporter((actualDocument, actualRequest) =>
        {
            Assert.Same(document, actualDocument);
            Assert.Same(request, actualRequest);
            Assert.Equal(output, Assert.Single(Assert.Single(publications).OutputPaths));
            Assert.True(File.Exists(output));
            if (cancelSecondWriter)
            {
                cancellation.Cancel(); // The borrowed writer is synchronous and cancels on its own stack.
            }
            throw expected;
        });
        try
        {
            var failure = Record.Exception(() => ModelExportService.Export(document, request,
                publications.Add, new GltfModelExporter(), blend));

            Assert.Same(expected, failure);
            if (cancelSecondWriter)
            {
                Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(failure).CancellationToken);
            }
            var publication = Assert.Single(publications);
            Assert.Equal(output, Assert.Single(publication.OutputPaths));
            Assert.Equal(1, publication.Triangles);
            Assert.Equal(1, publication.MaterialCount);
            Assert.Equal(output, Assert.Single(Directory.GetFiles(directory)));
            AssertPublishedTriangle(output);
            await AssertKhronosCleanAsync(validator, output);
        }
        finally
        {
            RemovePublicationOutput(directory, output);
        }
    }

    /// <summary>Successful writers are observed in original order and retain the existing Both merge and maximum-count policy.</summary>
    /// <returns>Completion after validating the real first GLB; the second writer is a borrowed result fixture, not Blender.</returns>
    [Fact]
    public async Task ExportBothObservesEachNormalReturnAndPreservesMergedResult()
    {
        var validator = RequireValidator();
        var directory = CreatePublicationDirectory();
        var output = Path.Combine(directory, "triangle.glb");
        var blendPath = Path.Combine(directory, "triangle.blend");
        var trace = new List<string>();
        var publications = new List<MeshExportResult>();
        var blendResult = new MeshExportResult
        {
            OutputPaths = [blendPath], Triangles = 7, MaterialCount = 3, TextureCount = 2,
            Warnings = ["Second writer warning remains unchanged."]
        };
        var glb = new ModelExportTestExporter((document, request) =>
        {
            var result = new GltfModelExporter().Export(document, request);
            trace.Add("glb-returned");
            return result;
        });
        var blend = new ModelExportTestExporter((_, _) =>
        {
            trace.Add("blend-started");
            Assert.Equal(output, Assert.Single(Assert.Single(publications).OutputPaths));
            return blendResult;
        });
        try
        {
            var result = ModelExportService.Export(CreateTriangleDocument(), new MeshExportRequest
            {
                OutputDirectory = directory, Format = MeshOutputFormat.Both,
                CancellationToken = TestContext.Current.CancellationToken
            }, publication =>
            {
                publications.Add(publication);
                trace.Add(publications.Count == 1 ? "glb-observed" : "blend-observed");
            }, glb, blend);

            Assert.Equal(PublicationOrder, trace);
            Assert.Equal(2, publications.Count);
            Assert.Same(blendResult, publications[1]);
            Assert.Equal(2, result.OutputPaths.Count);
            Assert.Equal(output, result.OutputPaths[0]);
            Assert.Equal(blendPath, result.OutputPaths[1]);
            Assert.Equal(7, result.Triangles);
            Assert.Equal(3, result.MaterialCount);
            Assert.Equal(2, result.TextureCount);
            Assert.Equal(publications[0].Warnings.Concat(blendResult.Warnings), result.Warnings);
            Assert.Equal(output, Assert.Single(Directory.GetFiles(directory)));
            AssertPublishedTriangle(output);
            await AssertKhronosCleanAsync(validator, output);
        }
        finally
        {
            RemovePublicationOutput(directory, output);
        }
    }

    /// <summary>Invalid output names and a failing first writer produce no publication receipt or second-writer call.</summary>
    /// <param name="invalidStem">Rejects the path before invoking either exporter.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExportRejectsBeforeAnyPublicationWhenFirstWriterCannotComplete(bool invalidStem)
    {
        var directory = CreatePublicationDirectory();
        var expected = new IOException("First writer did not publish anything.");
        var firstCalls = 0;
        var secondCalls = 0;
        var publications = new List<MeshExportResult>();
        var glb = new ModelExportTestExporter((_, _) =>
        {
            firstCalls++;
            throw expected;
        });
        var blend = new ModelExportTestExporter((_, _) =>
        {
            secondCalls++;
            return MeshExportResult.Empty;
        });
        try
        {
            var failure = Record.Exception(() => ModelExportService.Export(CreateTriangleDocument(),
                new MeshExportRequest
                {
                    OutputDirectory = directory, OutputStem = invalidStem ? "../escape" : "triangle",
                    Format = MeshOutputFormat.Both, CancellationToken = TestContext.Current.CancellationToken
                }, publications.Add, glb, blend));

            if (invalidStem)
            {
                Assert.Equal("request", Assert.IsType<ArgumentException>(failure).ParamName);
            }
            else
            {
                Assert.Same(expected, failure);
            }
            Assert.Equal(invalidStem ? 0 : 1, firstCalls);
            Assert.Equal(0, secondCalls);
            Assert.Empty(publications);
            Assert.Empty(Directory.GetFiles(directory));
        }
        finally
        {
            RemovePublicationOutput(directory);
        }
    }

    /// <summary>Reads actual GLB accessors using the existing chunk helper to verify retained geometry independently.</summary>
    /// <param name="output">The completed first-writer publication.</param>
    private static void AssertPublishedTriangle(string output)
    {
        var (json, bin) = ReadGlbChunks(output);
        using var gltf = JsonDocument.Parse(json);
        var root = gltf.RootElement;
        var primitive = root.GetProperty("meshes")[0].GetProperty("primitives")[0];
        var positions = primitive.GetProperty("attributes").GetProperty("POSITION").GetInt32();
        var indices = primitive.GetProperty("indices").GetInt32();
        Assert.Equal(3, root.GetProperty("accessors")[positions].GetProperty("count").GetInt32());
        Assert.Equal(3, root.GetProperty("accessors")[indices].GetProperty("count").GetInt32());
        Assert.NotEmpty(bin);
    }

    /// <summary>Creates only one unique output directory under the existing repository TestOutput root.</summary>
    /// <returns>The exact directory owned by the new publication test.</returns>
    private string CreatePublicationDirectory()
    {
        Assert.NotNull(paths.TestOutputDir);
        var directory = Path.Combine(paths.TestOutputDir, PublicationDirectoryPrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>Removes only explicitly named test-created outputs and the exact empty owned directory.</summary>
    /// <param name="directory">The unique TestOutput child created by this test.</param>
    /// <param name="outputs">Exact publication paths owned by this test, never an original fixture.</param>
    private void RemovePublicationOutput(string directory, params string[] outputs)
    {
        Assert.NotNull(paths.TestOutputDir);
        var absolute = Path.GetFullPath(directory);
        Assert.Equal(Path.GetFullPath(paths.TestOutputDir), Path.GetDirectoryName(absolute));
        Assert.StartsWith(PublicationDirectoryPrefix, Path.GetFileName(absolute));
        foreach (var output in outputs)
        {
            Assert.Equal(absolute, Path.GetDirectoryName(Path.GetFullPath(output)));
            File.Delete(output);
        }
        Directory.Delete(absolute, recursive: false);
    }

    /// <summary>Requires the existing Windows Khronos tool before admitting a generated-publication validation case.</summary>
    /// <returns>The exact repository vendor executable, without searching PATH or launching a shell.</returns>
    private static string RequireValidator()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "The repository Khronos glTF Validator requires Windows.");
        // TestOutput may resolve to a suite-wide directory; locate the tool from this consumer's built assembly instead.
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var validator = Path.Combine(directory.FullName, "tools", "vendor", "gltf-validator", "gltf_validator.exe");
            if (File.Exists(validator))
            {
                return validator;
            }
        }
        Assert.Skip("Repository Khronos glTF Validator is not available.");
        throw new InvalidOperationException("The test should have been skipped before validator admission.");
    }

    /// <summary>Validates the actual GLB with a bounded hidden child and records its zero-issue result.</summary>
    /// <param name="validator">The existing repository Khronos executable.</param>
    /// <param name="path">The actual writer output, retained until validation and stream drainage finish.</param>
    /// <returns>Completion after exit zero with zero errors and zero warnings.</returns>
    private async Task AssertKhronosCleanAsync(string validator, string path)
    {
        var start = new ProcessStartInfo
        {
            FileName = validator,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-o");
        start.ArgumentList.Add("--no-write-timestamp");
        start.ArgumentList.Add(path);
        using var process = Process.Start(start);
        Assert.NotNull(process);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        var stdout = ReadBoundedAsync(process.StandardOutput, 256 * 1024, deadline.Token);
        var stderr = ReadBoundedAsync(process.StandardError, 16 * 1024, deadline.Token);
        try
        {
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(deadline.Token));
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) when (process.HasExited)
                {
                    // The owned validator completed between the exit check and the kill request.
                }
                using var retirementDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await process.WaitForExitAsync(retirementDeadline.Token);
            }
        }
        var standardOutput = await stdout;
        var standardError = await stderr;
        Assert.True(process.ExitCode == 0,
            $"Khronos glTF Validator exit {process.ExitCode}: {standardError}{standardOutput}");
        using var report = JsonDocument.Parse(standardOutput);
        var issues = report.RootElement.GetProperty("issues");
        var errors = issues.GetProperty("numErrors").GetInt32();
        var warnings = issues.GetProperty("numWarnings").GetInt32();
        var version = report.RootElement.GetProperty("validatorVersion").GetString();
        Assert.NotNull(version);
        testOutput.WriteLine("Khronos {0}: {1}; exit={2}; errors={3}; warnings={4}",
            version, Path.GetFileName(path),
            process.ExitCode, errors, warnings);
        Assert.True(errors == 0 && warnings == 0,
            $"Khronos glTF Validator reported {errors} errors and {warnings} warnings: {standardOutput}");
    }

    /// <summary>Drains one redirected pipe with bounded diagnostic memory and the child's cancellation deadline.</summary>
    /// <param name="reader">The original child-process output stream.</param>
    /// <param name="maximumCharacters">The maximum retained diagnostic size.</param>
    /// <param name="token">The bounded deadline linked to the original test cancellation.</param>
    /// <returns>The complete bounded stream text.</returns>
    /// <exception cref="InvalidDataException">The tool exceeds its diagnostic limit.</exception>
    private static async Task<string> ReadBoundedAsync(StreamReader reader, int maximumCharacters,
        CancellationToken token)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) != 0)
        {
            if (count > maximumCharacters - text.Length)
            {
                throw new InvalidDataException("Khronos validator diagnostic limit exceeded.");
            }
            text.Append(buffer, 0, count);
        }
        return text.ToString();
    }

    private static ModelDocument CreateTriangleDocument(string name = "triangle")
    {
        var document = new ModelDocument { Name = name };
        document.Materials.Add(new RenderMaterial
        {
            Name = "triangle_mat",
            BaseColor = new Vector4(1f, 0.25f, 0.1f, 1f)
        });

        var mesh = new ModelMesh { Name = "triangle_mesh" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "triangle_primitive",
            MaterialIndex = 0,
            Vertices =
            [
                new ModelVertex(
                    new Vector3(0f, 0f, 0f),
                    Vector3.UnitZ,
                    Vector4.One,
                    Vector2.Zero),
                new ModelVertex(
                    new Vector3(1f, 0f, 0f),
                    Vector3.UnitZ,
                    Vector4.One,
                    Vector2.UnitX),
                new ModelVertex(
                    new Vector3(0f, 1f, 0f),
                    Vector3.UnitZ,
                    Vector4.One,
                    Vector2.UnitY)
            ],
            Indices = [0, 1, 2]
        });
        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode
        {
            Name = "triangle_node",
            MeshIndex = 0
        });
        return document;
    }

    private static Ps2GsRenderMetadata MakePs2GsMetadata(ulong alpha)
    {
        return new Ps2GsRenderMetadata(
            alpha,
            0,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            "unit");
    }

    private static byte[] CreatePngBytes(Rgba32 color)
    {
        using var image = new Image<Rgba32>(1, 1);
        image[0, 0] = color;
        using var ms = new MemoryStream();
        image.SaveAsPng(ms);
        return ms.ToArray();
    }

    private static Rgba32 ReadPngFirstPixel(byte[] pngBytes)
    {
        using var image = Image.Load<Rgba32>(pngBytes);
        return image[0, 0];
    }

    private static int ReadSamplerWrap(JsonElement sampler, string propertyName)
    {
        return sampler.TryGetProperty(propertyName, out var wrap) ? wrap.GetInt32() : 10497;
    }

    private static Rgba32 ReadEmbeddedImageFirstPixel(JsonElement root, byte[] binBytes)
    {
        var image = root.GetProperty("images")[0];
        var bufferViewIndex = image.GetProperty("bufferView").GetInt32();
        var bufferView = root.GetProperty("bufferViews")[bufferViewIndex];
        var offset = bufferView.TryGetProperty("byteOffset", out var byteOffset)
            ? byteOffset.GetInt32()
            : 0;
        var length = bufferView.GetProperty("byteLength").GetInt32();
        var pngBytes = binBytes.AsSpan(offset, length).ToArray();
        using var png = Image.Load<Rgba32>(pngBytes);
        return png[0, 0];
    }

    private static (byte[] Json, byte[] Bin) ReadGlbChunks(string glbPath)
    {
        using var stream = File.OpenRead(glbPath);
        using var reader = new BinaryReader(stream);
        Assert.Equal(0x46546C67u, reader.ReadUInt32());
        _ = reader.ReadUInt32();
        _ = reader.ReadUInt32();

        var jsonLength = reader.ReadUInt32();
        Assert.Equal(0x4E4F534Au, reader.ReadUInt32());
        var jsonBytes = reader.ReadBytes(checked((int)jsonLength));

        var binLength = reader.ReadUInt32();
        Assert.Equal(0x004E4942u, reader.ReadUInt32());
        var binBytes = reader.ReadBytes(checked((int)binLength));
        return (jsonBytes, binBytes);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "NsMtTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, true);
                }
            }
            catch
            {
                // Test cleanup is best-effort.
            }
        }
    }
}
