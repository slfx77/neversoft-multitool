namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>
///     Source-level pins on the Windows GUI adapter, which is excluded from the
///     portable test target. These are wiring checks, not executed WinUI/MediaPlayer
///     tests; the catalog/session behavior has separate executable coverage.
/// </summary>
public sealed class N64AudioGuiSourceContractTests
{
    [Fact]
    public void RomCandidates_AreFullZ64ImagesWithoutPretendingEveryCandidateIsAudited()
    {
        var n64 = ReadApp("AudioConverterTabN64Operations.cs");
        var candidate = Between(n64, "internal static bool IsN64RomCandidate(",
            "private static N64RomAudioSession RequireN64Session(");
        Assert.Contains("Path.GetExtension(path).Equals(\".z64\", StringComparison.OrdinalIgnoreCase)", candidate);
        Assert.DoesNotContain(".n64", candidate);
        Assert.DoesNotContain(".v64", candidate);
        Assert.DoesNotContain("ReadBytes", candidate);
        Assert.DoesNotContain("ReadAllBytes", candidate);
        Assert.DoesNotContain("N64RomAudioCatalog.Open", candidate);

        var operations = ReadApp("AudioConverterTabOperations.cs");
        var detection = Method(operations, "public static bool IsAudioFile(string path, byte[]? data)");
        AssertBefore(detection, "if (IsN64RomCandidate(path))", "ZodiacSoundBank");
        Assert.Contains("\".z64\" => \"N64 ROM\"", Method(operations, "public static string DetectFormat("));
    }

    [Fact]
    public void ChildCatalog_RetainsUnavailableRowsAndExactCoreSelections()
    {
        var enumerate = Method(ReadApp("AudioConverterTabN64Operations.cs"),
            "private static List<AudioSampleEntry> EnumerateN64Children(");
        Assert.Contains("RequireN64Session(parent).Enumerate(cancellationToken).Select(", enumerate);
        Assert.DoesNotContain(".Where(", enumerate);
        Assert.Contains("N64Entry = entry", enumerate);
        Assert.Contains("SampleIndex = entry.Id.Index", enumerate);
        Assert.Contains("SampleName = entry.Name", enumerate);
        Assert.Contains("SampleRate = entry.SampleRateHz", enumerate);
        Assert.Contains("DurationSeconds = entry.DurationSeconds", enumerate);
        Assert.DoesNotContain("ReadBytes", enumerate);
        Assert.DoesNotContain("N64RomAudioCatalog.Open", enumerate);

        var parent = ReadApp("Models/AudioFileEntry.cs");
        Assert.Contains("N64RomAudioSession? N64Session", parent);
        Assert.Contains("or \"N64 ROM\"", parent);
    }

    [Fact]
    public void ChildDisplay_UsesFullCueSourceAndExplicitUnavailableReason()
    {
        var sample = ReadApp("Models/AudioSampleEntry.cs");
        Assert.Contains("public bool IsPlayable => N64Entry?.IsPlayable ?? true;", sample);
        Assert.Contains("public string? UnavailableReason => N64Entry?.UnavailableReason;", sample);
        Assert.Contains("n64.Id.CueSource is { } cueSource", sample);
        Assert.Contains("{cueSource}: cue #{n64.Id.Index:D4}", sample);
        Assert.Contains("Effect #{n64.Id.Index:D4}", sample);
        Assert.Contains("N64Entry is { IsPlayable: false } n64", sample);
        Assert.Contains("{n64.Status}: {n64.UnavailableReason}", sample);
        Assert.DoesNotContain("Path.GetFileName(cueSource)", sample);
        Assert.DoesNotContain("IsPlayable => !", sample);
    }

