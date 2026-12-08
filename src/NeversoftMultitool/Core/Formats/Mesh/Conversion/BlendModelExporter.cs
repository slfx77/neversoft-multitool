using System.Diagnostics;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Uses the shared Blender writer for admitted DDM and retains game-specific packages for other sources.</summary>
public sealed class BlendModelExporter : IModelExporter
{
    /// <summary>An optional borrowed legacy runner; null selects production shared admission before compatibility export.</summary>
    private readonly Action<string, string, ModelDocument, string, CancellationToken>? _runHelper;

    /// <summary>Adapts only source-complete static DDM to the maintained shared Blender writer.</summary>
    private readonly SharedDdmBlendExporter _sharedDdmExporter = new();

    /// <summary>Uses existing helper discovery, shared DDM admission and the game-specific compatibility importer.</summary>
    public BlendModelExporter()
    {
    }

    /// <summary>Captures a borrowed helper runner for output and retirement validation.</summary>
    /// <param name="runHelper">Runner that returns only after its helper retires, or records pending retirement on failure.</param>
    /// <exception cref="ArgumentNullException">The runner is null.</exception>
    internal BlendModelExporter(
        Action<string, string, ModelDocument, string, CancellationToken> runHelper)
    {
        _runHelper = runHelper ?? throw new ArgumentNullException(nameof(runHelper));
    }

    /// <summary>Replaces the destination only after the package producer, Blender and both diagnostic pipes retire.</summary>
    /// <param name="document">Borrowed captured geometry, materials, rigs and animation used by the legacy package writer.</param>
    /// <param name="request">Existing output plan, helper selection and cancellation token.</param>
    /// <returns>The original output path and model accounting after confirmed publication.</returns>
    /// <exception cref="InvalidOperationException">The helper is unavailable, fails, or produces no nonempty regular file.</exception>
    /// <exception cref="OperationCanceledException">Cancellation occurs before publication.</exception>
    /// <exception cref="Exception">Writing or retirement fails; pending ownership is retained in the original exception.</exception>
    public MeshExportResult Export(ModelDocument document, MeshExportRequest request)
    {
        request.CancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(request.OutputDirectory);

        var helperPath = BlenderLocator.Resolve(request.BlenderHelperPath, out var failureReason)
                         ?? throw new InvalidOperationException(failureReason);
        if (_runHelper is null && _sharedDdmExporter.TryExport(document, request, helperPath, out var sharedResult))
        {
            return sharedResult;
        }

        // What the package holds: the same document unless member groups hide content. Choosing it here
        // refuses an unsupported selection before Blender starts, and the writer's own Select returns it as is.
        var written = BlendPackageSelection.Select(document);
        var scriptPath = ResolveScriptPath()
                         ?? throw new InvalidOperationException(
                             "Blender export script was not found. Expected BlenderExporter/import_package.py next to the app.");

        var stem = request.OutputStem ?? document.Name;
        var outputPath = Path.Combine(request.OutputDirectory, stem + ".blend");
        TransactionalOutputFile.WriteTransactionallyOwned(outputPath, request.ProtectedSourcePaths, stagedOutputPath =>
        {
            try
            {
                (_runHelper ?? RunHelper)(helperPath, scriptPath, written, stagedOutputPath, request.CancellationToken);
            }
            catch (Exception failure) when (failure.Data[StreamingMediaProcess.RetirementDataKey] is not IAsyncDisposable)
            {
                // Ordinary runner failures have already retired their writer. Preserve legacy directory/link
                // cleanup here; a marked live writer instead transfers this exact stage to the transaction.
                TryDeleteStagedOutput(stagedOutputPath);
                throw;
            }
            if (!IsNonEmptyRegularFile(stagedOutputPath))
            {
                // The helper has retired before rejecting an unexpected directory or link at this exact stage.
                TryDeleteStagedOutput(stagedOutputPath);
                throw new InvalidOperationException(
                    "Blender export helper completed successfully but did not produce a non-empty .blend file.");
            }
        }, temporaryExtension: ".blend", cancellationToken: request.CancellationToken);

        return new MeshExportResult
        {
            OutputPaths = [outputPath],
            Triangles = written.TriangleCount > 0
                ? written.TriangleCount
                : written.Meshes.SelectMany(static mesh => mesh.Primitives)
                    .Sum(static primitive => primitive.TriangleCount),
            MaterialCount = written.Materials.Count,
            TextureCount = written.Textures.Count
        };
    }

    /// <summary>Rejects missing, empty, directory and linked helper outputs before publication.</summary>
    /// <param name="path">The exact generated stage path.</param>
    /// <returns>True only for a nonempty regular file.</returns>
    /// <exception cref="IOException">The stage cannot be inspected.</exception>
    private static bool IsNonEmptyRegularFile(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        var attributes = File.GetAttributes(path);
        return (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0
               && new FileInfo(path).Length > 0;
    }

    /// <summary>Finds the unchanged application-owned game importer next to the executable.</summary>
    /// <returns>The existing importer path, or null when it is absent.</returns>
    private static string? ResolveScriptPath()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "BlenderExporter", "import_package.py");
        return File.Exists(path) ? path : null;
    }

    /// <summary>Streams the unchanged ZIP through the existing Shared owner with bounded diagnostic capture.</summary>
    /// <param name="helperPath">The discovered Blender executable, passed as a literal filename.</param>
    /// <param name="scriptPath">The unchanged Python importer passed through ArgumentList.</param>
    /// <param name="document">The captured game-specific package input retained through producer retirement.</param>
    /// <param name="blendPath">The exact generated stage named inside the package manifest.</param>
    /// <param name="cancellationToken">The original export token.</param>
    /// <exception cref="InvalidOperationException">Blender returns a nonzero exit code.</exception>
    /// <exception cref="Exception">Production, execution or retirement fails; pending ownership remains retryable.</exception>
    internal static void RunHelper(
        string helperPath,
        string scriptPath,
        ModelDocument document,
        string blendPath,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = helperPath,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 { "--background", "--factory-startup", "--python-exit-code", "1", "--python", scriptPath, "--", "--stdin-zip" })
        {
            startInfo.ArgumentList.Add(argument);
        }

        // Export runs on the workflow worker. The synchronous legacy ZIP serializer gets its own tracked
        // producer task so launch returns promptly and both diagnostic pipes drain under backpressure.
        var result = MediaProcessRunner.RunOwnedWithInputAsync(startInfo,
            (pipe, token) => Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                BlendPackageWriter.Write(document, pipe, blendPath, token);
                token.ThrowIfCancellationRequested();
            }, CancellationToken.None),
            diagnosticName: "Blender export helper", cancellationToken: cancellationToken)
            .GetAwaiter().GetResult();

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "Blender export helper failed with exit code " + result.ExitCode + "." +
                Environment.NewLine + result.StandardOutputText + Environment.NewLine + result.StandardError);
        }
    }

    /// <summary>Removes a rejected helper result only after that helper has retired.</summary>
    /// <param name="path">The exact generated stage, never a requested source or destination path.</param>
    /// <remarks>The owning transaction separately handles ordinary file deletion and failed process retirement.</remarks>
    private static void TryDeleteStagedOutput(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) == 0)
            {
                File.Delete(path);
            }
            else if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                Directory.Delete(path, false);
            }
            else
            {
                Directory.Delete(path, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Staged-output cleanup must not mask the export result.
        }
    }
}
