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
                        AnsiConsole.MarkupLine("[blue]WAD[/] archive detected");
                        var wadEntries = WadArchive.GetFileList(input, cancellationToken);
                        AnsiConsole.MarkupLine($"Found [green]{wadEntries.Count}[/] files");
                        ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input, output,
                            ArchiveExtractionFormat.Wad, wadEntries.Count, (current, total) =>
                        {
                            filesExtracted = current;
                            if (verbose)
                            {
                                AnsiConsole.MarkupLine(
                                    $"  [[{current}/{total}]] " +
                                    Markup.Escape(wadEntries[current - 1].FullName));
                            }
                        }), cancellationToken);
                        break;

                    case ".pkr":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Pkr, verbose, stopwatch,
                            pendingRetirements, cancellationToken);

                    case ".ddx":
                        AnsiConsole.MarkupLine("[blue]DDX[/] texture archive detected");
                        var ddxEntries = DdxArchive.GetFileList(input);
                        AnsiConsole.MarkupLine($"Found [green]{ddxEntries.Count}[/] textures");
                        ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input, output,
                            ArchiveExtractionFormat.Ddx, ddxEntries.Count, (current, total) =>
                        {
                            filesExtracted = current;
                            if (verbose)
                            {
                                AnsiConsole.MarkupLine(
                                    $"  [[{current}/{total}]] " +
                                    Markup.Escape(ddxEntries[current - 1].Name));
                            }
                        }), cancellationToken);
                        break;

                    case ".bon":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Bon, verbose, stopwatch,
                            pendingRetirements, cancellationToken);

                    case ".pre" when CompressedPreArchive.IsCompressedPre(input):
                    case ".prd" when CompressedPreArchive.IsCompressedPre(input):
                    case ".prf" when CompressedPreArchive.IsCompressedPre(input):
                    case ".prg" when CompressedPreArchive.IsCompressedPre(input):
                    case ".prx":
                        AnsiConsole.MarkupLine("[blue]PRE v3[/] archive detected (LZSS compressed)");
                        var compressedPreEntries = CompressedPreArchive.GetFileList(input);
                        AnsiConsole.MarkupLine($"Found [green]{compressedPreEntries.Count}[/] files");
                        ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input, output,
                            ArchiveExtractionFormat.CompressedPre, compressedPreEntries.Count, (current, total) =>
                        {
                            filesExtracted = current;
                            if (verbose)
                            {
                                AnsiConsole.MarkupLine(
                                    $"  [[{current}/{total}]] " +
                                    Markup.Escape(compressedPreEntries[current - 1].FullName));
                            }
                        }), cancellationToken);
                        break;

                    case ".pre":
                    case ".prd":
                    case ".prf":
                    case ".prg":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Pre, verbose, stopwatch,
                            pendingRetirements, cancellationToken);

                    case ".pak" when PakArchive.IsPakArchive(input):
                    case ".apk" when PakArchive.IsPakArchive(input):
                        AnsiConsole.MarkupLine("[blue]PAK[/] archive detected");
                        var pakEntries = PakArchive.GetFileList(input);
                        AnsiConsole.MarkupLine($"Found [green]{pakEntries.Count}[/] files");
                        ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input, output,
                            ArchiveExtractionFormat.Pak, pakEntries.Count, (current, total) =>
                        {
                            filesExtracted = current;
                            if (verbose)
                            {
                                AnsiConsole.MarkupLine(
                                    $"  [[{current}/{total}]] " +
                                    Markup.Escape(pakEntries[current - 1].FullName));
                            }
                        }), cancellationToken);
                        break;

                    case ".pak":
                    case ".apk":
                        AnsiConsole.MarkupLine(
                            "[red]PAK raw data file[/] (no entry table, not an extractable archive)");
                        return Task.FromResult(1);

                    case ".jar" when JarArchive.IsJar(input):
                        filesExtracted = ExtractMobile(input, output, "JAR", verbose, JarArchive.GetFileList,
                            ArchiveExtractionFormat.Jar, cancellationToken);
                        break;
                    case ".raw" when J2MeResourceArchive.IsArchive(input):
                        filesExtracted = ExtractMobile(input, output, "J2ME resources", verbose,
                            J2MeResourceArchive.GetFileList,
                            ArchiveExtractionFormat.J2meResource, cancellationToken);
                        break;
                    case ".dat" when ZodiacArchive.IsArchive(input):
                        filesExtracted = ExtractMobile(input, output, "Zodiac THSL", verbose, ZodiacArchive.GetFileList,
                            ArchiveExtractionFormat.Zodiac, cancellationToken);
                        break;
                    case ".0" when JamdatArchive.IsArchive(input):
                        filesExtracted = ExtractMobile(input, output, "JAMDAT split bundle", verbose,
                            JamdatArchive.GetFileList,
                            ArchiveExtractionFormat.Jamdat, cancellationToken);
                        break;
                    case ".dz" when DtrzArchive.IsArchive(input):
                        filesExtracted = ExtractMobile(input, output, "N-Gage DTRZ", verbose, DtrzArchive.GetFileList,
                            ArchiveExtractionFormat.Dtrz, cancellationToken);
                        break;

                    case ".zip":
                        return ExtractRetainedAsync(input, output, ArchiveExtractionFormat.Zip, verbose, stopwatch,
                            pendingRetirements, cancellationToken);

                    case ".cut" when CutArchive.IsCut(input):
                        AnsiConsole.MarkupLine("[blue]CUT[/] cutscene container detected");
                        var cutEntries = CutArchive.GetFileList(input);
                        AnsiConsole.MarkupLine($"Found [green]{cutEntries.Count}[/] files");
                        ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input, output,
                            ArchiveExtractionFormat.Cut, cutEntries.Count, (current, total) =>
                        {
                            filesExtracted = current;
                            if (verbose)
                            {
                                AnsiConsole.MarkupLine(
                                    $"  [[{current}/{total}]] " +
                                    Markup.Escape(cutEntries[current - 1].FullName));
                            }
                        }), cancellationToken);
                        break;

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
                        ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input, output,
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
                        AnsiConsole.MarkupLine("[blue]NDS ROM[/] detected (Nitro filesystem)");
                        var ndsEntries = NdsRomArchive.GetFileList(input);
                        AnsiConsole.MarkupLine($"Found [green]{ndsEntries.Count}[/] entries");
                        ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input, output,
                            ArchiveExtractionFormat.Nds, ndsEntries.Count, (current, total) =>
                        {
                            filesExtracted = current;
                            if (verbose)
                            {
                                AnsiConsole.MarkupLine($"  [[{current}/{total}]]");
                            }
                        }), cancellationToken);
                        break;

                    case ".nds":
                        AnsiConsole.MarkupLine(
                            "[red]Not a Nintendo DS ROM[/] (header/logo CRC or FNT/FAT check failed)");
                        return Task.FromResult(1);

                    case ".gba" when GbaLevelCarver.IsVvLevelRom(input):
                        AnsiConsole.MarkupLine("[blue]GBA ROM[/] detected (Vicarious Visions level table)");
                        var gbaEntries = GbaLevelCarver.GetFileList(input);
                        AnsiConsole.MarkupLine($"Found [green]{gbaEntries.Count}[/] entries");
                        ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input, output,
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
                        ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input, output,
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
    /// <param name="format">The already selected ZIP, PKR, BON or plain PRE route.</param>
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
            switch (format)
            {
                case ArchiveExtractionFormat.Pkr:
                    AnsiConsole.MarkupLine("[blue]PKR3[/] archive detected");
                    break;
                case ArchiveExtractionFormat.Bon:
                    AnsiConsole.MarkupLine("[blue]BON[/] model archive detected");
                    break;
                case ArchiveExtractionFormat.Pre:
                    AnsiConsole.MarkupLine("[blue]PRE[/] archive detected");
                    break;
                case ArchiveExtractionFormat.Zip:
                    cancellationToken.ThrowIfCancellationRequested();
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported retained CLI route.");
            }
            input = OpenRetainedInput(inputPath, format);
            // PKR, BON and plain PRE historically finish their synchronous listing after banner-observer cancellation.
            // Their original next cancellation boundary is ArchiveExtractionOperation.Execute below.
            listed = input.TryLoadListing(format == ArchiveExtractionFormat.Zip
                ? cancellationToken : CancellationToken.None);
            if (listed)
            {
                if (format == ArchiveExtractionFormat.Zip)
                {
                    AnsiConsole.MarkupLine("[blue]QTex ZIP[/] archive detected");
                }
                var entries = input.Entries;
                var countNoun = format == ArchiveExtractionFormat.Bon ? "textures" : "files";
                AnsiConsole.MarkupLine($"Found [green]{entries.Count}[/] {countNoun}");
                job = input.AcquireExtractionLease();
                ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(inputPath, output,
                    format, entries.Count, (current, total) =>
                    {
                        filesExtracted = current;
                        if (verbose)
                        {
                            var entry = entries[current - 1];
                            var name = format is ArchiveExtractionFormat.Pkr or ArchiveExtractionFormat.Zip
                                ? entry.FullName : entry.Name;
                            AnsiConsole.MarkupLine($"  [[{current}/{total}]] " + Markup.Escape(name));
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
            AnsiConsole.MarkupLine(format == ArchiveExtractionFormat.Zip
                ? "[red]Not a PKZip file[/] (no local file header magic)"
                : "[red]Error:[/] The selected input requires the compressed PRE route.");
            return 1;
        }
        stopwatch.Stop();
        AnsiConsole.MarkupLine($"Extracted [green]{filesExtracted}[/] files in {stopwatch.Elapsed.TotalSeconds:F2}s");
        return 0;
    }

    /// <summary>Opens the original cursor and transfers it only after retained-reader construction succeeds.</summary>
    /// <param name="inputPath">The admitted physical archive path.</param>
    /// <param name="format">The supported reader already selected by extension and existing content gates.</param>
    /// <returns>The responsible input owner; failed construction closes the still-untransferred stream.</returns>
    private static RetainedArchiveInput OpenRetainedInput(string inputPath, ArchiveExtractionFormat format)
    {
        var source = File.OpenRead(inputPath);
        try
        {
            return new RetainedArchiveInput(source, inputPath, format);
        }
        catch (Exception constructionFailure)
        {
            try
            {
                source.Dispose();
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException(constructionFailure, cleanupFailure);
            }
            throw;
        }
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
        ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input, output,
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

    private static int ExtractMobile(string input, string output, string label, bool verbose,
        Func<string, List<ArchiveEntry>> list,
        ArchiveExtractionFormat format, CancellationToken cancellationToken)
    {
        AnsiConsole.MarkupLine($"[blue]{Markup.Escape(label)}[/] archive detected");
        var entries = list(input);
        AnsiConsole.MarkupLine($"Found [green]{entries.Count}[/] files");
        var count = 0;
        ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(input, output, format, entries.Count, (current, total) =>
        {
            count = current;
            if (verbose)
            {
                AnsiConsole.MarkupLine($"  [[{current}/{total}]] {Markup.Escape(entries[current - 1].FullName)}");
            }
        }), cancellationToken);
        return count;
    }
}
