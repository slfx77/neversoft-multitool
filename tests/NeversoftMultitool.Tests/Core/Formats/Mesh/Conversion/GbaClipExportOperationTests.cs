using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Media.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Exercises real GBA parser and GLB publication while preserving distinct viewer and interchange policies.</summary>
/// <param name="paths">Existing bounded fixture and repository TestOutput locations.</param>
/// <param name="testOutput">Records compact actual Khronos validation results with the test receipt.</param>
public sealed class GbaClipExportOperationTests(TestPaths paths, ITestOutputHelper testOutput)
{
    private const string OriginalStem = "original_character";
    private const string OutputPrefix = "gba-clip-operation-";

    /// <summary>Registered GLB execution preserves Viewer bytes and names while retaining the static Interchange policy.</summary>
    /// <returns>Completion after independently validating both real outputs and the borrowed source lifetime.</returns>
    [CorpusFact]
    public async Task RegisteredGlbPreservesViewerBytesAndStaticInterchangePolicy()
    {
        var validator = GbaGlbExportValidator.Require();
        var (record, rom) = await LoadCharacterAsync();
        using var source = new GbaClipExportTestSource(record, rom);
        var clips = GbaRiderClips.TryList(rom, record);
        Assert.NotNull(clips);
        var staticClip = clips.First(static clip => clip.TickCount > 0 && clip.DistinctFrames == 1 && clip.TrickName is null);
        var original = ParseOriginal(source, 20);
        var (expectedBytes, expectedTriangles) = ModelExportService.BuildGlbBytes(original);
        Assert.NotNull(expectedBytes);
        var directory = CreateOutputDirectory();
        var viewerOutput = Path.Combine(directory, "registered__Kickflip__20.glb");
        var staticOutput = Path.Combine(directory, $"registered_static__anim_{staticClip.Index}.glb");
        var registry = new CapabilityRegistry();
        GbaClipExportOperations.Register(registry, new GbaClipExportOperation());
        var publications = new List<MeshExportResult>();
        Action<MeshExportResult> onPublished = publications.Add;
        var request = new GbaClipExportRequest(source, source.EntryName, OriginalStem, 20, directory,
            "registered", MeshOutputFormat.Glb, GltfExportIntent.Viewer);
        try
        {
            var viewed = await registry.ExecuteAsync<GbaClipExportOperationRequest, GbaClipExportResult>(
                "model.export.gba-clip.glb", new(request, onPublished), TestContext.Current.CancellationToken);

            Assert.Null(viewed.SkipReason);
            Assert.Same(viewed.Export, Assert.Single(publications));
            Assert.Equal(viewerOutput, Assert.Single(viewed.Export.OutputPaths));
            Assert.Equal(expectedTriangles, viewed.Export.Triangles);
            var viewerBytes = await File.ReadAllBytesAsync(viewerOutput, TestContext.Current.CancellationToken);
            Assert.Equal(expectedBytes, viewerBytes);
            AssertAnimatedGeometry(ReadGlb(viewerBytes));

            var staticRequest = request with { ClipIndex = staticClip.Index, OutputStem = "registered_static" };
            var skipped = await registry.ExecuteAsync<GbaClipExportOperationRequest, GbaClipExportResult>(
                "model.export.gba-clip.glb", new(staticRequest, onPublished), TestContext.Current.CancellationToken);
            Assert.Equal("The selected GBA animation clip did not decode.", skipped.SkipReason);
            Assert.Empty(skipped.Export.OutputPaths);
            Assert.Single(publications);
            Assert.False(File.Exists(staticOutput));

            var exported = await registry.ExecuteAsync<GbaClipExportOperationRequest, GbaClipExportResult>(
                "model.export.gba-clip.glb", new(staticRequest with { Intent = GltfExportIntent.Interchange }, onPublished),
                TestContext.Current.CancellationToken);
            Assert.Null(exported.SkipReason);
            Assert.Equal(staticOutput, Assert.Single(exported.Export.OutputPaths));
            Assert.Same(exported.Export, publications[1]);
            var staticModel = ReadGlb(await File.ReadAllBytesAsync(staticOutput, TestContext.Current.CancellationToken));
            Assert.Empty(staticModel.LogicalAnimations);
            Assert.Empty(staticModel.LogicalSkins);
            Assert.Equal(234, exported.Export.Triangles);
            Assert.Equal(234, staticModel.LogicalMeshes.SelectMany(static mesh => mesh.Primitives)
                .Sum(static primitive => primitive.GetTriangleIndices().Count()));
            Assert.All(staticModel.LogicalMeshes.SelectMany(static mesh => mesh.Primitives),
                static primitive => Assert.Equal(0, primitive.MorphTargetsCount));
            Assert.Equal(2, Directory.GetFiles(directory).Length);
            Assert.False(source.Disposed);
            Assert.True(source.PrimaryReads > 0);
            Assert.True(source.CompanionReads > 0);
            await GbaGlbExportValidator.ValidateAsync(validator, viewerOutput, testOutput);
            await GbaGlbExportValidator.ValidateAsync(validator, staticOutput, testOutput);
        }
        finally
        {
            RemoveOwnedOutputs(directory, viewerOutput, staticOutput);
        }
    }

