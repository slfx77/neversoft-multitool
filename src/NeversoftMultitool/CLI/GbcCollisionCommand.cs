using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.Gbc;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Inspects source-bound initial THPS3 collision queries or vertical searches.</summary>
public static class GbcCollisionCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.GbcCollisionCommand.Create.input.Help") };
        var level = new Option<int>("--level") { Required = true, Description = CliHelp.Get("CLI.Help.GbcCollisionCommand.Create.level.Help") };
        var x = new Option<int>("--x")
        {
            Required = true,
            Description = CliHelp.Get("CLI.Help.GbcCollisionCommand.Create.x.Help")
        };
        var y = new Option<int>("--y")
        {
            Required = true,
            Description = CliHelp.Get("CLI.Help.GbcCollisionCommand.Create.y.Help")
        };
        var vertical = new Option<bool>("--vertical")
        {
            Description = CliHelp.Get("CLI.Help.GbcCollisionCommand.Create.vertical.Help")
        };
        var spanPosition = new Option<bool>("--span-position")
        {
            Description =
                CliHelp.Get("CLI.Help.GbcCollisionCommand.Create.spanPosition.Help")
        };
        var maxSteps = new Option<int?>("--max-steps")
        { Description = CliHelp.Get("CLI.Help.GbcCollisionCommand.Create.maxSteps.Help") };
        var height = new Option<int?>("--height-reduction")
        { Description = CliHelp.Get("CLI.Help.GbcCollisionCommand.Create.height.Help") };
        var plane = new Option<int?>("--active-plane")
        { Description = CliHelp.Get("CLI.Help.GbcCollisionCommand.Create.plane.Help") };
        var cc = new Option<int?>("--flag-cc") { Description = CliHelp.Get("CLI.Help.GbcCollisionCommand.Create.cc.Help") };
        var cd = new Option<int?>("--flag-cd") { Description = CliHelp.Get("CLI.Help.GbcCollisionCommand.Create.cd.Help") };
        var ce = new Option<int?>("--flag-ce")
        {
            Description =
                CliHelp.Get("CLI.Help.GbcCollisionCommand.Create.ce.Help")
        };
        var d1 = new Option<int?>("--flag-d1") { Description = CliHelp.Get("CLI.Help.GbcCollisionCommand.Create.d1.Help") };
        var output = new Option<string?>("-o", "--output")
        { Description = CliHelp.Get("CLI.Help.GbcCollisionCommand.Create.output.Help") };
        var command = new Command("gbc-collision",
            CliHelp.Get("CLI.Help.GbcCollisionCommand.Create.command.Help"));
        command.Arguments.Add(input);
        foreach (var option in new Option[]
                     { level, x, y, height, plane, cc, cd, ce, d1, vertical, maxSteps, spanPosition, output })
        {
            command.Options.Add(option);
        }

        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!,
            new Options(result.GetValue(level), result.GetValue(x), result.GetValue(y), result.GetValue(height),
                result.GetValue(plane), result.GetValue(cc), result.GetValue(cd), result.GetValue(ce),
                result.GetValue(d1),
                result.GetValue(vertical), result.GetValue(maxSteps), result.GetValue(spanPosition)),
            result.GetValue(output), token));
        });
        return command;
    }

    internal static int Execute(string input, Options options, string? outputFile, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            ArgumentNullException.ThrowIfNull(options);
            if (options is { Vertical: false, MaximumSteps: not null })
            {
                throw new ArgumentException("--max-steps requires --vertical");
            }

            if (options is { SpanPosition: true, Vertical: false })
            {
                throw new ArgumentException("--span-position requires --vertical");
            }

            if (options.Vertical && (options.FlagCc.HasValue || options.FlagCd.HasValue || options.FlagCe.HasValue ||
                                     options.FlagD1.HasValue))
            {
                throw new ArgumentException(
                    "Vertical search clears its native sticky flags; --flag-* inputs apply only to direct queries");
            }

            if (options.MaximumSteps is < 1 or > 4096)
            {
                throw new ArgumentOutOfRangeException(nameof(options), "Maximum steps must be 1..4096");
            }

            if ((uint)options.Level >= GbcThps3LevelCatalog.LevelCount)
            {
                throw new ArgumentOutOfRangeException(nameof(options), "Level must be 0..8");
            }

            var mapX = U16(options.X, "x");
            var mapY = U16(options.Y, "y");
            var height = U16(options.HeightReduction ?? 0, "height-reduction");
            var active = Byte(options.ActivePlane ?? 0, "active-plane");
            var flags = new GbcThps3Collision.SearchFlags(Byte(options.FlagCc ?? 0, "flag-cc"),
                Byte(options.FlagCd ?? 0, "flag-cd"), Byte(options.FlagCe ?? 0, "flag-ce"),
                Byte(options.FlagD1 ?? 0, "flag-d1"));
            using var source = GbcCartridgeInput.Open(input, token,
                static length => length == 1048576);
            if (source.Length != 1048576)
            {
                throw new InvalidDataException("Unsupported THPS3 GBC cartridge extent");
            }

            var rom = new byte[(int)source.Length];
            source.ReadExactly(rom);
            var levels = GbcThps3LevelCatalog.Load(rom, token);
            var path = Path.GetFullPath(outputFile ?? Path.Combine("TestOutput", "gbc-collision",
                options.Vertical ? "gbc-collision-vertical.json" : "gbc-collision.json"));
            var sources = SourceSafeOutputFile.PrepareSources(AdjacentSources(input, token), token);
            if (Directory.Exists(path))
            {
                throw new InvalidDataException("Collision output is a directory");
            }

            for (var parent = Path.GetDirectoryName(path); parent != null; parent = Path.GetDirectoryName(parent))
            {
                if (File.Exists(parent))
                {
                    throw new InvalidDataException("Collision output parent is a file");
                }
            }

            sources.RejectAliases(path);
            var collision = new GbcThps3Collision(levels, token);
            if (options.Vertical)
            {
                var search = collision.SearchVertical(options.Level, mapX, mapY, active, height,
                    options.MaximumSteps ?? 512, token);
                var verticalDefaults = new List<string>();
                if (options.HeightReduction is null)
                {
                    verticalDefaults.Add("height-reduction");
                }

                if (options.ActivePlane is null)
                {
                    verticalDefaults.Add("active-plane");
                }

                if (options.MaximumSteps is null)
                {
                    verticalDefaults.Add("max-steps");
                }

                GbcThps3Collision.AnchorResult? verticalAnchor =
                    search is { RestoredWorldYOffset: false, A: >= 0x10 and <= 0x35 }
                        ? GbcThps3Collision.ReconstructAnchor(search.A, search.BC, search.DE)
                        : null;
                SpanInspection? spanInspection = null;
                if (options.SpanPosition)
                {
                    var math = GbcThps3SpanPosition.Load(rom, token);
                    spanInspection = new SpanInspection(verticalAnchor.HasValue ? "evaluated" : "noLargerClassAnchor",
                        GbcThps3SpanPosition.CoordinatePolicy, GbcThps3SpanPosition.ResultPolicy,
                        Array.AsReadOnly<GbcThps3SpanPosition.Source>([math.TableSource, math.MathSource, math.ConsumerSource]),
                        verticalAnchor.HasValue ? math.Evaluate(verticalAnchor.Value, mapX, mapY, token) : null);
                }

                var verticalInspection = new VerticalInspection(1, "verticalSearch", Path.GetFileName(input),
                    collision.RomSha256, GbcThps3Collision.VerticalScope, GbcThps3Collision.VerticalCoordinatePolicy,
                    GbcThps3Collision.LookupCapPolicy,
                    "Omitted inputs use full initial-map height, plane 0 and a 512-operation bound. The original search clears its four sticky flags on entry. These inputs do not claim a current gameplay state.",
                    verticalDefaults.AsReadOnly(), search, verticalAnchor, spanInspection);
                var verticalBytes = JsonSerializer.SerializeToUtf8Bytes(verticalInspection,
                    GbcCollisionJsonContext.Default.VerticalInspection);
                if (verticalBytes.Length > 8 * 1024 * 1024)
                {
                    throw new InvalidDataException("Vertical collision inspection exceeds 8 MiB");
                }

                token.ThrowIfCancellationRequested();
                sources.RejectAliases(path);
                SourceSafeOutputFile.WriteTransactionally(path, sources,
                    temporary => File.WriteAllBytes(temporary, verticalBytes), token);
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbcCollision.Completed", search.Steps.Count, Markup.Escape(path)));
                return 0;
            }

            var query = collision.Query(options.Level, mapX, mapY, height, token);
            var classification = GbcThps3Collision.Classify(query.HL, active, flags);
            GbcThps3Collision.AnchorResult? anchor = classification.A is >= 0x10 and <= 0x35
                ? GbcThps3Collision.ReconstructAnchor(classification.A, query.BC, query.DE)
                : null;
            var defaults = new List<string>();
            foreach (var (name, value) in new[]
                     {
                         ("height-reduction", options.HeightReduction),
                         ("active-plane", options.ActivePlane), ("flag-cc", options.FlagCc),
                         ("flag-cd", options.FlagCd),
                         ("flag-ce", options.FlagCe), ("flag-d1", options.FlagD1)
                     })
            {
                if (!value.HasValue)
                {
                    defaults.Add(name);
                }
            }

            var inspection = new Inspection(1, Path.GetFileName(input), collision.RomSha256,
                "Initial authored collision-map query, sticky class filtering and larger-class anchor reconstruction; no movement, curve equation, dynamic map or object collision simulation",
                GbcThps3Collision.QueryCoordinatePolicy, GbcThps3Collision.LookupCapPolicy,
                GbcThps3Collision.FlagPolicy, GbcThps3Collision.AnchorCoordinatePolicy,
                "Omitted optional state values are explicitly zero: full initial-map lookup height, active plane 0 and clear sticky flags. These defaults do not claim to reproduce a current gameplay state.",
                new Inputs(options.Level, mapX, mapY, height, active, flags, defaults.AsReadOnly()), query,
                classification, anchor);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(inspection, GbcCollisionJsonContext.Default.Inspection);
            if (bytes.Length > 64 * 1024)
            {
                throw new InvalidDataException("Collision inspection exceeds 64 KiB");
            }

            token.ThrowIfCancellationRequested();
            sources.RejectAliases(path);
            SourceSafeOutputFile.WriteTransactionally(path, sources, temporary => File.WriteAllBytes(temporary, bytes),
                token);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbcCollision.Completed2", options.Level, mapX, mapY, Markup.Escape(path)));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
                                       or UnauthorizedAccessException or NotSupportedException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static ushort U16(int value, string name)
    {
        return (uint)value <= ushort.MaxValue
            ? (ushort)value
            : throw new ArgumentOutOfRangeException(name, "Expected 0..65535");
    }

    private static byte Byte(int value, string name)
    {
        return (uint)value <= byte.MaxValue
            ? (byte)value
            : throw new ArgumentOutOfRangeException(name, "Expected 0..255");
    }

    private static IEnumerable<string> AdjacentSources(string input, CancellationToken token)
    {
        var count = 0;
        long bytes = 0;
        foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(input))!))
        {
            token.ThrowIfCancellationRequested();
            bytes += new FileInfo(path).Length;
            if (++count > 4096 || bytes > 128 * 1024 * 1024)
            {
                throw new InvalidDataException("Collision adjacent source inventory exceeds its bound");
            }

            yield return path;
        }
    }

    internal sealed record Options(
        int Level,
        int X,
        int Y,
        int? HeightReduction = null,
        int? ActivePlane = null,
        int? FlagCc = null,
        int? FlagCd = null,
        int? FlagCe = null,
        int? FlagD1 = null,
        bool Vertical = false,
        int? MaximumSteps = null,
        bool SpanPosition = false);

    internal sealed record Inputs(
        int Level,
        ushort MapX,
        ushort MapY,
        ushort HeightReductionD812,
        byte ActivePlaneD7D0,
        GbcThps3Collision.SearchFlags Flags,
        IReadOnlyList<string> DefaultedOptions);

    internal sealed record Inspection(
        int SchemaVersion,
        string SourceName,
        string SourceSha256,
        string Scope,
        string QueryCoordinatePolicy,
        string LookupCapPolicy,
        string FlagPolicy,
        string AnchorCoordinatePolicy,
        string DefaultsPolicy,
        Inputs Inputs,
        GbcThps3Collision.QueryResult Query,
        GbcThps3Collision.Classification Classification,
        GbcThps3Collision.AnchorResult? Anchor);

    internal sealed record VerticalInspection(
        int SchemaVersion,
        string Mode,
        string SourceName,
        string SourceSha256,
        string Scope,
        string CoordinatePolicy,
        string LookupCapPolicy,
        string DefaultsPolicy,
        IReadOnlyList<string> DefaultedOptions,
        GbcThps3Collision.VerticalResult Search,
        GbcThps3Collision.AnchorResult? Anchor,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        SpanInspection? SpanPosition = null);

    internal sealed record SpanInspection(
        string Status,
        string CoordinatePolicy,
        string ResultPolicy,
        IReadOnlyList<GbcThps3SpanPosition.Source> Sources,
        GbcThps3SpanPosition.Result? Result);
}
