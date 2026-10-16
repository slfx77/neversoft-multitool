using System.CommandLine;
using System.Globalization;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Spectre.Console;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.CLI;

/// <summary>Explicit untimed THPS3 clip calls with source-bound, consistently anchored rasters.</summary>
public static class GbcSpriteAnimationCommand
{
    internal const int ExportStepLimit = 4096;
    internal const int ExportByteLimit = 32 * 1024 * 1024;
    internal const int ExportRasterByteLimit = 128 * 1024 * 1024;

    internal const string ExportInputPolicy =
        "Isolated explicit 27-byte object: selected group at byte 12, every other input byte zero, external slope-root shadow 0. Original 37A9 installs the requested clip/rate before step 0. This is not a native controller default or character selection.";

    internal const string ExportTimingPolicy =
        "Each ordered step is one explicit original 37BE call. Rate is the raw unsigned 8.8 counter increment per call (default 256); no frame duration, FPS, game controller schedule or hardware clock is inferred.";

    internal const string ExportCanvasPolicy =
        "All selected unique source frames share the union of their transformed source-origin bounds. The object origin remains fixed; raster placement uses each original origin minus the common canvas origin. PNGs are deduplicated by source frame/orientation/default group palette; updates retain their original order.";

    public static Command Create()
    {
        var input = new Argument<string>("input") { Description = "Verified THPS3 GBC cartridge" };
        var clip = new Option<string>("--clip")
        { Required = true, Description = "Registered bank 5 clip address, decimal or 0x-prefixed hexadecimal" };
        var context = new Option<int>("--context")
        { Required = true, Description = "Explicit source artwork group 0..4; uses its default palette" };
        var rate = new Option<int>("--rate")
        {
            DefaultValueFactory = _ => 256,
            Description = "Raw unsigned 8.8 increment 0..65535 per explicit update (default 256); no time unit implied"
        };
        var steps = new Option<int>("--steps")
        { DefaultValueFactory = _ => 120, Description = "1..4096 explicit updates (default 120)" };
        var output = new Option<string?>("-o", "--output")
        { Description = "Output directory (default TestOutput/gbc-sprite-animation)" };
        var command = new Command("gbc-sprite-animation",
            "Export untimed THPS3 sprite updates and source PNGs on a fixed canvas");
        command.Arguments.Add(input);
        command.Options.Add(clip);
        command.Options.Add(context);
        command.Options.Add(rate);
        command.Options.Add(steps);
        command.Options.Add(output);
        command.SetAction((result, token) => Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(clip)!,
            result.GetValue(context), result.GetValue(rate), result.GetValue(steps), result.GetValue(output), token)));
        return command;
    }

    internal static int Execute(string input, string clipText, int context, int rate = 256, int steps = 120,
        string? outputDirectory = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var clipAddress = ParseAddress(clipText);
            if ((uint)context >= 5)
            {
                throw new ArgumentOutOfRangeException(nameof(context), "THPS3 context must be 0..4");
            }

            if ((uint)rate > ushort.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(rate), "Rate must be 0..65535");
            }

            if (steps is < 1 or > ExportStepLimit)
            {
                throw new ArgumentOutOfRangeException(nameof(steps));
            }

            using var inputStream = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (inputStream.Length != GbcThps3SpriteClipCatalog.SupportedRomBytes)
            {
                throw new InvalidDataException("THPS3 sprite animation requires the verified 1 MiB cartridge");
            }

            var rom = new byte[(int)inputStream.Length];
            inputStream.ReadExactly(rom);
            var clips = GbcThps3SpriteClipCatalog.Load(rom, token);
            var clip = clips.GetClip(clipAddress);
            var sprites = GbcThps3SpriteCatalog.Load(rom, token);
            var seed = new byte[GbcThps3SpriteTimeline.NativeObjectBytes];
            seed[12] = (byte)context;
            var timeline = GbcThps3SpriteTimeline.Restore(clips, seed);
            var initial = timeline.CaptureState();
            var initialized = timeline.InitializeClip(clipAddress, (ushort)rate, token: token).State;
            var advanced = timeline.AdvanceFrames(steps, token: token);
            var sourceFrames = sprites.Contexts[context].Frames.ToDictionary(frame => frame.SourceFrameIndex);
            var keys = advanced.Steps.Select(step => (Frame: step.SourceFrameIndex, Flip: step.Orientation))
                .Distinct().OrderBy(key => key.Frame).ThenBy(key => key.Flip).ToArray();
            var layouts = new Dictionary<(int Frame, byte Flip), GbcThps3SpriteCatalog.Layout>();
            foreach (var key in keys)
            {
                token.ThrowIfCancellationRequested();
                if (!sourceFrames.TryGetValue(key.Frame, out var frame) || frame.Reference.Template is null ||
                    frame.Reference.Art is null)
                {
                    throw new InvalidDataException("Selected clip frame has no source artwork in the requested group");
                }

                layouts.Add(key, sprites.GetLayout(context, key.Frame, key.Flip));
            }

            var left = layouts.Values.Min(layout => layout.PixelOriginOffsetX);
            var top = layouts.Values.Min(layout => layout.PixelOriginOffsetY);
            var right = layouts.Values.Max(layout => checked(layout.PixelOriginOffsetX + layout.PixelWidth));
            var bottom = layouts.Values.Max(layout => checked(layout.PixelOriginOffsetY + layout.PixelHeight));
            var canvas = new Canvas(right - left, bottom - top, left, top, -left, -top);
            if (canvas.Width is < 1 or > 512 || canvas.Height is < 1 or > 512)
            {
                throw new InvalidDataException("THPS3 animation union canvas exceeds 512x512");
            }

            var rasterBytes = checked((long)canvas.Width * canvas.Height * 4 * keys.Length);
            if (rasterBytes > ExportRasterByteLimit)
            {
                throw new InvalidDataException("THPS3 animation raster plan exceeds 128 MiB");
            }

            var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "gbc-sprite-animation"));
            var sources =
                SourceSafeOutputFile.PrepareSources(GbcAudioEventsCommand.AdjacentSources(input, token), token);
            var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in new[]
                     {
                         "clip.bin", "palette.rgb555.bin", "initial-state.bin", "initialized-state.bin",
                         "final-state.bin"
                     })
            {
                Preflight(name);
            }

            foreach (var key in keys)
            {
                Preflight(GetRasterPath(key.Frame, key.Flip));
            }

            Preflight("gbc-sprite-animation-manifest.json");
            var files = new List<(string Path, byte[] Bytes)>();
            var artifacts = new List<Artifact>();
            var rasters = new List<Raster>();
            var total = 0;
            var paletteBytes = sprites.ReadPalette(context);
            var palette = new Palette(DescribeSource(sprites.Contexts[context].Palette.StoredSource!), "palette.rgb555.bin",
                paletteBytes.Length, Hash(paletteBytes), Convert.ToHexStringLower(paletteBytes));
            Add("clip.bin", "originalCountAndFrameWords", clips.ReadClipSource(clipAddress));
            Add(palette.Path, "packedDefaultGroupPalette", paletteBytes);
            Add("initial-state.bin", "explicitIsolatedInput", initial.NativeBytes.ToArray());
            Add("initialized-state.bin", "original37A9State", initialized.NativeBytes.ToArray());
            Add("final-state.bin", "finalOriginal37BEState", advanced.State.NativeBytes.ToArray());
            foreach (var key in keys)
            {
                token.ThrowIfCancellationRequested();
                var frame = sourceFrames[key.Frame];
                var layout = layouts[key];
                using var isolated = sprites.RenderFrameTransformed(context, key.Frame, key.Flip, token: token);
                var small = new byte[checked(isolated.Width * isolated.Height * 4)];
                isolated.CopyPixelDataTo(small);
                var rgba = new byte[checked(canvas.Width * canvas.Height * 4)];
                var x = layout.PixelOriginOffsetX - left;
                var y = layout.PixelOriginOffsetY - top;
                for (var row = 0; row < isolated.Height; row++)
                {
                    small.AsSpan(row * isolated.Width * 4, isolated.Width * 4)
                        .CopyTo(rgba.AsSpan(((y + row) * canvas.Width + x) * 4));
                }

                using var image = Image.LoadPixelData<Rgba32>(rgba, canvas.Width, canvas.Height);
                using var encoded = new MemoryStream();
                PngExporter.WriteImage(image, encoded, CancellationToken.None);
                var png = encoded.ToArray();
                var template = frame.Reference.Template!;
                var art = frame.Reference.Art!;
                var path = GetRasterPath(key.Frame, key.Flip);
                rasters.Add(new Raster(key.Frame, key.Flip, context, path, layout, x, y,
                    new FrameSource(DescribeSource(frame.Reference.Pointer), DescribeSource(template.Source), template.BoundsBytes,
                        template.Pieces,
                        art.IsCompressed, DescribeSource(art.StoredSource), art.DecodedBytes, art.DecodedSha256),
                    Hash(small), Hash(rgba), Hash(png)));
                Add(path, "sourceFrameOnUnionCanvas", png);
            }

            var updates = advanced.Steps.Select((step, index) => new Update(index, step.PreviousFrameIndex,
                clip.Frames[step.PreviousFrameIndex].RawWord, step.SourceFrameIndex, step.Orientation,
                step.PreviousAccumulator,
                step.Accumulator, step.CounterWrapped, step.Carry, step.Looped, step.Clamped,
                GetRasterPath(step.SourceFrameIndex, step.Orientation), State(step.State))).ToArray();
            var clipMetadata = new ClipRecord(DescribeSource(clip.Source), clip.Loop, clip.Frames,
                Array.AsReadOnly(clip.Owners.Select(owner =>
                        new Owner(owner.Role, DescribeSource(owner.Source), owner.Index, owner.Field, owner.RamAddress))
                    .ToArray()));
            var manifest = new Manifest(1, "thps3-gbc", Path.GetFileName(input), clips.RomSha256,
                GbcCartridgeHeader.Read(rom),
                ExportInputPolicy, ExportTimingPolicy, ExportCanvasPolicy, GbcThps3SpriteClipCatalog.GroupPolicy,
                new Selection(context, clipAddress, (ushort)rate, steps, GbcThps3SpriteCatalog.PalettePolicy),
                clipMetadata,
                State(initial), State(initialized), State(advanced.State), canvas, palette, rasters, updates,
                ExportStepLimit, ExportByteLimit, ExportRasterByteLimit, rasterBytes, artifacts.ToArray());
            Add("gbc-sprite-animation-manifest.json", "manifest", GbcAudioEventsCommand.SerializeBounded(manifest,
                GbcSpriteAnimationJsonContext.Default.Manifest, ExportByteLimit - total));
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                sources.RejectAliases(file.Path);
            }

            foreach (var file in files)
            {
                SourceSafeOutputFile.WriteTransactionally(file.Path, sources,
                    temporary => File.WriteAllBytes(temporary, file.Bytes), token);
            }

            AnsiConsole.MarkupLine(
                $"Exported [green]{steps}[/] untimed THPS3 updates and [green]{keys.Length}[/] source rasters to [green]{Markup.Escape(root)}[/]");
            return 0;

            void Preflight(string name)
            {
                token.ThrowIfCancellationRequested();
                var path = ArchiveExtractionPath.GetContainedPath(root, name, "THPS3 sprite animation");
                if (!paths.TryAdd(name, path))
                {
                    throw new InvalidDataException("Duplicate THPS3 animation output");
                }

                if (Directory.Exists(path))
                {
                    throw new InvalidDataException("THPS3 animation output is a directory");
                }

                for (var parent = Path.GetDirectoryName(path); parent != null; parent = Path.GetDirectoryName(parent))
                {
                    if (File.Exists(parent))
                    {
                        throw new InvalidDataException("THPS3 animation output parent is a file");
                    }
                }

                sources.RejectAliases(path);
            }

            void Add(string name, string kind, byte[] bytes)
            {
                token.ThrowIfCancellationRequested();
                if (bytes.Length > ExportByteLimit - total)
                {
                    throw new InvalidDataException("THPS3 animation export exceeds 32 MiB");
                }

                total += bytes.Length;
                files.Add((paths[name], bytes));
                if (kind != "manifest")
                {
                    artifacts.Add(new Artifact(name, kind, bytes.Length, Hash(bytes)));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
                                       or UnauthorizedAccessException or NotSupportedException or OverflowException)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    private static ushort ParseAddress(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var value = text.Trim();
        var hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (!ushort.TryParse(hex ? value.AsSpan(2) : value.AsSpan(),
                hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                CultureInfo.InvariantCulture, out var address))
        {
            throw new ArgumentException("Clip must be a 16-bit decimal or 0x-prefixed hexadecimal address",
                nameof(text));
        }

        return address;
    }

    private static string GetRasterPath(int frame, byte flip)
    {
        return $"frames/frame_{frame:D4}_flip_{flip:x2}.png";
    }

    private static SourceRecord DescribeSource(GbcThps3SpriteClipCatalog.Source source)
    {
        return new SourceRecord(source.Bank, source.Address, source.RomOffset, source.Bytes, source.Sha256);
    }

    private static SourceRecord DescribeSource(GbcThps3SpriteCatalog.Source source)
    {
        return new SourceRecord(source.Bank, source.Address, source.RomOffset, source.Bytes, source.Sha256);
    }

    private static StateRecord State(GbcThps3SpriteTimeline.Snapshot snapshot)
    {
        var bytes = snapshot.NativeBytes.ToArray();
        return new StateRecord(bytes.Length, Convert.ToHexStringLower(bytes), Hash(bytes), snapshot.SlopeRootShadow,
            snapshot.CommandOrdinal);
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal sealed record SourceRecord(byte Bank, ushort Address, int RomOffset, int Bytes, string Sha256);

    internal sealed record Owner(string Role, SourceRecord Source, int? Index, int? Field, ushort? RamAddress);

    internal sealed record ClipRecord(
        SourceRecord Source,
        bool Loop,
        IReadOnlyList<GbcThps3SpriteClipCatalog.FrameWord> Frames,
        IReadOnlyList<Owner> Owners);

    internal sealed record StateRecord(
        int Bytes,
        string Hex,
        string Sha256,
        ushort SlopeRootShadow,
        ulong CommandOrdinal);

    internal sealed record Selection(
        int ContextIndex,
        ushort ClipAddress,
        ushort Rate,
        int Steps,
        string PalettePolicy);

    internal sealed record Canvas(
        int Width,
        int Height,
        int PixelOriginOffsetX,
        int PixelOriginOffsetY,
        int ObjectAnchorX,
        int ObjectAnchorY);

    internal sealed record Palette(SourceRecord StoredSource, string Path, int Bytes, string Sha256, string Hex);

    internal sealed record FrameSource(
        SourceRecord Pointer,
        SourceRecord Template,
        IReadOnlyList<byte> BoundsBytes,
        IReadOnlyList<GbcThps3SpriteCatalog.Piece> Pieces,
        bool IsCompressed,
        SourceRecord Art,
        int DecodedBytes,
        string DecodedSha256);

    internal sealed record Raster(
        int SourceFrameIndex,
        byte Orientation,
        int GroupIndex,
        string Path,
        GbcThps3SpriteCatalog.Layout OriginalLayout,
        int CanvasX,
        int CanvasY,
        FrameSource Source,
        string IsolatedRgbaSha256,
        string CanvasRgbaSha256,
        string PngSha256);

    internal sealed record Update(
        int Index,
        int ClipFrameIndex,
        ushort RawWord,
        int SourceFrameIndex,
        byte Orientation,
        ushort PreviousAccumulator,
        ushort Accumulator,
        bool CounterWrapped,
        bool Carry,
        bool Looped,
        bool Clamped,
        string RasterPath,
        StateRecord After);

    internal sealed record Artifact(string Path, string Kind, int Bytes, string Sha256);

    internal sealed record Manifest(
        int SchemaVersion,
        string TitleId,
        string SourceName,
        string SourceSha256,
        GbcCartridgeHeader Header,
        string InputPolicy,
        string TimingPolicy,
        string CanvasPolicy,
        string GroupPolicy,
        Selection Selection,
        ClipRecord Clip,
        StateRecord InitialState,
        StateRecord InitializedState,
        StateRecord FinalState,
        Canvas Canvas,
        Palette Palette,
        IReadOnlyList<Raster> Rasters,
        IReadOnlyList<Update> Updates,
        int MaximumSteps,
        int MaximumOutputBytes,
        int MaximumRasterBytes,
        long PlannedRasterBytes,
        IReadOnlyList<Artifact> Artifacts);
}
