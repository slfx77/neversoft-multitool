using System.Diagnostics;
using System.Text;
using System.Text.Json;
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

    /// <summary>The GUI path writes the original Viewer graph under the exact sanitized clip suffix.</summary>
    /// <returns>Completion after parsing the real GLB and retiring only this test's output.</returns>
    [CorpusFact]
    public async Task ViewerPreservesLegacyBytesSanitizedNameAndMorphGeometry()
    {
        var validator = RequireValidator();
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
            await AssertKhronosCleanAsync(validator, output);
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
        var validator = RequireValidator();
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
            await AssertKhronosCleanAsync(validator, renamedPath);
            await AssertKhronosCleanAsync(validator, originalPath);
            await AssertKhronosCleanAsync(validator, oraclePath);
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
        var validator = RequireValidator();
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
            await AssertKhronosCleanAsync(validator, output);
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
                    "picked_model", MeshOutputFormat.Glb, GltfExportIntent.Viewer), token));

            Assert.Same(expected, failure);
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
        var validator = RequireValidator();
        var (record, rom) = await LoadCharacterAsync();
        using var source = new GbaClipExportTestSource(record, rom);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var directory = CreateOutputDirectory();
        var output = Path.Combine(directory, "picked_model__Kickflip__20.glb");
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
                cancellation.Token);

            Assert.True(cancellation.IsCancellationRequested);
            Assert.Null(result.SkipReason);
            Assert.Equal(output, Assert.Single(result.Export.OutputPaths));
            Assert.Equal(234, result.Export.Triangles);
            var actualBytes = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
            Assert.Equal(expectedBytes, actualBytes);
            AssertAnimatedGeometry(ReadGlb(actualBytes));
            Assert.Equal(output, Assert.Single(Directory.GetFiles(directory)));
            Assert.False(source.Disposed);
            await AssertKhronosCleanAsync(validator, output);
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
        try
        {
            var request = new GbaClipExportRequest(source, source.EntryName, OriginalStem, 20,
                directory, "canceled", MeshOutputFormat.Glb, GltfExportIntent.Viewer);
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new GbaClipExportOperation().ExecuteAsync(request, cancellation.Token));

            Assert.Equal(cancellation.Token, failure.CancellationToken);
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

    /// <summary>Requires the existing Windows Khronos tool before reading or exporting a corpus fixture.</summary>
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