    [Fact]
    public void Preview_RejectsUnavailableRowsBeforeRenderingAndUsesUniqueSafeCorePaths()
    {
        var preview = Method(ReadApp("AudioConverterTabN64Operations.cs"),
            "private static string? ConvertN64Preview(");
        // The preview consumes the prepared render inside the session's linked lifetime (d16ea7d2).
        AssertBefore(preview, "if (sample.N64Entry is not { IsPlayable: true } entry)",
            "RequireN64Session(sample.Parent).ConsumePreparedRender(entry.Id, (prepared, token) =>");
        AssertBefore(preview, "(prepared, token) =>", "Guid.NewGuid()");
        Assert.Contains("}, cancellationToken);", preview);
        Assert.Contains("N64AudioOutput.ResolveOutputPath(directory, entry.OutputRelativePath)", preview);
        Assert.Contains(
            "N64AudioOutput.WritePreparedRender(prepared, output, ProtectedN64Sources(sample.Parent.Source), token)",
            preview);
        var consume = Method(ReadSource("Core/Formats/Audio/N64RomAudioSession.cs"),
            "internal void ConsumePreparedRender(");
        AssertBefore(consume, "using var linked = Link(cancellationToken)", ".PrepareRender(id, linked.Token)");
        AssertBefore(consume, ".PrepareRender(id, linked.Token)", "linked.Token.ThrowIfCancellationRequested()");
        AssertBefore(consume, "linked.Token.ThrowIfCancellationRequested()", "consume(prepared, linked.Token)");
        Assert.DoesNotContain("sample.SampleIndex", preview);
        Assert.DoesNotContain("vabSampleRate", preview);
        Assert.DoesNotContain("WavWriter", preview);

        var operations = ReadApp("AudioConverterTabOperations.cs");
        var dispatch = Method(operations, "public static string? ConvertForPreview(");
        AssertBefore(dispatch, "ConvertN64Preview(n64Sample, tempDir, cancellationToken)",
            "Directory.CreateDirectory(");
        Assert.Contains("if (item is AudioFileEntry { AudioFormat: \"N64 ROM\" })", dispatch);
    }

    [Fact]
    public void Export_PreservesParentAndPerEntryNamespacesAndSourceProtection()
    {
        var n64 = ReadApp("AudioConverterTabN64Operations.cs");
        var export = Between(n64, "private static AudioConvertResult ConvertN64Rom(",
            "private static string? ConvertN64Preview(");
        Assert.Contains("N64AudioOutput.ExportAll(RequireN64Session(parent), Path.Combine(outputDirectory, outputStem)",
            export);
        Assert.Contains("ProtectedN64Sources(parent.Source), cancellationToken", export);
        Assert.Contains("ArchiveAssetSource archive => [archive.Backend.ArchivePath]", n64);
        Assert.Contains("_ => [source.FileSystemPath]", n64);

        var output = ReadSource("CLI/N64AudioOutput.cs");
        var batch = Method(output, "internal static AudioConvertResult ExportAll(");
        Assert.Contains("ResolveOutputPath(outputDirectory, entry.OutputRelativePath)", batch);
        Assert.Contains("if (!entry.IsPlayable)", batch);
        // Rows stream through the prepared render under the batch job token (d16ea7d2), and the
        // reports are positional source-generated records (040ab011).
        Assert.Contains("session.ConsumePreparedRender(entry.Id, (prepared, token) =>", batch);
        ContainsCode(batch, "SourceSafeOutputFile.WriteTransactionally(destinations[index], sources, write, token), token), jobToken);");
        ContainsCode(batch, "new N64AudioPendingReport(1, \"inProgress\", FidelityNotice, " +
            "catalog.Identity, catalog.HasPinnedCueMap, catalog.CueMapUnavailableReason, entries, unavailable)");
        ContainsCode(batch, "catalog.Identity, catalog.HasPinnedCueMap, catalog.CueMapUnavailableReason, " +
            "entries, written, unavailable, failures)");
        Assert.Contains("\"catalog.json\"", batch);
        AssertBefore(batch, "sources.RejectAliases(reportPath)", "var written = 0");
        AssertBefore(batch, "sources.RejectAliases(destinations[index])", "var written = 0");
        Assert.Contains("SourceSafeOutputFile.WriteTransactionally", batch);
    }

