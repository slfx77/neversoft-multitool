using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Nds;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports standard and particle images, plus source-owned cartridge and handset images.</summary>
public static class ImageCommand
{
    private const string NdsBankSuffix = ".textureinfo.bin";

    /// <summary>Creates the image command with a presentation catalog retained for its later invocation.</summary>
    /// <returns>The command with its existing arguments, defaults and export policy.</returns>
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.ImageCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.ImageCommand.Create.output.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var verbose = new Option<bool>("-v", "--verbose") { Description = CliHelp.Get("CLI.Help.ImageCommand.Create.verbose.Help") };
        var entry = new Option<string?>("--entry") { Description = CliHelp.Get("CLI.Help.ImageCommand.Create.entry.Help") };
        var command = new Command("image",
            CliHelp.Get("CLI.Help.ImageCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(verbose);
        command.Options.Add(entry);
        command.SetAction((result, token) => Task.FromResult(ExecuteCore(
            result.GetValue(input)!, result.GetValue(output)!, result.GetValue(verbose), result.GetValue(entry),
            catalog, token)));
        return command;
    }

    /// <summary>Runs the existing image export with the current application catalog.</summary>
    /// <param name="input">The original file, directory or archive.</param>
    /// <param name="output">The existing output directory policy.</param>
    /// <param name="verbose">Whether to report each successfully exported image.</param>
    /// <param name="token">The original discovery and conversion cancellation token.</param>
    /// <returns>Zero for successful conversion; one for an empty batch or any reported failure.</returns>
    /// <exception cref="OperationCanceledException">The original cancellation boundary is reached.</exception>
    internal static int Execute(string input, string output, bool verbose, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return ExecuteCore(input, output, verbose, null, CliHelp.Catalog, token);
    }

    /// <summary>Retains one presentation catalog while preserving the existing discovery and export behavior.</summary>
    /// <param name="input">The original file, directory or archive.</param>
    /// <param name="output">The existing output directory policy.</param>
    /// <param name="verbose">Whether to report each successfully exported image.</param>
    /// <param name="entryPath">An optional exact DS texture bank path inside a cartridge or GOB.</param>
    /// <param name="catalog">The catalog captured for this invocation.</param>
    /// <param name="token">The original discovery and conversion cancellation token.</param>
    /// <returns>The unchanged success, empty and failure exit codes.</returns>
    /// <exception cref="OperationCanceledException">The original cancellation boundary is reached.</exception>
    private static int ExecuteCore(string input, string output, bool verbose, string? entryPath, IStringCatalog catalog,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var written = 0;
        var failures = 0;
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        SourceSafeOutputFile.PreparedSources? folderSources = null;
        try
        {
            if (entryPath is not null)
            {
                if (!File.Exists(input) || !(OrdinalFileName.HasExtension(input, ".nds") ||
                                            OrdinalFileName.HasExtension(input, ".gob")))
                {
                    throw new ArgumentException(catalog.GetString("CLI.Image.NdsEntryInputRequired"));
                }

                using var archive = ArchiveFileSystem.TryOpen(input);
                if (archive is null)
                {
                    throw new InvalidDataException(catalog.GetString("CLI.Image.UnsupportedInput"));
                }

                ExportSelectedNdsBank(archive, entryPath);
            }
            else if (Directory.Exists(input))
            {
                var root = Path.GetFullPath(input);
                var outputRoot = Path.GetFullPath(output);
                var comparison = OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;
                var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Where(TextureSourceDecoding.IsSingleImageFileName)
                    .Where(path => outputRoot.Equals(root, comparison) ||
                                   !path.StartsWith(outputRoot + Path.DirectorySeparatorChar, comparison))
                    .OrderBy(path => path, StringComparer.Ordinal).ToArray();
                folderSources = SourceSafeOutputFile.PrepareSources(files, token);
                foreach (var file in files)
                {
                    Export(() => File.OpenRead(file), Path.GetRelativePath(root, file), []);
                }
            }
            else if (File.Exists(input) && TextureSourceDecoding.IsSingleImageFileName(input))
            {
                Export(() => File.OpenRead(input), Path.GetFileName(input), [input]);
            }
            else if (File.Exists(input) && OrdinalFileName.HasExtension(input, ".gbc"))
            {
                // Retain the loose cartridge through completion to protect the source during export.
                using var cartridge = File.OpenRead(input);
                if (cartridge.Length is not (1_048_576 or 2_097_152))
                {
                    throw new InvalidDataException(catalog.GetString("CLI.Image.UnsupportedGbc"));
                }

                written = ExportCartridgeImages(new FileSystemAssetSource(input), Path.GetFileName(input),
                    output, verbose, catalog, token);
            }
            else if (File.Exists(input) && OrdinalFileName.HasSuffix(input, NdsBankSuffix))
            {
                ExportNdsBank(new FileSystemAssetSource(input), Path.GetFileName(input), [input], explicitlySelected: true);
            }
            else if (File.Exists(input))
            {
                using var archive = ArchiveFileSystem.TryOpen(input);
                if (archive == null)
                {
                    throw new InvalidDataException(catalog.GetString("CLI.Image.UnsupportedInput"));
                }

                Visit(archive, Path.GetFileName(input), GetArchiveSourcePaths(archive.Type));
            }
            else
            {
                throw new FileNotFoundException(catalog.GetString("CLI.Image.InputNotFound"), input);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            WriteMessage(catalog, "CLI.Image.ExportFailed", Markup.Escape(ex.Message));
            return 1;
        }

        WriteMessage(catalog, "CLI.Image.Summary", written, failures);
        return written == 0 || failures != 0 ? 1 : 0;

        IReadOnlyList<string> GetArchiveSourcePaths(ArchiveAssetType type) => type switch
        {
            ArchiveAssetType.Pak => PakArchive.GetProtectedSourcePaths(input),
            ArchiveAssetType.Gob => [input, GobArchive.GetIndexPath(input)],
            _ => [input]
        };

        void ExportSelectedNdsBank(IArchiveFileSystem archive, string selector)
        {
            var parts = selector.Split("::", StringSplitOptions.None);
            var bankPath = AssetSource.NormalizeRelativeCompanionPath(parts[^1]);
            if (bankPath is null || !OrdinalFileName.HasSuffix(bankPath, NdsBankSuffix) ||
                ArchiveAssetBackend.TryBorrowLegacy(archive) is not { } backend)
            {
                throw new ArgumentException(catalog.GetString("CLI.Image.NdsEntryInvalid"));
            }

            var prefix = Path.GetFileName(input);
            if (archive.Type == ArchiveAssetType.Gob && parts.Length == 1)
            {
                ExportExactBank(backend, bankPath, prefix, GetArchiveSourcePaths(archive.Type));
                return;
            }

            if (archive.Type != ArchiveAssetType.Nds || parts.Length != 2 ||
                AssetSource.NormalizeRelativeCompanionPath(parts[0]) is not { } gobPath ||
                !OrdinalFileName.HasExtension(gobPath, ".gob"))
            {
                throw new ArgumentException(catalog.GetString("CLI.Image.NdsEntryInvalid"));
            }

            var gobEntry = NdsCartridgeInputs.FindOccurrence(backend, gobPath, catalog, token);
            _ = NdsCartridgeInputs.FindOccurrence(backend, GobArchive.GetIndexPath(gobPath).Replace('\\', '/'),
                catalog, token);
            using var child = archive.TryOpenNested(gobEntry, token);
            if (child?.Type != ArchiveAssetType.Gob || ArchiveAssetBackend.TryBorrowLegacy(child) is not { } gob)
            {
                throw new InvalidDataException(catalog.Format("CLI.Image.NdsInvalidGob", gobPath));
            }

            ExportExactBank(gob, bankPath, prefix + "::" + gobEntry.FullName, [input]);
        }

        void ExportExactBank(ArchiveAssetBackend gob, string bankPath, string prefix, IReadOnlyList<string> sources)
        {
            var entry = NdsCartridgeInputs.FindOccurrence(gob, bankPath, catalog, token);
            ExportNdsBank(new ArchiveAssetSource(gob, entry), prefix + "::" + entry.FullName, sources,
                explicitlySelected: true);
        }

        void Visit(IArchiveFileSystem archive, string prefix, IReadOnlyList<string> sources)
        {
            var backend = archive.Type switch
            {
                ArchiveAssetType.Jar or ArchiveAssetType.Gob => ArchiveAssetBackend.TryBorrowLegacy(archive),
                ArchiveAssetType.Zip => ArchiveAssetBackend.TryBorrow(archive, includeCut: false, includeZip: true),
                _ => null
            };
            foreach (var entry in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                var relativePath = prefix + "::" + entry.FullName;
                if (TextureSourceDecoding.IsSingleImageFileName(entry.Name))
                {
                    Export(() => archive.OpenRead(entry, token), relativePath, sources);
                }
                else if (backend?.Type == ArchiveAssetType.Jar && Thps4J2MeSpriteFile.IsSpriteTable(entry.Name))
                {
                    ExportHandsetSprites(new ArchiveAssetSource(backend, entry), relativePath);
                }
                else if (backend?.Type == ArchiveAssetType.Gob && OrdinalFileName.HasSuffix(entry.Name, NdsBankSuffix))
                {
                    ExportNdsBank(new ArchiveAssetSource(backend, entry), relativePath, sources);
                }
                else if (backend?.Type == ArchiveAssetType.Zip && OrdinalFileName.HasExtension(entry.Name, ".gbc"))
                {
                    ExportArchivedCartridge(new ArchiveAssetSource(backend, entry), relativePath);
                }
                else
                {
                    using var nested = archive.TryOpenNested(entry, token);
                    if (nested != null)
                    {
                        Visit(nested, relativePath, sources);
                    }
                }
            }
        }

        void ExportArchivedCartridge(ArchiveAssetSource source, string relativePath)
        {
            if (source.Entry.Size is not (1_048_576 or 2_097_152) || source.Entry.CompressedSize > int.MaxValue ||
                !GbcTextureCatalog.IsSupported(GbcTextureSourceCache.ReadCartridge(source, token)))
            {
                return;
            }

            var textures = GbcTextureSourceCache.Get(source, token);
            var directory = GbcTextureOutput.GetOutputDirectory(output, relativePath, true, textures);
            if (!destinations.Add(directory))
            {
                throw new InvalidDataException(catalog.Format("CLI.Image.OutputCollision", relativePath));
            }

            written += ExportCartridgeImages(source, relativePath, output, verbose, catalog, token);
        }

        void ExportNdsBank(AssetSource source, string relativePath, IReadOnlyList<string> sources,
            bool explicitlySelected = false)
        {
            token.ThrowIfCancellationRequested();
            if (!NdsTextureCompanions.TryParseBank(source, source.ReadBytes(), out var textures, out var readTexels, token))
            {
                if (explicitlySelected)
                {
                    ReportInvalid(relativePath, catalog.GetString("CLI.Image.NdsInvalidTextureBank"));
                }
                return;
            }

            if (source is FileSystemAssetSource loose)
            {
                sources = [.. sources, .. textures.Select(texture => loose.TryResolveCompanionPath(
                    NdsTextureCompanions.TexelName(texture.PixelId))).OfType<string>().Distinct()];
            }

            var directory = StandardImagePaths.GetBankDirectory(output, relativePath, createSubdirectories: true);
            var stem = Path.GetFileNameWithoutExtension(source.EntryName);
            for (var index = 0; index < textures.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var texture = textures[index];
                var name = NdsTextureOutput.GetFileName(stem, index, texture.PixelId);
                var imagePath = relativePath + "::" + name;
                var texels = readTexels(texture.PixelId);
                if (texels is null)
                {
                    ReportInvalid(imagePath, catalog.GetString("CLI.Image.NdsInvalidTextureBank"));
                    continue;
                }

                byte[] pixels;
                try
                {
                    pixels = NdsTextureDecoder.Decode(texture, texels);
                }
                catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
                {
                    ReportInvalid(imagePath, error.Message);
                    continue;
                }

                WriteImage(Path.Combine(directory, name), imagePath, texture.Width, texture.Height, pixels, sources);
            }
        }

        void ExportHandsetSprites(ArchiveAssetSource source, string relativePath)
        {
            IReadOnlyList<Thps4J2MeSprite> sprites;
            try
            {
                sprites = Thps4J2MeTextureSet.Read(source, token);
            }
            catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
            {
                ReportInvalid(relativePath, error.Message);
                return;
            }

            if (sprites.Count == 0)
            {
                return;
            }

            var directory = StandardImagePaths.GetBankDirectory(output, relativePath, createSubdirectories: true);
            foreach (var sprite in sprites)
            {
                token.ThrowIfCancellationRequested();
                var name = Thps4J2MeTextureSet.GetSpriteFileName(sprite.Index);
                WriteImage(Path.Combine(directory, name), relativePath + "::" + name, sprite.Width, sprite.Height,
                    sprite.Pixels, [input]);
            }
        }

        void Export(Func<Stream> open, string relativePath, IReadOnlyList<string> sources)
        {
            token.ThrowIfCancellationRequested();
            Ps2TexResult parsed;
            using (var inputStream = open())
            {
                parsed = TextureSourceDecoding.ParseSingleImageInput(inputStream, relativePath, token);
            }
            if (!parsed.Success)
            {
                ReportInvalid(relativePath, parsed.ErrorMessage ?? catalog.GetString("CLI.Image.DecodeFailed"));
                return;
            }

            var image = parsed.Textures[0];
            WriteImage(StandardImagePaths.GetOutputPath(output, relativePath), relativePath, image.Width, image.Height,
                image.Pixels!, sources);
        }

        void ReportInvalid(string relativePath, string error)
        {
            failures++;
            WriteMessage(catalog, "CLI.Image.InvalidImage", Markup.Escape(relativePath), Markup.Escape(error));
        }

        void WriteImage(string destination, string relativePath, int width, int height, byte[] pixels,
            IReadOnlyList<string> sources)
        {
            if (!destinations.Add(destination))
            {
                throw new InvalidDataException(string.Format(CultureInfo.CurrentCulture,
                    catalog.GetString("CLI.Image.OutputCollision"), relativePath));
            }

            if (folderSources != null)
            {
                SourceSafeOutputFile.WriteTransactionally(destination, folderSources,
                    path => ImageWriter.WritePng(path, width, height, pixels), token);
            }
            else
            {
                SourceSafeOutputFile.WriteTransactionally(destination, sources,
                    path => ImageWriter.WritePng(path, width, height, pixels), token);
            }

            written++;
            if (verbose)
            {
                WriteMessage(catalog, "CLI.Image.ConvertedImage", Markup.Escape(relativePath), width, height);
            }
        }
    }

    private static int ExportCartridgeImages(AssetSource source, string relativePath, string output, bool verbose,
        IStringCatalog catalog, CancellationToken token)
    {
        var request = new TextureExtractionRequest(source, source.EntryName, relativePath, TextureFileFormat.GbcImages, output,
            CreateSubdirectories: true, WriteDds: false, WriteMipAtlas: false);
        var result = TextureExtractionOperations.Execute(request, token);
        if (!result.Success)
        {
            throw new InvalidDataException(result.ErrorMessage ?? catalog.GetString("CLI.Image.DecodeFailed"));
        }

        if (verbose)
        {
            foreach (var entry in GbcTextureSourceCache.Get(source, token).Entries)
            {
                token.ThrowIfCancellationRequested();
                WriteMessage(catalog, "CLI.Image.ConvertedImage", Markup.Escape(relativePath + "::" + entry.RelativePngPath),
                    entry.Width, entry.Height);
            }
        }

        return result.TexturesWritten;
    }

    /// <summary>Writes localized captions while preserving numeric culture and escaped original values.</summary>
    /// <param name="catalog">The catalog captured for this invocation.</param>
    /// <param name="key">The composite-format resource key.</param>
    /// <param name="arguments">Original values, with any untrusted markup already escaped.</param>
    private static void WriteMessage(IStringCatalog catalog, string key, params object?[] arguments)
    {
        var text = string.Format(CultureInfo.CurrentCulture, catalog.GetString(key), arguments);
        AnsiConsole.MarkupLine(catalog is StringCatalog { PseudoLocalize: true } ? "[" + text + "]" : text);
    }
}
