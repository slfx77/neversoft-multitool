using System.Collections.Concurrent;
using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.DiscImage;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.N64;
using NeversoftMultitool.Core.Formats.Nds;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class ArchiveCommand
{
    /// <summary>Creates the archive command with localized human-readable messages and unchanged extraction policy.</summary>
    /// <returns>The existing extraction command with human-readable descriptions from the application catalog.</returns>
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = catalog.GetString("CLI.Archive.InputDescription")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = catalog.GetString("CLI.Archive.OutputDescription"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = catalog.GetString("CLI.Archive.VerboseDescription")
        };
        var listOption = new Option<bool>("--list")
        {
            Description = catalog.GetString("CLI.Archive.ListDescription")
        };
        var jsonOption = new Option<bool>("--json")
        {
            Description = catalog.GetString("CLI.Archive.JsonDescription")
        };

        var command = new Command(
            "archive",
            catalog.GetString("CLI.Archive.Description"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);
        command.Options.Add(listOption);
        command.Options.Add(jsonOption);

        // Command-owned failed retirement stays reachable for explicit retry on the next invocation.
        // Only drained jobs enter this collection; concurrently executing jobs retain their own roots.
        var pendingRetirements = new ConcurrentDictionary<RetainedArchiveInput, RetainedArchiveExtractionLease?>();
        command.SetAction((parseResult, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption)!;
            var verbose = parseResult.GetValue(verboseOption);

            if (!File.Exists(input))
            {
                WriteMessage(catalog, "CLI.Archive.FileNotFound", Markup.Escape(input));
                return Task.FromResult(1);
            }

            if (parseResult.GetValue(listOption))
            {
                return ArchiveListing.WriteAsync(input, parseResult.GetValue(jsonOption),
                    parseResult.InvocationConfiguration.Output, parseResult.InvocationConfiguration.Error, cancellationToken);
            }

            var ext = RecursiveUnpacker.GetArchiveExtension(input);
            Directory.CreateDirectory(output);

            var stopwatch = Stopwatch.StartNew();
            var filesExtracted = 0;

            try
            {
                switch (ext)
                {
                    case ".wad":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Wad, verbose, stopwatch,
                            pendingRetirements, catalog, cancellationToken);

                    case ".pkr":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Pkr, verbose, stopwatch,
                            pendingRetirements, catalog, cancellationToken);

                    case ".ddx":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Ddx, verbose, stopwatch,
                            pendingRetirements, catalog, cancellationToken);

                    case ".bon":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Bon, verbose, stopwatch,
                            pendingRetirements, catalog, cancellationToken);

                    case ".pre" when CompressedPreArchive.IsCompressedPre(input):
                    case ".prd" when CompressedPreArchive.IsCompressedPre(input):
                    case ".prf" when CompressedPreArchive.IsCompressedPre(input):
                    case ".prg" when CompressedPreArchive.IsCompressedPre(input):
                    case ".prx":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.CompressedPre, verbose,
                            stopwatch, pendingRetirements, catalog, cancellationToken);

                    case ".pre":
                    case ".prd":
                    case ".prf":
                    case ".prg":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Pre, verbose, stopwatch,
                            pendingRetirements, catalog, cancellationToken);

                    case ".pak":
                    case ".apk":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Pak, verbose, stopwatch,
                            pendingRetirements, catalog, cancellationToken);

                    case ".jar":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Jar, verbose, stopwatch,
                            pendingRetirements, catalog, cancellationToken);
                    case ".raw":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.J2meResource, verbose, stopwatch,
                            pendingRetirements, catalog, cancellationToken);
                    case ".dat":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Zodiac, verbose, stopwatch,
                            pendingRetirements, catalog, cancellationToken);
                    case ".0":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Jamdat, verbose, stopwatch,
                            pendingRetirements, catalog, cancellationToken);
                    case ".dz":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Dtrz, verbose, stopwatch,
                            pendingRetirements, catalog, cancellationToken);

                    case ".zip":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Zip, verbose, stopwatch,
                            pendingRetirements, catalog, cancellationToken);

                    case ".cut" when CutArchive.IsCut(input):
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Cut, verbose, stopwatch,
                            pendingRetirements, catalog, cancellationToken);

                    case ".cut":
                        WriteMessage(catalog, "CLI.Archive.NotCut");
                        return Task.FromResult(1);

                    case ".iso" or ".cue" or ".gdi" or ".img" or ".bin"
                        when DiscImageArchive.IsDiscImage(input):
                        filesExtracted = ExtractDiscImage(input, output, verbose, catalog, cancellationToken);
                        break;

                    case ".iso" or ".cue" or ".gdi" or ".img" or ".bin":
                        WriteMessage(catalog, "CLI.Archive.NotDisc");
                        return Task.FromResult(1);

                    case ".z64" when N64RomArchive.IsN64Rom(input):
                        WriteMessage(catalog, "CLI.Archive.DetectedN64");
                        var romEntries = N64RomArchive.GetFileList(input);
                        WriteMessage(catalog, "CLI.Archive.FoundEntries", romEntries.Count);
                        ArchiveExtractionOperations.Execute(new ArchiveExtractionRequest(input, output,
                            ArchiveExtractionFormat.N64, romEntries.Count, (current, total) =>
                        {
                            filesExtracted = current;
                            if (verbose)
                            {
                                AnsiConsole.MarkupLine($"  [[{current}/{total}]]");
                            }
                        }), cancellationToken);
                        break;

                    case ".z64":
                        var classification = N64RomArchive.ClassifyRom(input) ?? catalog.GetString("CLI.Archive.NotN64");
                        AnsiConsole.MarkupLine(
                            $"[red]{Markup.Escape(classification)}[/]");
                        return Task.FromResult(1);

                    case ".nds" when NdsRomArchive.IsNdsRom(input):
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Nds, verbose, stopwatch,
                            pendingRetirements, catalog, cancellationToken);

                    case ".nds":
                        WriteMessage(catalog, "CLI.Archive.NotNds");
                        return Task.FromResult(1);

                    case ".gba" when GbaLevelCarver.ClassifyRom(input) is not null:
                        WriteMessage(catalog, "CLI.Archive.DetectedGba");
                        var gbaEntries = GbaLevelCarver.GetFileList(input);
                        WriteMessage(catalog, "CLI.Archive.FoundEntries", gbaEntries.Count);
                        ArchiveExtractionOperations.Execute(new ArchiveExtractionRequest(input, output,
                            ArchiveExtractionFormat.Gba, gbaEntries.Count), cancellationToken);
                        filesExtracted = gbaEntries.Count;
                        break;

                    case ".gba":
                        WriteMessage(catalog, "CLI.Archive.NotGba");
                        return Task.FromResult(1);

                    case ".gob" when GobArchive.IsGobArchive(input):
                        WriteMessage(catalog, "CLI.Archive.DetectedGob");
                        var gobEntries = GobArchive.GetFileList(input);
                        var namedGob = gobEntries.Count(e => GobNames.TryResolve(e.Crc) != null);
                        WriteMessage(catalog, "CLI.Archive.FoundNamedFiles",
                            gobEntries.Count, namedGob, gobEntries.Count - namedGob);
                        ArchiveExtractionOperations.Execute(new ArchiveExtractionRequest(input, output,
                            ArchiveExtractionFormat.Gob, gobEntries.Count, (current, total) =>
                        {
                            filesExtracted = current;
                            if (verbose)
                            {
                                AnsiConsole.MarkupLine(
                                    $"  [[{current}/{total}]] {Markup.Escape(gobEntries[current - 1].FullName)}");
                            }
                        }), cancellationToken);
                        break;

                    case ".gob":
                        WriteMessage(catalog, "CLI.Archive.NotGob");
                        return Task.FromResult(1);

                    default:
                        WriteMessage(catalog, "CLI.Archive.UnsupportedFormat", Markup.Escape(ext));
                        return Task.FromResult(1);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                WriteMessage(catalog, "CLI.Archive.Error", Markup.Escape(ex.Message));
                return Task.FromResult(1);
            }

            stopwatch.Stop();
            WriteMessage(catalog, "CLI.Archive.Completed", filesExtracted, stopwatch.Elapsed.TotalSeconds);

            return Task.FromResult(0);
        });

        return command;
    }

    /// <summary>Formats one complete authored message with the CLI's original numeric culture.</summary>
    /// <param name="catalog">The captured application catalog, used only to select display wording.</param>
    /// <param name="key">The invariant resource key for the complete Spectre markup template.</param>
    /// <param name="arguments">Original counts or already markup-escaped source names and diagnostics.</param>
    /// <remarks>Source data is not translated or treated as a format string; no command or owner state changes.</remarks>
    private static void WriteMessage(IStringCatalog catalog, string key, params object?[] arguments)
    {
        AnsiConsole.MarkupLine(string.Format(CultureInfo.CurrentCulture, catalog.GetString(key), arguments));
    }

    /// <summary>Lists and extracts one retained input while preserving each CLI route's presentation and cleanup.</summary>
    /// <param name="inputPath">The original naming path, opened once for this command invocation.</param>
    /// <param name="output">The caller's existing output directory.</param>
    /// <param name="format">The already selected ZIP, PKR, BON, DDX, WAD, PAK, Zodiac, DTRZ, JAR, J2ME resources, JAMDAT or plain/compressed PRE route.</param>
    /// <param name="verbose">Whether to print the original ordered entry names.</param>
    /// <param name="stopwatch">The unchanged command timing scope.</param>
    /// <param name="pendingRetirements">Command-owned, drained inputs whose cleanup is still retryable.</param>
    /// <param name="catalog">The command's captured application catalog for authored display messages only.</param>
    /// <param name="cancellationToken">The original CLI entry-boundary cancellation token.</param>
    /// <returns>The existing success/failure exit code; cancellation retains its original exception behavior.</returns>
    private static async Task<int> ExtractRetainedAsync(string inputPath, string output, ArchiveExtractionFormat format,
        bool verbose, Stopwatch stopwatch,
        ConcurrentDictionary<RetainedArchiveInput, RetainedArchiveExtractionLease?> pendingRetirements,
        IStringCatalog catalog, CancellationToken cancellationToken)
    {
        if (await RetireInputsAsync(pendingRetirements) is { } previousFailure)
        {
            WriteMessage(catalog, "CLI.Archive.Error", Markup.Escape(previousFailure.Message));
            return 1;
        }
        RetainedArchiveInput? input = null;
        RetainedArchiveExtractionLease? job = null;
        Exception? failure = null;
        var listed = false;
        var filesExtracted = 0;
        try
        {
            var canList = true;
            switch (format)
            {
                case ArchiveExtractionFormat.Pkr:
                    WriteMessage(catalog, "CLI.Archive.DetectedPkr");
                    break;
                case ArchiveExtractionFormat.Bon:
                    WriteMessage(catalog, "CLI.Archive.DetectedBon");
                    break;
                case ArchiveExtractionFormat.Ddx:
                    WriteMessage(catalog, "CLI.Archive.DetectedDdx");
                    break;
                case ArchiveExtractionFormat.Cut:
                    WriteMessage(catalog, "CLI.Archive.DetectedCut");
                    break;
                case ArchiveExtractionFormat.Nds:
                    WriteMessage(catalog, "CLI.Archive.DetectedNds");
                    break;
                case ArchiveExtractionFormat.Pre:
                    WriteMessage(catalog, "CLI.Archive.DetectedPre");
                    break;
                case ArchiveExtractionFormat.CompressedPre:
                    WriteMessage(catalog, "CLI.Archive.DetectedCompressedPre");
                    break;
                case ArchiveExtractionFormat.Wad:
                    WriteMessage(catalog, "CLI.Archive.DetectedWad");
                    break;
                case ArchiveExtractionFormat.Zip:
                    cancellationToken.ThrowIfCancellationRequested();
                    break;
                case ArchiveExtractionFormat.Zodiac:
                    // The old .dat probe/listing ignores observer cancellation and refuses ordinary I/O before a banner.
                    // Probe the captured cursor now; TryLoadListing below reuses this exact accepted table.
                    try
                    {
                        input = RetainedArchiveInput.Open(inputPath, format, CancellationToken.None);
                        canList = input.TryLoadListing(CancellationToken.None);
                    }
                    catch (Exception error) when (RetainedArchiveInput.IsUnrecognizedZodiacFailure(error))
                    {
                        canList = false;
                    }
                    if (canList)
                    {
                        WriteMessage(catalog, "CLI.Archive.DetectedZodiac");
                    }
                    break;
                case ArchiveExtractionFormat.Dtrz:
                    // The old .dz probe/listing ignores observer cancellation and refuses ordinary I/O before a banner.
                    // Keep the accepted original cursor and table through extraction and failed cleanup.
                    try
                    {
                        input = RetainedArchiveInput.Open(inputPath, format, CancellationToken.None);
                        canList = input.TryLoadListing(CancellationToken.None);
                    }
                    catch (Exception error) when (RetainedArchiveInput.IsUnrecognizedDtrzFailure(error))
                    {
                        canList = false;
                    }
                    if (canList)
                    {
                        WriteMessage(catalog, "CLI.Archive.DetectedDtrz");
                    }
                    break;
                case ArchiveExtractionFormat.Jar:
                    // The former JAR probe accepts only a nonempty complete listing, with its original catch set.
                    try
                    {
                        input = RetainedArchiveInput.Open(inputPath, format, CancellationToken.None);
                        canList = input.TryLoadListing(CancellationToken.None) && input.Entries.Count > 0;
                    }
                    catch (Exception error) when (RetainedArchiveInput.IsUnrecognizedJarFailure(error))
                    {
                        canList = false;
                    }
                    if (canList)
                    {
                        WriteMessage(catalog, "CLI.Archive.DetectedJar");
                    }
                    break;
                case ArchiveExtractionFormat.J2meResource:
                    // RAW's filename/index probe precedes the banner; payload-prefix listing still follows it.
                    canList = J2MeResourceArchive.IsResourceFileName(inputPath);
                    if (canList)
                    {
                        input = RetainedArchiveInput.Open(inputPath, format, CancellationToken.None);
                        canList = input.TryIsJ2meResourceArchive(CancellationToken.None);
                    }
                    if (canList)
                    {
                        WriteMessage(catalog, "CLI.Archive.DetectedJ2me");
                    }
                    break;
                case ArchiveExtractionFormat.Jamdat:
                    // The original game.0 and each numeric companion are captured by the existing preparation.
                    canList = JamdatArchive.IsFirstChunk(inputPath);
                    if (canList)
                    {
                        try
                        {
                            input = RetainedArchiveInput.Open(inputPath, format, CancellationToken.None);
                            canList = input.TryLoadListing(CancellationToken.None);
                        }
                        catch (Exception error) when (RetainedArchiveInput.IsUnrecognizedJamdatFailure(error))
                        {
                            canList = false;
                        }
                    }
                    if (canList)
                    {
                        WriteMessage(catalog, "CLI.Archive.DetectedJamdat");
                    }
                    break;
                case ArchiveExtractionFormat.Pak:
                    // The historical path probe catches all primary read/decoder failures before the banner.
                    // Keep its retained root reachable, including failed preparation, for normal retirement.
                    try
                    {
                        input = RetainedArchiveInput.Open(inputPath, format, CancellationToken.None);
                        canList = input.TryIsPakArchive(CancellationToken.None);
                    }
                    catch (Exception)
                    {
                        canList = false;
                    }
                    if (canList)
                    {
                        WriteMessage(catalog, "CLI.Archive.DetectedPak");
                    }
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported retained CLI route.");
            }
            var listingToken = format is ArchiveExtractionFormat.Zip or ArchiveExtractionFormat.Wad
                ? cancellationToken : CancellationToken.None;
            if (canList)
            {
                input ??= RetainedArchiveInput.Open(inputPath, format, listingToken);
            }
            // PKR, BON, DDX, CUT, NDS, PAK and PRE finish their synchronous listing after banner-observer cancellation.
            // Zodiac/DTRZ/JAR/JAMDAT reuse accepted tables; RAW keeps its original payload-prefix listing after the banner.
            // Their original next cancellation boundary is ArchiveExtractionOperations.Execute below.
            listed = canList && input!.TryLoadListing(listingToken);
            if (listed)
            {
                if (format == ArchiveExtractionFormat.Zip)
                {
                    WriteMessage(catalog, "CLI.Archive.DetectedZip");
                }
                var entries = input!.Entries;
                var countKey = format switch
                {
                    ArchiveExtractionFormat.Bon or ArchiveExtractionFormat.Ddx => "CLI.Archive.FoundTextures",
                    ArchiveExtractionFormat.Nds => "CLI.Archive.FoundEntries",
                    _ => "CLI.Archive.FoundFiles"
                };
                WriteMessage(catalog, countKey, entries.Count);
                job = input.AcquireExtractionLease();
                ArchiveExtractionOperations.Execute(new ArchiveExtractionRequest(inputPath, output,
                    format, entries.Count, (current, total) =>
                    {
                        filesExtracted = current;
                        if (verbose)
                        {
                            var entry = entries[current - 1];
                            var name = format is ArchiveExtractionFormat.Pkr or ArchiveExtractionFormat.Zip or
                                ArchiveExtractionFormat.Wad or ArchiveExtractionFormat.Pak or ArchiveExtractionFormat.CompressedPre or
                                ArchiveExtractionFormat.Cut or ArchiveExtractionFormat.Zodiac or ArchiveExtractionFormat.Dtrz or
                                ArchiveExtractionFormat.Jar or ArchiveExtractionFormat.J2meResource or ArchiveExtractionFormat.Jamdat
                                ? entry.FullName : entry.Name;
                            AnsiConsole.MarkupLine(format == ArchiveExtractionFormat.Nds
                                ? $"  [[{current}/{total}]]"
                                : $"  [[{current}/{total}]] " + Markup.Escape(name));
                        }
                    }, RetainedInput: job), cancellationToken);
                if (format == ArchiveExtractionFormat.Wad && filesExtracted == entries.Count &&
                    ArchiveListing.RepeatedPaths(entries) is { Count: > 0 } repeated)
                {
                    filesExtracted -= repeated.Count;
                    WriteMessage(catalog, "CLI.Archive.RepeatedNames", repeated.Count, Markup.Escape(repeated.First!));
                }
            }
        }
        catch (Exception error)
        {
            failure = error;
        }
        // No root is released until its child and all callbacks have drained. Keep the pair if either release fails.
        if (input is not null)
        {
            pendingRetirements.TryAdd(input, job);
        }
        var cleanupFailure = await RetireInputsAsync(pendingRetirements);
        if (cleanupFailure is not null)
        {
            WriteMessage(catalog, "CLI.Archive.Error", Markup.Escape(cleanupFailure.Message));
        }
        if (failure is OperationCanceledException)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        if (failure is not null)
        {
            WriteMessage(catalog, "CLI.Archive.Error", Markup.Escape(failure.Message));
            return 1;
        }
        if (cleanupFailure is not null)
        {
            return 1;
        }
        if (!listed)
        {
            WriteMessage(catalog, format switch
            {
                ArchiveExtractionFormat.Zip => "CLI.Archive.NotZip",
                ArchiveExtractionFormat.Pak => "CLI.Archive.PakWithoutTable",
                ArchiveExtractionFormat.Zodiac => "CLI.Archive.UnsupportedDat",
                ArchiveExtractionFormat.Dtrz => "CLI.Archive.UnsupportedDz",
                ArchiveExtractionFormat.Jar => "CLI.Archive.UnsupportedJar",
                ArchiveExtractionFormat.J2meResource => "CLI.Archive.UnsupportedRaw",
                ArchiveExtractionFormat.Jamdat => "CLI.Archive.UnsupportedChunk",
                _ => "CLI.Archive.RequiresCompressedPre"
            });
            return 1;
        }
        stopwatch.Stop();
        WriteMessage(catalog, "CLI.Archive.Completed", filesExtracted, stopwatch.Elapsed.TotalSeconds);
        return 0;
    }

    /// <summary>Retries only drained jobs, releasing the child before its root and retaining any failed pair.</summary>
    /// <param name="pendingRetirements">The command's concurrently safe collection of responsible handles.</param>
    /// <returns>The first cleanup failure, after every captured input has received a retirement attempt.</returns>
    private static async Task<Exception?> RetireInputsAsync(
        ConcurrentDictionary<RetainedArchiveInput, RetainedArchiveExtractionLease?> pendingRetirements)
    {
        Exception? failure = null;
        foreach (var pair in pendingRetirements.ToArray())
        {
            try
            {
                if (pair.Value is { } job)
                {
                    await job.DisposeAsync();
                }
                await pair.Key.DisposeAsync();
                pendingRetirements.TryRemove(pair.Key, out _);
            }
            catch (Exception error)
            {
                failure ??= error;
            }
        }
        return failure;
    }

    /// <summary>Retains disc extraction order and borrowed invocation state while localizing authored output.</summary>
    /// <param name="input">The original disc path.</param>
    /// <param name="output">The unchanged extraction directory.</param>
    /// <param name="verbose">Whether original occurrence names and counts are displayed.</param>
    /// <param name="catalog">The command's borrowed display catalog.</param>
    /// <param name="cancellationToken">The original invocation token passed to the extraction operation.</param>
    /// <returns>The original callback-confirmed extracted count.</returns>
    private static int ExtractDiscImage(string input, string output, bool verbose, IStringCatalog catalog,
        CancellationToken cancellationToken)
    {
        WriteMessage(catalog, "CLI.Archive.DetectedDisc");
        var entries = DiscImageArchive.GetFileList(input);
        WriteMessage(catalog, "CLI.Archive.FoundFiles", entries.Count);
        var filesExtracted = 0;
        ArchiveExtractionOperations.Execute(new ArchiveExtractionRequest(input, output,
            ArchiveExtractionFormat.Disc, entries.Count, (current, total) =>
        {
            filesExtracted = current;
            if (verbose)
            {
                AnsiConsole.MarkupLine(
                    $"  [[{current}/{total}]] " +
                    Markup.Escape(entries[current - 1].FullName));
            }
        }), cancellationToken);
        return filesExtracted;
    }

}