    [Fact]
    public void SessionAdapter_KeepsLifetimeCancellationThroughRenderAndFinalReturn()
    {
        var source = ReadSource("Core/Formats/Audio/N64RomAudioSession.cs");
        var render = Method(source, "internal N64RomAudioRenderResult Render(");
        AssertBefore(render, "using var linked = Link(cancellationToken)", ".Render(id, linked.Token)");
        AssertBefore(render, ".Render(id, linked.Token)", "linked.Token.ThrowIfCancellationRequested()");
        AssertBefore(render, "linked.Token.ThrowIfCancellationRequested()", "return rendered;");
        Assert.Contains("CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token)", source);
        Assert.DoesNotContain("using NeversoftMultitool.CLI", source);
    }

    /// <summary>
    ///     Explore &gt; Assets reaches a ROM's sounds through its carved wave bank, and reads the ROM file itself,
    ///     which must be a file on disk, not an archive's member (the Audio view's direct-ROM route, until N4a).
    /// </summary>
    [Fact]
    public void AssetsRom_IsReadFromTheFileBehindItsWaveBankEntry()
    {
        var admit = Method(ReadApp("Files/FilesAudioRows.cs"), "private static Admission AdmitN64Rom(");
        Assert.Contains("Type: ArchiveAssetType.N64, FileSystem.Parent: null", admit);
        Assert.Contains("!File.Exists(romPath)", admit);
        AssertBefore(admit, "var rom = new FileSystemAssetSource(romPath)", "N64Session = new N64RomAudioSession(rom)");
        Assert.Contains("AudioFormat = \"N64 ROM\"", admit);
        Assert.Contains("FilesAudioFiles.N64WaveBankSuffix", ReadApp("Files/AudioMemberProvider.cs"));
    }

    /// <summary>
    ///     An N64 reference the ROM cannot render alone shows its reason and never reaches the player; a playable one
    ///     is named by cue or effect and carries the reference-render notice, as the Audio view showed them.
    /// </summary>
    [Fact]
    public void AssetsPreview_ExplainsUnavailableReferencesWithoutPlayingThem()
    {
        var preview = ReadApp("Files/FilesAudioPreview.cs");
        var show = Method(preview, "private async Task ShowCoreAsync(");
        AssertBefore(show, "if (sample is { IsPlayable: false })", "await _media.ReplaceAsync(");
        var unavailable = Between(show, "if (sample is { IsPlayable: false })", "IListEntry item =");
        AssertBefore(unavailable, "ShowUnavailable(sample)", "return;");
        var reason = Method(preview, "private void ShowUnavailable(");
        Assert.Contains("sample.UnavailableReason", reason);
        Assert.Contains("\"AudioPreview.UnavailableReferenceDiagnostic\"", reason);
        Assert.DoesNotContain("ReplaceAsync", reason);
        var names = Method(preview, "private void ShowNames(");
        Assert.Contains("\"AudioPreview.N64CueName\"", names);
        Assert.Contains("\"AudioPreview.N64EffectName\"", names);
        Assert.Contains("\"AudioPreview.N64Notice\"", names);
    }