    /// <summary>The registered combined writer preserves the original observer and confirmed GLB before a borrowed second writer fails.</summary>
    /// <param name="cancelSecondWriter">Whether the original second-writer interruption cancels its caller token.</param>
    /// <returns>Completion after validating retained real geometry, publication order and original failure identity.</returns>
    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisteredBothPreservesPublicationBeforeSecondWriterFailure(bool cancelSecondWriter)
    {
        var validator = GbaGlbExportValidator.Require();
        var (record, rom) = await LoadCharacterAsync();
        using var source = new GbaClipExportTestSource(record, rom);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var directory = CreateOutputDirectory();
        var output = Path.Combine(directory, "registered_both__Kickflip__20.glb");
        Exception expected = cancelSecondWriter
            ? new OperationCanceledException("Registered second writer canceled after publication.", cancellation.Token)
            : new IOException("Registered second writer failed after publication.");
        var publications = new List<MeshExportResult>();
        Action<MeshExportResult> onPublished = publications.Add;
        ModelDocument? writtenDocument = null;
        MeshExportRequest? writtenRequest = null;
        var first = new ModelExportTestExporter((document, request) =>
        {
            Assert.Equal(OriginalStem, document.Name);
            Assert.Equal("registered_both__Kickflip__20", request.OutputStem);
            Assert.Equal(cancellation.Token, request.CancellationToken);
            Assert.False(source.Disposed);
            writtenDocument = document;
            writtenRequest = request;
            return new GltfModelExporter().Export(document, request);
        });
        var second = new ModelExportTestExporter((document, request) =>
        {
            Assert.Same(writtenDocument, document);
            Assert.Same(writtenRequest, request);
            Assert.Equal(output, Assert.Single(Assert.Single(publications).OutputPaths));
            Assert.False(source.Disposed);
            if (cancelSecondWriter)
            {
                cancellation.Cancel(); // The synchronous writer cancels before throwing on its own stack.
            }
            throw expected;
        });
        var operation = new GbaClipExportOperation(
            static (_, _, _) => throw new InvalidOperationException("Interchange must use the borrowed model writers."),
            (document, request, observer) =>
            {
                Assert.Same(onPublished, observer);
                return ModelExportService.Export(document, request, observer, first, second);
            });
        var registry = new CapabilityRegistry();
        GbaClipExportOperations.Register(registry, operation);
        var clip = new GbaClipExportRequest(source, source.EntryName, OriginalStem, 20, directory,
            "registered_both", MeshOutputFormat.Both, GltfExportIntent.Interchange);
        try
        {
            var failure = await Assert.ThrowsAnyAsync<Exception>(() =>
                registry.ExecuteAsync<GbaClipExportOperationRequest, GbaClipExportResult>(
                    "model.export.gba-clip.both", new(clip, onPublished), cancellation.Token));

            Assert.Same(expected, failure);
            if (cancelSecondWriter)
            {
                Assert.Equal(cancellation.Token, Assert.IsAssignableFrom<OperationCanceledException>(failure).CancellationToken);
            }
            var publication = Assert.Single(publications);
            Assert.Equal(234, publication.Triangles);
            Assert.Equal(output, Assert.Single(Directory.GetFiles(directory)));
            AssertAnimatedGeometry(ReadGlb(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken)));
            Assert.False(source.Disposed);
            await GbaGlbExportValidator.ValidateAsync(validator, output, testOutput);
        }
        finally
        {
            RemoveOwnedOutputs(directory, output);
        }
    }

    /// <summary>Registered item cancellation reaches neither its original record nor ROM companion or publication observer.</summary>
    /// <returns>Completion after preserving the exact canceled caller token and borrowed source ownership.</returns>
    [Fact]
    public async Task RegisteredItemPreCancellationReadsNoSourceOrCompanion()
    {
        using var source = new GbaClipExportTestSource([], []);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var directory = CreateOutputDirectory();
        var registry = new CapabilityRegistry();
        GbaClipExportOperations.Register(registry);
        var publications = new List<MeshExportResult>();
        var clip = new GbaClipExportRequest(source, source.EntryName, OriginalStem, 20, directory,
            "unpublished", MeshOutputFormat.Glb, GltfExportIntent.Viewer);
        try
        {
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                registry.ExecuteAsync<GbaClipExportOperationRequest, GbaClipExportResult>(
                    "model.export.gba-clip.glb", new(clip, publications.Add), cancellation.Token));

            Assert.Equal(cancellation.Token, failure.CancellationToken);
            Assert.Empty(publications);
            Assert.Equal(0, source.PrimaryReads);
            Assert.Equal(0, source.CompanionReads);
            Assert.False(source.Disposed);
            Assert.Empty(Directory.GetFiles(directory));
        }
        finally
        {
            RemoveOwnedOutputs(directory);
        }
    }

    /// <summary>The GUI path writes the original Viewer graph under the exact sanitized clip suffix.</summary>
    /// <returns>Completion after parsing the real GLB and retiring only this test's output.</returns>
    [CorpusFact]
    public async Task ViewerPreservesLegacyBytesSanitizedNameAndMorphGeometry()
    {
        var validator = GbaGlbExportValidator.Require();
        var (record, rom) = await LoadCharacterAsync();
        using var source = new GbaClipExportTestSource(record, rom);
        var directory = CreateOutputDirectory();
        var output = Path.Combine(directory, "picked_model__Kickflip__20.glb");
        try
        {
            var original = ParseOriginal(source, 20);
            var (expectedBytes, expectedTriangles) = ModelExportService.BuildGlbBytes(original);
            Assert.NotNull(expectedBytes);
            Assert.Equal(234, expectedTriangles);

            var result = await new GbaClipExportOperation().ExecuteAsync(new GbaClipExportRequest(
                source, source.EntryName, OriginalStem, 20, directory, "picked_model",
                MeshOutputFormat.Glb, GltfExportIntent.Viewer), TestContext.Current.CancellationToken);

            Assert.Null(result.SkipReason);
            Assert.Equal(output, Assert.Single(result.Export.OutputPaths));
            Assert.Equal(234, result.Export.Triangles);
            var actualBytes = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
            Assert.Equal(expectedBytes, actualBytes);
            AssertAnimatedGeometry(ReadGlb(actualBytes));
            Assert.Equal(output, Assert.Single(Directory.GetFiles(directory)));
            Assert.False(source.Disposed);
            Assert.True(source.PrimaryReads > 0);
            Assert.True(source.CompanionReads > 0);
            await GbaGlbExportValidator.ValidateAsync(validator, output, testOutput);
        }
        finally
        {
            RemoveOwnedOutputs(directory, output);
        }
    }

    /// <summary>The CLI writer retains its metadata and import stem while an independent export stem changes only the destination.</summary>
    /// <returns>Completion after comparing real Interchange publications with the original writer.</returns>
    [CorpusFact]
    public async Task InterchangePreservesOriginalWriterAndIndependentOutputStem()
    {
        var validator = GbaGlbExportValidator.Require();
        var (record, rom) = await LoadCharacterAsync();
        using var source = new GbaClipExportTestSource(record, rom);
        var directory = CreateOutputDirectory();
        var oraclePath = Path.Combine(directory, "legacy_interchange.glb");
        var renamedPath = Path.Combine(directory, "renamed_output__Kickflip__20.glb");
        var originalPath = Path.Combine(directory, OriginalStem + "__Kickflip__20.glb");
        try
        {
            var document = ParseOriginal(source, 20);
            Assert.Equal(OriginalStem, document.Name);
            var expected = ModelExportService.Export(document, new MeshExportRequest
            {
                OutputDirectory = directory,
                OutputStem = "legacy_interchange",
                Format = MeshOutputFormat.Glb,
                CancellationToken = TestContext.Current.CancellationToken
            });
            Assert.Equal(oraclePath, Assert.Single(expected.OutputPaths));
            var operation = new GbaClipExportOperation();
            var request = new GbaClipExportRequest(source, source.EntryName, OriginalStem, 20,
                directory, "renamed_output", MeshOutputFormat.Glb, GltfExportIntent.Interchange);

            var renamed = await operation.ExecuteAsync(request, TestContext.Current.CancellationToken);
            var original = await operation.ExecuteAsync(request with { OutputStem = null },
                TestContext.Current.CancellationToken);

            Assert.Null(renamed.SkipReason);
            Assert.Null(original.SkipReason);
            Assert.Equal(renamedPath, Assert.Single(renamed.Export.OutputPaths));
            Assert.Equal(originalPath, Assert.Single(original.Export.OutputPaths));
            Assert.Equal(expected.Triangles, renamed.Export.Triangles);
            Assert.Equal(expected.MaterialCount, renamed.Export.MaterialCount);
            Assert.Equal(expected.TextureCount, renamed.Export.TextureCount);
            var expectedBytes = await File.ReadAllBytesAsync(oraclePath, TestContext.Current.CancellationToken);
            var renamedBytes = await File.ReadAllBytesAsync(renamedPath, TestContext.Current.CancellationToken);
            Assert.Equal(expectedBytes, renamedBytes);
            Assert.Equal(expectedBytes,
                await File.ReadAllBytesAsync(originalPath, TestContext.Current.CancellationToken));
            AssertAnimatedGeometry(ReadGlb(renamedBytes));
            Assert.False(source.Disposed);
            await GbaGlbExportValidator.ValidateAsync(validator, renamedPath, testOutput);
            await GbaGlbExportValidator.ValidateAsync(validator, originalPath, testOutput);
            await GbaGlbExportValidator.ValidateAsync(validator, oraclePath, testOutput);
        }
        finally
        {
            RemoveOwnedOutputs(directory, oraclePath, renamedPath, originalPath);
        }
    }

    /// <summary>A real playable base-pose clip is skipped by Viewer but remains a named static Interchange export.</summary>
    /// <returns>Completion after checking both policies without inventing animation for the static pose.</returns>
    [CorpusFact]
    public async Task PlayableBasePoseIsViewerSkipAndInterchangeStaticOutput()
    {
        var validator = GbaGlbExportValidator.Require();
        var (record, rom) = await LoadCharacterAsync();
        using var source = new GbaClipExportTestSource(record, rom);
        var clips = GbaRiderClips.TryList(rom, record);
        Assert.NotNull(clips);
        var clip = clips.First(static entry => entry.TickCount > 0 && entry.DistinctFrames == 1 && entry.TrickName is null);
        var original = ParseOriginal(source, clip.Index);
        Assert.Empty(original.Animations);
        Assert.Equal(234, original.TriangleCount);
        var directory = CreateOutputDirectory();
        var output = Path.Combine(directory, $"static_clip__anim_{clip.Index}.glb");
        try
        {
            var operation = new GbaClipExportOperation();
            var request = new GbaClipExportRequest(source, source.EntryName, OriginalStem, clip.Index,
                directory, "static_clip", MeshOutputFormat.Glb, GltfExportIntent.Viewer);

            var skipped = await operation.ExecuteAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal("The selected GBA animation clip did not decode.", skipped.SkipReason);
            Assert.Empty(skipped.Export.OutputPaths);
            Assert.Empty(Directory.GetFiles(directory));

            var exported = await operation.ExecuteAsync(request with { Intent = GltfExportIntent.Interchange },
                TestContext.Current.CancellationToken);
            Assert.Null(exported.SkipReason);
            Assert.Equal(output, Assert.Single(exported.Export.OutputPaths));
            Assert.Equal(234, exported.Export.Triangles);
            var model = ReadGlb(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
            Assert.Empty(model.LogicalAnimations);
            Assert.Empty(model.LogicalSkins);
            Assert.Equal(234, model.LogicalMeshes.SelectMany(static mesh => mesh.Primitives)
                .Sum(static primitive => primitive.GetTriangleIndices().Count()));
            Assert.All(model.LogicalMeshes.SelectMany(static mesh => mesh.Primitives),
                static primitive => Assert.Equal(0, primitive.MorphTargetsCount));
            Assert.False(source.Disposed);
            await GbaGlbExportValidator.ValidateAsync(validator, output, testOutput);
        }
        finally
        {
            RemoveOwnedOutputs(directory, output);
        }
    }

    /// <summary>A failed partial staged write preserves the prior destination and propagates the original writer failure.</summary>
    /// <returns>Completion after the actual shared stage retires without taking ownership of the character source.</returns>
    [CorpusFact]
    public async Task PartialStagedWriteFailurePreservesPriorOutputAndOriginalError()
    {
        var (record, rom) = await LoadCharacterAsync();
        using var source = new GbaClipExportTestSource(record, rom);
        var directory = CreateOutputDirectory();
        var output = Path.Combine(directory, "picked_model__Kickflip__20.glb");
        var previous = "original destination before failed publication"u8.ToArray();
        var expected = new IOException("The staged Viewer writer failed after its first bytes.");
        var token = TestContext.Current.CancellationToken;
        var publications = new List<MeshExportResult>();
        try
        {
            await File.WriteAllBytesAsync(output, previous, token);
            var operation = new GbaClipExportOperation(async (destination, bytes, cancellationToken) =>
            {
                Assert.Equal(output, destination);
                Assert.Equal(token, cancellationToken);
                Assert.True(bytes.Length > 128);
                await StagedStreamExport.WriteGeneratedAsync(destination, async (stage, writeToken) =>
                {
                    await stage.WriteAsync(bytes[..128], writeToken);
                    throw expected;
                }, overwrite: true, cancellationToken: cancellationToken);
            });

            var failure = await Assert.ThrowsAsync<IOException>(() => operation.ExecuteAsync(
                new GbaClipExportRequest(source, source.EntryName, OriginalStem, 20, directory,
                    "picked_model", MeshOutputFormat.Glb, GltfExportIntent.Viewer), publications.Add, token));

            Assert.Same(expected, failure);
            Assert.Empty(publications);
            Assert.Equal(previous, await File.ReadAllBytesAsync(output, token));
            Assert.Equal(output, Assert.Single(Directory.GetFiles(directory)));
            Assert.False(source.Disposed);
            Assert.True(source.PrimaryReads > 0);
            Assert.True(source.CompanionReads > 0);
        }
        finally
        {
            RemoveOwnedOutputs(directory, output);
        }
    }

    /// <summary>Cancellation between staged writes drains the producer and retains the prior file and caller-owned source.</summary>
    /// <returns>Completion after observing cancellation with the exact job token and removal of the unfinished stage.</returns>
    [CorpusFact]
    public async Task CancellationDuringStagedWritePreservesPriorOutputAndDrainsProducer()
    {
        var (record, rom) = await LoadCharacterAsync();
        using var source = new GbaClipExportTestSource(record, rom);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var directory = CreateOutputDirectory();
        var output = Path.Combine(directory, "picked_model__Kickflip__20.glb");
        var previous = "original destination before canceled publication"u8.ToArray();
        Task<GbaClipExportResult>? action = null;
        try
        {
            await File.WriteAllBytesAsync(output, previous, TestContext.Current.CancellationToken);
            var operation = new GbaClipExportOperation(async (destination, bytes, cancellationToken) =>
            {
                Assert.Equal(output, destination);
                Assert.Equal(cancellation.Token, cancellationToken);
                Assert.True(bytes.Length > 128);
                await StagedStreamExport.WriteGeneratedAsync(destination, async (stage, writeToken) =>
                {
                    await stage.WriteAsync(bytes[..128], writeToken);
                    entered.SetResult();
                    // The test releases this barrier even on failure; the canceled job must still drain its producer.
                    await resume.Task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
                    writeToken.ThrowIfCancellationRequested();
                    await stage.WriteAsync(bytes[128..], writeToken);
                }, overwrite: true, cancellationToken: cancellationToken);
            });
            action = operation.ExecuteAsync(new GbaClipExportRequest(source, source.EntryName, OriginalStem,
                20, directory, "picked_model", MeshOutputFormat.Glb, GltfExportIntent.Viewer), cancellation.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
            Assert.False(action.IsCompleted);
            Assert.Equal(previous, await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
            await cancellation.CancelAsync();
            resume.SetResult();

            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                action.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken));

            Assert.Equal(cancellation.Token, failure.CancellationToken);
            Assert.True(action.IsCompleted);
            Assert.Equal(previous, await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));
            Assert.Equal(output, Assert.Single(Directory.GetFiles(directory)));
            Assert.False(source.Disposed);
        }
        finally
        {
            await cancellation.CancelAsync();
            resume.TrySetResult();
            try
            {
                if (action is not null)
                {
                    try
                    {
                        // Cleanup must observe the admitted producer even if the test's own token was canceled.
                        await action.WaitAsync(TimeSpan.FromSeconds(60), CancellationToken.None);
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                        // Cancellation is asserted above; its settled task is also the proof that the stage drained.
                    }
                }
            }
            finally
            {
                RemoveOwnedOutputs(directory, output);
            }
        }
    }

    /// <summary>Cancellation after actual publication retains the confirmed Viewer result and byte-identical valid GLB.</summary>
    /// <returns>Completion after independent geometry and Khronos checks on the committed output.</returns>
    [CorpusFact]
    public async Task CancellationAfterPublicationRetainsConfirmedViewerResult()
    {
        var validator = GbaGlbExportValidator.Require();
        var (record, rom) = await LoadCharacterAsync();
        using var source = new GbaClipExportTestSource(record, rom);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var directory = CreateOutputDirectory();
        var output = Path.Combine(directory, "picked_model__Kickflip__20.glb");
        var publications = new List<MeshExportResult>();
        try
        {
            var (expectedBytes, expectedTriangles) = ModelExportService.BuildGlbBytes(ParseOriginal(source, 20));
            Assert.NotNull(expectedBytes);
            Assert.Equal(234, expectedTriangles);
            await File.WriteAllBytesAsync(output, "previous output must be replaced"u8.ToArray(),
                TestContext.Current.CancellationToken);
            var operation = new GbaClipExportOperation(async (destination, bytes, cancellationToken) =>
            {
                Assert.Equal(output, destination);
                Assert.Equal(cancellation.Token, cancellationToken);
                var publication = await StagedStreamExport.WriteGeneratedAsync(destination,
                    async (stage, writeToken) => await stage.WriteAsync(bytes, writeToken),
                    overwrite: true, cancellationToken: cancellationToken);
                Assert.Equal((long)expectedBytes.Length, publication.BytesWritten);
                await cancellation.CancelAsync();
            });

            var result = await operation.ExecuteAsync(new GbaClipExportRequest(source, source.EntryName,
                OriginalStem, 20, directory, "picked_model", MeshOutputFormat.Glb, GltfExportIntent.Viewer),
                publications.Add, cancellation.Token);

            Assert.True(cancellation.IsCancellationRequested);
            Assert.Null(result.SkipReason);
            Assert.Same(result.Export, Assert.Single(publications));
            Assert.Equal(output, Assert.Single(result.Export.OutputPaths));
            Assert.Equal(234, result.Export.Triangles);
            var actualBytes = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
            Assert.Equal(expectedBytes, actualBytes);
            AssertAnimatedGeometry(ReadGlb(actualBytes));
            Assert.Equal(output, Assert.Single(Directory.GetFiles(directory)));
            Assert.False(source.Disposed);
            await GbaGlbExportValidator.ValidateAsync(validator, output, testOutput);
        }
        finally
        {
            RemoveOwnedOutputs(directory, output);
        }
    }

    /// <summary>Pre-admission cancellation reaches neither the original source nor its companion and leaves ownership with the caller.</summary>
    /// <returns>Completion after observing the exact original canceled token.</returns>
    [Fact]
    public async Task CancellationBeforeAdmissionDoesNotReadOrRetireSource()
    {
        using var source = new GbaClipExportTestSource([], []);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var directory = CreateOutputDirectory();
        var publications = new List<MeshExportResult>();
        try
        {
            var request = new GbaClipExportRequest(source, source.EntryName, OriginalStem, 20,
                directory, "canceled", MeshOutputFormat.Glb, GltfExportIntent.Viewer);
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new GbaClipExportOperation().ExecuteAsync(request, publications.Add, cancellation.Token));

            Assert.Equal(cancellation.Token, failure.CancellationToken);
            Assert.Empty(publications);
            Assert.Equal(0, source.PrimaryReads);
            Assert.Equal(0, source.CompanionReads);
            Assert.False(source.Disposed);
            Assert.Empty(Directory.GetFiles(directory));
        }
        finally
        {
            RemoveOwnedOutputs(directory);
        }
    }

    /// <summary>A completed real GBA GLB is reported before a borrowed Blender writer fails, retaining the original exception.</summary>
    /// <returns>Completion after independently reading and validating the retained GLB and its source ownership.</returns>
    [CorpusFact]
    public Task InterchangeObservesRealGlbBeforeOriginalSecondWriterFailure() =>
        AssertInterchangeSecondWriterFailureAsync(cancelSecondWriter: false);

    /// <summary>A second writer's cancellation keeps the confirmed GBA GLB and propagates its exact original token.</summary>
    /// <returns>Completion after checking the retained publication without consuming the canceled writer token.</returns>
    [CorpusFact]
    public Task InterchangeObservesRealGlbBeforeOriginalSecondWriterCancellation() =>
        AssertInterchangeSecondWriterFailureAsync(cancelSecondWriter: true);

    /// <summary>A first writer failure reports no output, never enters the second writer and leaves the source with its caller.</summary>
    /// <returns>Completion after preserving the exact original writer exception and empty publication accounting.</returns>
    [CorpusFact]
    public async Task InterchangeFirstWriterFailureDoesNotReportPublicationOrEnterSecondWriter()
    {
        var (record, rom) = await LoadCharacterAsync();
        using var source = new GbaClipExportTestSource(record, rom);
        var directory = CreateOutputDirectory();
        var expected = new IOException("The first GBA clip writer failed before publication.");
        var token = TestContext.Current.CancellationToken;
        var publications = new List<MeshExportResult>();
        var secondWriterCalls = 0;
        Action<MeshExportResult> onPublished = publications.Add;
        var first = new ModelExportTestExporter((document, request) =>
        {
            Assert.Equal(OriginalStem, document.Name);
            Assert.Equal("picked_model__Kickflip__20", request.OutputStem);
            Assert.Equal(token, request.CancellationToken);
            Assert.False(source.Disposed);
            throw expected;
        });
        var second = new ModelExportTestExporter((_, _) =>
        {
            secondWriterCalls++;
            throw new InvalidOperationException("The second writer must not run after the first writer fails.");
        });
        var operation = new GbaClipExportOperation(
            static (_, _, _) => throw new InvalidOperationException("Interchange must use the existing model writers."),
            (document, request, observer) =>
            {
                Assert.Same(onPublished, observer);
                return ModelExportService.Export(document, request, observer, first, second);
            });
        try
        {
            var failure = await Assert.ThrowsAsync<IOException>(() => operation.ExecuteAsync(
                new GbaClipExportRequest(source, source.EntryName, OriginalStem, 20, directory,
                    "picked_model", MeshOutputFormat.Both, GltfExportIntent.Interchange), onPublished, token));

            Assert.Same(expected, failure);
            Assert.Empty(publications);
            Assert.Equal(0, secondWriterCalls);
            Assert.Empty(Directory.GetFiles(directory));
            Assert.False(source.Disposed);
            Assert.True(source.PrimaryReads > 0);
            Assert.True(source.CompanionReads > 0);
        }
        finally
        {
            RemoveOwnedOutputs(directory);
        }
    }

    /// <summary>Exercises the real service and GLB writer while injecting only the second writer's original failure.</summary>
    /// <param name="cancelSecondWriter">Whether the borrowed second writer cancels the unchanged operation token.</param>
    /// <returns>Completion after validating the published clip and unchanged metadata, observer and source lifetime.</returns>
    private async Task AssertInterchangeSecondWriterFailureAsync(bool cancelSecondWriter)
    {
        var validator = GbaGlbExportValidator.Require();
        var (record, rom) = await LoadCharacterAsync();
        using var source = new GbaClipExportTestSource(record, rom);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var directory = CreateOutputDirectory();
        var output = Path.Combine(directory, "picked_model__Kickflip__20.glb");
        Exception expected = cancelSecondWriter
            ? new OperationCanceledException("The second GBA clip writer canceled after GLB publication.", cancellation.Token)
            : new IOException("The second GBA clip writer failed after GLB publication.");
        var publications = new List<MeshExportResult>();
        Action<MeshExportResult> onPublished = publications.Add;
        MeshExportResult? firstResult = null;
        ModelDocument? firstDocument = null;
        MeshExportRequest? firstRequest = null;
        var first = new ModelExportTestExporter((document, request) =>
        {
            Assert.Equal(OriginalStem, document.Name);
            Assert.Equal(ModelSourceKind.GbaModel, document.SourceKind);
            Assert.Equal("Kickflip (20)", Assert.Single(document.Animations).Name);
            Assert.Equal("picked_model__Kickflip__20", request.OutputStem);
            Assert.Equal(MeshOutputFormat.Both, request.Format);
            Assert.Equal(cancellation.Token, request.CancellationToken);
            Assert.False(source.Disposed);
            firstDocument = document;
            firstRequest = request;
            firstResult = new GltfModelExporter().Export(document, request);
            return firstResult;
        });
        var second = new ModelExportTestExporter((document, request) =>
        {
            Assert.Same(firstDocument, document);
            Assert.Same(firstRequest, request);
            Assert.Same(firstResult, Assert.Single(publications));
            Assert.Equal(output, Assert.Single(publications[0].OutputPaths));
            Assert.Equal(output, Assert.Single(Directory.GetFiles(directory)));
            Assert.False(source.Disposed);
            if (cancelSecondWriter)
            {
                cancellation.Cancel(); // A synchronous borrowed writer cancels on its own stack.
            }
            throw expected;
        });
        var operation = new GbaClipExportOperation(
            static (_, _, _) => throw new InvalidOperationException("Interchange must use the existing model writers."),
            (document, request, observer) =>
            {
                Assert.Same(onPublished, observer);
                return ModelExportService.Export(document, request, observer, first, second);
            });
        try
        {
            var failure = await Record.ExceptionAsync(() => operation.ExecuteAsync(
                new GbaClipExportRequest(source, source.EntryName, OriginalStem, 20, directory,
                    "picked_model", MeshOutputFormat.Both, GltfExportIntent.Interchange), onPublished, cancellation.Token));

            Assert.Same(expected, failure);
            if (cancelSecondWriter)
            {
                Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(failure).CancellationToken);
            }
            Assert.NotNull(firstResult);
            var publication = Assert.Single(publications);
            Assert.Same(firstResult, publication);
            Assert.Equal(output, Assert.Single(publication.OutputPaths));
            Assert.Equal(234, publication.Triangles);
            Assert.Equal(firstResult.MaterialCount, publication.MaterialCount);
            Assert.Equal(firstResult.TextureCount, publication.TextureCount);
            Assert.Equal(firstResult.Warnings, publication.Warnings);
            Assert.Equal(output, Assert.Single(Directory.GetFiles(directory)));
            AssertAnimatedGeometry(ReadGlb(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken)));
            Assert.False(source.Disposed);
            Assert.True(source.PrimaryReads > 0);
            Assert.True(source.CompanionReads > 0);
            await GbaGlbExportValidator.ValidateAsync(validator, output, testOutput);
        }
        finally
        {
            RemoveOwnedOutputs(directory, output);
        }
    }

    /// <summary>Reads only the existing named THPS2 fixture and carves Spider-Man's original record in memory.</summary>
    /// <returns>The small character record and original ROM; neither is copied to the output directory.</returns>
    private async Task<(byte[] Record, byte[] Rom)> LoadCharacterAsync()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)",
            "Tony Hawk's Pro Skater 2 (USA, Europe).gba");
        Assert.SkipWhen(path is null, "THPS2 GBA ROM sample not available");
        Assert.InRange(new FileInfo(path).Length, 1, 32L * 1024 * 1024);
        var rom = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        var model = GbaSkaterModel.TryLocate(rom);
        Assert.NotNull(model);
        var record = rom.AsSpan(model.CharacterTableOffset + 13 * GbaSkaterModel.CharacterRecordSize,
            GbaSkaterModel.CharacterRecordSize).ToArray();
        return (record, rom);
    }

    /// <summary>Uses the pre-extraction parser request as the writer oracle, independently of the new operation.</summary>
    /// <param name="source">The borrowed original character and companion.</param>
    /// <param name="clipIndex">One exact clip from the existing fixture.</param>
    /// <returns>The original single-clip document, including static-pose fallback.</returns>
    private static ModelDocument ParseOriginal(GbaClipExportTestSource source, int clipIndex) =>
        new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = OriginalStem,
            SourceKind = ModelSourceKind.GbaModel,
            GbaAnimationIndices = [clipIndex]
        });

    /// <summary>Parses actual GLB bytes without transferring the output file or source lifetime.</summary>
    /// <param name="bytes">The complete published payload.</param>
    /// <returns>The independently parsed glTF document.</returns>
    private static ModelRoot ReadGlb(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        return ModelRoot.ReadGLB(stream);
    }

    /// <summary>Checks the fixture's known triangle count, authored clip and morph-only representation.</summary>
    /// <param name="model">The independently parsed real output.</param>
    private static void AssertAnimatedGeometry(ModelRoot model)
    {
        Assert.Equal("Kickflip (20)", Assert.Single(model.LogicalAnimations).Name);
        Assert.Empty(model.LogicalSkins);
        Assert.Equal(234, model.LogicalMeshes.SelectMany(static mesh => mesh.Primitives)
            .Sum(static primitive => primitive.GetTriangleIndices().Count()));
        Assert.All(model.LogicalMeshes.SelectMany(static mesh => mesh.Primitives), static primitive =>
        {
            Assert.True(primitive.MorphTargetsCount > 0);
            Assert.Null(primitive.GetVertexAccessor("JOINTS_0"));
        });
    }

    /// <summary>Creates a unique child of the repository's existing TestOutput directory.</summary>
    /// <returns>An empty directory owned only by this test invocation.</returns>
    private string CreateOutputDirectory()
    {
        Assert.NotNull(paths.TestOutputDir);
        var directory = Path.Combine(paths.TestOutputDir, OutputPrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>Removes only explicit test-created files and then the exact empty owned directory, without recursive cleanup.</summary>
    /// <param name="directory">The unique TestOutput child created by this invocation.</param>
    /// <param name="outputs">Known paths reserved before invoking the writer.</param>
    private void RemoveOwnedOutputs(string directory, params string[] outputs)
    {
        var absolute = Path.GetFullPath(directory);
        Assert.NotNull(paths.TestOutputDir);
        Assert.Equal(Path.GetFullPath(paths.TestOutputDir), Path.GetDirectoryName(absolute));
        Assert.StartsWith(OutputPrefix, Path.GetFileName(absolute));
        foreach (var output in outputs)
        {
            Assert.Equal(absolute, Path.GetDirectoryName(Path.GetFullPath(output)));
            File.Delete(output);
        }
        Directory.Delete(absolute, recursive: false);
    }
}
