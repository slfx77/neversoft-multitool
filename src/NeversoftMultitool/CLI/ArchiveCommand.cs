using System.Collections.Concurrent;
using System.CommandLine;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.DiscImage;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.N64;
using NeversoftMultitool.Core.Formats.Nds;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class ArchiveCommand
{
    public static Command Create()
    {
        var inputArgument = new Argument<string>("input")
        {
            Description =
                "Path to archive file (WAD, PKR, PRE, PRX, PRD/PRF localized PRE, DDX, BON, PAK, ZIP, JAR, J2ME RAW, JAMDAT, Zodiac DAT, CUT) " +
                "or supported ROM/disc image (GBA, NDS, N64, ISO, CUE, GDI, IMG+CCD, BIN)"
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = "Output directory for extracted files",
            DefaultValueFactory = _ => "TestOutput"
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = "Enable verbose output"
        };

        var command = new Command(
            "archive",
            "Extract supported archives, ROM asset tables, and disc images");
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);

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
                AnsiConsole.MarkupLine(
                    $"[red]Error:[/] File not found: {Markup.Escape(input)}");
                return Task.FromResult(1);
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
                            pendingRetirements, cancellationToken);

                    case ".pkr":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Pkr, verbose, stopwatch,
                            pendingRetirements, cancellationToken);

                    case ".ddx":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Ddx, verbose, stopwatch,
                            pendingRetirements, cancellationToken);

                    case ".bon":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Bon, verbose, stopwatch,
                            pendingRetirements, cancellationToken);

                    case ".pre" when CompressedPreArchive.IsCompressedPre(input):
                    case ".prd" when CompressedPreArchive.IsCompressedPre(input):
                    case ".prf" when CompressedPreArchive.IsCompressedPre(input):
                    case ".prg" when CompressedPreArchive.IsCompressedPre(input):
                    case ".prx":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.CompressedPre, verbose,
                            stopwatch, pendingRetirements, cancellationToken);

                    case ".pre":
                    case ".prd":
                    case ".prf":
                    case ".prg":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Pre, verbose, stopwatch,
                            pendingRetirements, cancellationToken);

                    case ".pak":
                    case ".apk":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Pak, verbose, stopwatch,
                            pendingRetirements, cancellationToken);

                    case ".jar":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Jar, verbose, stopwatch,
                            pendingRetirements, cancellationToken);
                    case ".raw":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.J2meResource, verbose, stopwatch,
                            pendingRetirements, cancellationToken);
                    case ".dat":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Zodiac, verbose, stopwatch,
                            pendingRetirements, cancellationToken);
                    case ".0":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Jamdat, verbose, stopwatch,
                            pendingRetirements, cancellationToken);
                    case ".dz":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Dtrz, verbose, stopwatch,
                            pendingRetirements, cancellationToken);

                    case ".zip":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Zip, verbose, stopwatch,
                            pendingRetirements, cancellationToken);

                    case ".cut" when CutArchive.IsCut(input):
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Cut, verbose, stopwatch,
                            pendingRetirements, cancellationToken);

                    case ".cut":
                        AnsiConsole.MarkupLine("[red]Not a cutscene file library[/] (bad header or layout)");
                        return Task.FromResult(1);

                    case ".iso" or ".cue" or ".gdi" or ".img" or ".bin"
                        when DiscImageArchive.IsDiscImage(input):
                        filesExtracted = ExtractDiscImage(input, output, verbose, cancellationToken);
                        break;

                    case ".iso" or ".cue" or ".gdi" or ".img" or ".bin":
                        AnsiConsole.MarkupLine(
                            "[red]Not a recognized disc image[/] (no ISO9660/XDVDFS/GCM filesystem found)");
                        return Task.FromResult(1);

                    case ".z64" when N64RomArchive.IsN64Rom(input):
                        AnsiConsole.MarkupLine("[blue]N64 ROM[/] detected (ERZ sub-file packing)");
                        var romEntries = N64RomArchive.GetFileList(input);
                        AnsiConsole.MarkupLine($"Found [green]{romEntries.Count}[/] entries");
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
                        var classification = N64RomArchive.ClassifyRom(input) ?? "Not an N64 ROM";
                        AnsiConsole.MarkupLine(
                            $"[red]{Markup.Escape(classification)}[/]");
                        return Task.FromResult(1);

                    case ".nds" when NdsRomArchive.IsNdsRom(input):
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Nds, verbose, stopwatch,
                            pendingRetirements, cancellationToken);

                    case ".nds":
                        AnsiConsole.MarkupLine(
                            "[red]Not a Nintendo DS ROM[/] (header/logo CRC or FNT/FAT check failed)");
                        return Task.FromResult(1);

                    case ".gba" when GbaLevelCarver.IsVvLevelRom(input):
                        AnsiConsole.MarkupLine("[blue]GBA ROM[/] detected (Vicarious Visions level table)");
                        var gbaEntries = GbaLevelCarver.GetFileList(input);
                        AnsiConsole.MarkupLine($"Found [green]{gbaEntries.Count}[/] entries");
                        ArchiveExtractionOperations.Execute(new ArchiveExtractionRequest(input, output,
                            ArchiveExtractionFormat.Gba, gbaEntries.Count), cancellationToken);
                        filesExtracted = gbaEntries.Count;
                        break;

                    case ".gba":
                        AnsiConsole.MarkupLine(
                            "[red]Not a supported GBA ROM[/] (no Vicarious Visions level table found)");
                        return Task.FromResult(1);

                    case ".gob" when GobArchive.IsGobArchive(input):
                        AnsiConsole.MarkupLine("[blue]GOB container[/] detected (Vicarious Visions DS)");
                        var gobEntries = GobArchive.GetFileList(input);
                        var namedGob = gobEntries.Count(e => GobNames.TryResolve(e.Crc) != null);
                        AnsiConsole.MarkupLine(
                            $"Found [green]{gobEntries.Count}[/] files " +
                            $"([green]{namedGob}[/] named, [yellow]{gobEntries.Count - namedGob}[/] keyed by hash)");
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
                        AnsiConsole.MarkupLine(
                            "[red]Not a GOB container[/] (no companion .gfc index, or it does not describe this file)");
                        return Task.FromResult(1);

                    default:
                        AnsiConsole.MarkupLine(
                            $"[red]Unsupported archive format:[/] {Markup.Escape(ext)}");
                        return Task.FromResult(1);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                AnsiConsole.MarkupLine(
                    $"[red]Error:[/] {Markup.Escape(ex.Message)}");
                return Task.FromResult(1);
            }

            stopwatch.Stop();
            AnsiConsole.MarkupLine(
                $"Extracted [green]{filesExtracted}[/] files in {stopwatch.Elapsed.TotalSeconds:F2}s");

            return Task.FromResult(0);
        });

        return command;
    }

    /// <summary>Lists and extracts one retained input while preserving each CLI route's presentation and cleanup.</summary>
    /// <param name="inputPath">The original naming path, opened once for this command invocation.</param>
    /// <param name="output">The caller's existing output directory.</param>
    /// <param name="format">The already selected ZIP, PKR, BON, DDX, WAD, PAK, Zodiac, DTRZ, JAR, J2ME resources, JAMDAT or plain/compressed PRE route.</param>
    /// <param name="verbose">Whether to print the original ordered entry names.</param>
    /// <param name="stopwatch">The unchanged command timing scope.</param>
    /// <param name="pendingRetirements">Command-owned, drained inputs whose cleanup is still retryable.</param>
    /// <param name="cancellationToken">The original CLI entry-boundary cancellation token.</param>
    /// <returns>The existing success/failure exit code; cancellation retains its original exception behavior.</returns>
    private static async Task<int> ExtractRetainedAsync(string inputPath, string output, ArchiveExtractionFormat format,
        bool verbose, Stopwatch stopwatch,
        ConcurrentDictionary<RetainedArchiveInput, RetainedArchiveExtractionLease?> pendingRetirements,
        CancellationToken cancellationToken)
    {
        if (await RetireInputsAsync(pendingRetirements) is { } previousFailure)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(previousFailure.Message)}");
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
                    AnsiConsole.MarkupLine("[blue]PKR3[/] archive detected");
                    break;
                case ArchiveExtractionFormat.Bon:
                    AnsiConsole.MarkupLine("[blue]BON[/] model archive detected");
                    break;
                case ArchiveExtractionFormat.Ddx:
                    AnsiConsole.MarkupLine("[blue]DDX[/] texture archive detected");
                    break;
                case ArchiveExtractionFormat.Cut:
                    AnsiConsole.MarkupLine("[blue]CUT[/] cutscene container detected");
                    break;
                case ArchiveExtractionFormat.Nds:
                    AnsiConsole.MarkupLine("[blue]NDS ROM[/] detected (Nitro filesystem)");
                    break;
                case ArchiveExtractionFormat.Pre:
                    AnsiConsole.MarkupLine("[blue]PRE[/] archive detected");
                    break;
                case ArchiveExtractionFormat.CompressedPre:
                    AnsiConsole.MarkupLine("[blue]PRE v3[/] archive detected (LZSS compressed)");
                    break;
                case ArchiveExtractionFormat.Wad:
                    AnsiConsole.MarkupLine("[blue]WAD[/] archive detected");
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
                        AnsiConsole.MarkupLine("[blue]Zodiac THSL[/] archive detected");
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
                        AnsiConsole.MarkupLine("[blue]N-Gage DTRZ[/] archive detected");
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
                        AnsiConsole.MarkupLine("[blue]JAR[/] archive detected");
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
                        AnsiConsole.MarkupLine("[blue]J2ME resources[/] archive detected");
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
                        AnsiConsole.MarkupLine("[blue]JAMDAT split bundle[/] archive detected");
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
                        AnsiConsole.MarkupLine("[blue]PAK[/] archive detected");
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
                    AnsiConsole.MarkupLine("[blue]QTex ZIP[/] archive detected");
                }
                var entries = input!.Entries;
                var countNoun = format switch
                {
                    ArchiveExtractionFormat.Bon or ArchiveExtractionFormat.Ddx => "textures",
                    ArchiveExtractionFormat.Nds => "entries",
                    _ => "files"
                };
                AnsiConsole.MarkupLine($"Found [green]{entries.Count}[/] {countNoun}");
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
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(cleanupFailure.Message)}");
        }
        if (failure is OperationCanceledException)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        if (failure is not null)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(failure.Message)}");
            return 1;
        }
        if (cleanupFailure is not null)
        {
            return 1;
        }
        if (!listed)
        {
            AnsiConsole.MarkupLine(format switch
            {
                ArchiveExtractionFormat.Zip => "[red]Not a PKZip file[/] (no local file header magic)",
                ArchiveExtractionFormat.Pak => "[red]PAK raw data file[/] (no entry table, not an extractable archive)",
                ArchiveExtractionFormat.Zodiac => "[red]Unsupported archive format:[/] .dat",
                ArchiveExtractionFormat.Dtrz => "[red]Unsupported archive format:[/] .dz",
                ArchiveExtractionFormat.Jar => "[red]Unsupported archive format:[/] .jar",
                ArchiveExtractionFormat.J2meResource => "[red]Unsupported archive format:[/] .raw",
                ArchiveExtractionFormat.Jamdat => "[red]Unsupported archive format:[/] .0",
                _ => "[red]Error:[/] The selected input requires the compressed PRE route."
            });
            return 1;
        }
        stopwatch.Stop();
        AnsiConsole.MarkupLine($"Extracted [green]{filesExtracted}[/] files in {stopwatch.Elapsed.TotalSeconds:F2}s");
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

    private static int ExtractDiscImage(string input, string output, bool verbose, CancellationToken cancellationToken)
    {
        AnsiConsole.MarkupLine("[blue]Disc image[/] detected");
        var entries = DiscImageArchive.GetFileList(input);
        AnsiConsole.MarkupLine($"Found [green]{entries.Count}[/] files");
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