    /// <summary>
    ///     Assets' Extract runs the Audio view's conversion over the batch its export plans: one input per row, the
    ///     planned stems, and every failure passed to the input owner first.
    /// </summary>
    [Fact]
    public void AssetsBatch_RunsTheConversionOperationWithPlannedStemsAndInputFailureCapture()
    {
        var export = ReadApp("Files/FilesAudioExport.cs");
        Assert.Contains("AudioOutputStemPlanner.Plan(", export);
        ContainsCode(Method(export, "internal AudioConverterTabConversionBatch CreateBatch("),
            "new AudioConverterTabConversionBatch([.. _entries], _outputDirectory, _vabSampleRate, _midi, _stems, " +
            "captureInputFailure)");
        var extraction = ReadApp("Files/FilesAudioExtraction.cs");
        ContainsCode(extraction, "new(new AudioConverterTabConversionOperation())");
        AssertBefore(extraction, "var captureInputFailure = _inputs.CaptureInputFailure()",
            "export.CreateBatch(captureInputFailure)");
        ContainsCode(extraction, "new AudioConverterTabConversionInput(batch, index, static () => { })");

        var batch = ReadApp("AudioConverterTabConversionBatch.cs");
        Assert.Contains("Action<Exception> CaptureInputFailure", batch);
        Assert.Contains("SourceCatalog { get; init; } = Entries;", batch);
        var operation = ReadApp("AudioConverterTabConversionOperation.cs");
        var preflight = Method(operation, "private static void Preflight(");
        Assert.Contains("MidiAudio.Preflight(batch.SourceCatalog.Select(entry => entry.Source)", preflight);
        Assert.Contains("SmafAudio.Preflight(batch.SourceCatalog.Select(entry => entry.Source)", preflight);
        Assert.Contains("NokiaOtaOutputProtection.Preflight(batch.SourceCatalog.Select(entry => entry.Source)", preflight);
        var execute = Method(operation, "public async Task<AudioConvertResult> ExecuteAsync(");
        ContainsCode(execute,
            "return AudioConverterTabOperations.ConvertFile(request.Entry, request.Batch.OutputDir, " +
            "request.Batch.VabSampleRate, request.Batch.OutputStems[request.Index], " +
            "request.Batch.MidiOptions, vabMembers: request.Batch.VabMembers.GetValueOrDefault(request.Index), " +
            "cancellationToken: cancellationToken);");
        AssertBefore(execute, "request.Batch.CaptureInputFailure(error)",
            "if (error is OperationCanceledException && cancellationToken.IsCancellationRequested)");
        AssertBefore(execute, "request.Batch.CaptureInputFailure(error)", "return new AudioConvertResult { ErrorMessage = error.Message }");
        ContainsCode(execute, "if (error is OperationCanceledException && cancellationToken.IsCancellationRequested) { throw; }");
        Assert.DoesNotContain("AudioSourceInput.GetRetirement", execute);
        var cancellation = execute[execute.LastIndexOf("catch (OperationCanceledException error)", StringComparison.Ordinal)..];
        Assert.Contains("when (cancellationToken.IsCancellationRequested)", cancellation);
        AssertBefore(cancellation, "request.Batch.CaptureInputFailure(error)", "throw new OperationCanceledException(cancellationToken)");
    }

    private static void AssertBefore(string source, string first, string second)
    {
        var a = source.IndexOf(first, StringComparison.Ordinal);
        var b = source.IndexOf(second, StringComparison.Ordinal);
        Assert.True(a >= 0 && b > a, $"Expected '{first}' before '{second}'.");
    }

    private static string Method(string source, string declaration)
    {
        var start = source.IndexOf(declaration, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing method declaration: {declaration}");
        var end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
        Assert.True(end > start, $"Missing method end: {declaration}");
        return source[start..end];
    }

    private static string Between(string source, string first, string second)
    {
        var start = source.IndexOf(first, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing section start: {first}");
        var end = source.IndexOf(second, start + first.Length, StringComparison.Ordinal);
        Assert.True(end > start, $"Missing section end: {second}");
        return source[start..end];
    }

    private static string ReadApp(string relativePath)
    {
        return ReadSource("App/Tabs/" + relativePath);
    }

    private static string ReadSource(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory != null;
             directory = directory.Parent)
        {
            if (!File.Exists(Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
            {
                continue;
            }

            return File.ReadAllText(Path.Combine(directory.FullName, "src", "NeversoftMultitool", relativePath))
                .Replace("\r\n", "\n", StringComparison.Ordinal);
        }

        throw new DirectoryNotFoundException("Source checkout root was not found.");
    }

    /// <summary>
    ///     Compares source fragments with runs of whitespace collapsed, so an assertion
    ///     about statement or argument ORDER is not broken by reflowing or re-indenting.
    /// </summary>
    private static void ContainsCode(string source, string expected)
    {
        static string Flatten(string text)
        {
            return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        Assert.Contains(Flatten(expected), Flatten(source), StringComparison.Ordinal);
    }

}
