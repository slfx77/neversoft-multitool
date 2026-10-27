using System.CommandLine;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class PgSceneCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.PgSceneCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output")
        {
            DefaultValueFactory = _ => "TestOutput/pg-scene",
            Description = CliHelp.Get("CLI.Help.PgSceneCommand.Create.output.Help")
        };
        var area = new Option<int>("--area")
        { DefaultValueFactory = _ => -1, Description = CliHelp.Get("CLI.Help.PgSceneCommand.Create.area.Help") };
        var x = new Option<int>("--camera-x") { Description = CliHelp.Get("CLI.Help.PgSceneCommand.Create.x.Help") };
        var y = new Option<int>("--camera-y") { Description = CliHelp.Get("CLI.Help.PgSceneCommand.Create.y.Help") };
        var dataOnly = new Option<bool>("--data-only")
        { Description = CliHelp.Get("CLI.Help.PgSceneCommand.Create.dataOnly.Help") };
        var command = new Command("pg-scene",
            CliHelp.Get("CLI.Help.PgSceneCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(area);
        command.Options.Add(x);
        command.Options.Add(y);
        command.Options.Add(dataOnly);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!,
            result.GetValue(area), result.GetValue(x), result.GetValue(y), result.GetValue(dataOnly), token));
        });
        return command;
    }

    internal static int Execute(string input, string output, int area = -1, int cameraX = 0, int cameraY = 0,
        bool dataOnly = false, CancellationToken token = default)
    {
        try
        {
            var source = PgSceneSource.Read(input, token);
            if (area < -1 || area >= source.Data.Areas.Count || (dataOnly && (cameraX != 0 || cameraY != 0)))
            {
                throw new InvalidDataException("Choose a valid area; camera coordinates apply to rendered views.");
            }

            if (!dataOnly && !source.IsKnownOriginalPackage)
            {
                throw new InvalidDataException(
                    "Native scene rendering requires an audited original package. Use --data-only to inspect repacked data with recognized source classes.");
            }

            var data = source.Data;
            var profile = source.Profile;
            var pointChains = PgScenePointChainCache.Generate(source, token);
            var generated = pointChains.SelectMany(chain => chain.Segments).Where(segment => segment.Generated)
                .ToArray();
            var selected = data.Areas.Where(item => area == -1 || item.Index == area).ToArray();
            var plans = dataOnly
                ? []
                : selected.Select(item => PgSceneRenderer.Prepare(source, item.Index,
                    new PgSceneCamera(cameraX, cameraY), token)).ToArray();
            if (plans.Sum(plan => (long)plan.Calls.Count) > 500_000 ||
                plans.Sum(plan => plan.RasterWork) > 268_435_456 ||
                plans.Sum(plan => (long)plan.Profile.Width * plan.Profile.Height * 32) > 134_217_728)
            {
                throw new InvalidDataException("Selected scene views exceed the batch raster or metadata budget.");
            }

            var images = new List<(PgSceneImage Image, PgSceneExportImage Manifest)>();
            foreach (var bank in data.ImageBanks)
            {
                foreach (var image in bank.Images.Where(image => !image.Missing))
                {
                    images.Add((image,
                    new PgSceneExportImage("bank", bank.Slot, image.Index,
                        $"images/slot_{bank.Slot:D2}/image_{image.Index:D3}.png", image)));
                }
            }

            foreach (var item in data.Collectibles)
            {
                images.Add((item.Image,
                    new PgSceneExportImage("collectible", 3, item.Slot, $"images/collectibles/image_{item.Slot:D2}.png",
                        item.Image)));
            }

            foreach (var item in data.Backdrops.Where(item => item.Image is { Missing: false }))
            {
                images.Add((item.Image!,
                    new PgSceneExportImage("backdrop", -1, item.Index, $"images/backdrops/image_{item.Index:D2}.png",
                        item.Image!)));
            }

            var originals = Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(input))!).Take(16385)
                .ToArray();
            if (originals.Length > 16384 || originals.Sum(path => new FileInfo(path).Length) > 512L * 1024 * 1024)
            {
                throw new InvalidDataException("Adjacent original inventory exceeds the source-protection budget.");
            }

            var protectedSources = SourceSafeOutputFile.PrepareSources(originals.Append(input), token);
            var binaries = data.Resources
                .Select(resource => (Path: $"resources/resource_{resource.ResourceId:D3}.bin", resource.Bytes))
                .ToList();
            var manifest = new PgSceneExportManifest(1, Path.GetFullPath(input), source.PackageSha256,
                    source.IsKnownOriginalPackage,
                    profile, source.Resources, data, images.Select(item => item.Manifest).ToArray(),
                    selected.Select(item => item.Index).ToArray(),
                    plans.Select(plan =>
                        new PgSceneExportView(plan.Area, $"area_{plan.Area:D2}/scene.json", plan.Camera)).ToArray(),
                    [
                        PgSceneRenderer.State, PgSceneRenderer.TrianglePolicy,
                        "Native camera projection and culling retain source integer arithmetic. Gameplay, pickup motion and camera tracking are not simulated.",
                        "The data manifest retains all authored areas and image slots, including empty alternate-plane slots. Resource files retain their complete original bytes."
                    ])
            { PointChainCaches = pointChains };
            binaries.Add(("scene-data.json",
                JsonSerializer.SerializeToUtf8Bytes(manifest, PgSceneJsonContext.Default.PgSceneExportManifest)));
            foreach (var plan in plans)
            {
                binaries.Add(($"area_{plan.Area:D2}/scene.json",
                    JsonSerializer.SerializeToUtf8Bytes(plan, PgSceneJsonContext.Default.PgSceneRenderPlan)));
            }

            if (binaries.Sum(item => (long)item.Bytes.Length) > 134_217_728)
            {
                throw new InvalidDataException("Retained resources and scene manifests exceed the export byte budget.");
            }

            var destinations = images.Select(item => item.Manifest.File).Concat(binaries.Select(item => item.Path))
                .ToList();
            destinations.AddRange(generated.Select(image => image.File!));
            foreach (var areaIndex in plans.Select(plan => plan.Area))
            {
                destinations.AddRange(Enumerable.Range(0, 6)
                    .Select(layer => $"area_{areaIndex:D2}/layer_{layer:D2}.png"));
                destinations.Add($"area_{areaIndex:D2}/backdrop.png");
                destinations.Add($"area_{areaIndex:D2}/scene.png");
            }

            // Every selected view, manifest, source image and destination is validated before first publication.
            foreach (var destination in destinations)
            {
                token.ThrowIfCancellationRequested();
                protectedSources.RejectAliases(Path.Combine(output, destination));
            }

            foreach (var item in images)
            {
                Png(item.Manifest.File, item.Image.Width, item.Image.Height, item.Image.Pixels);
            }

            foreach (var image in generated)
            {
                Png(image.File!, image.Width, image.Height, image.Pixels);
            }

            foreach (var item in binaries)
            {
                SourceSafeOutputFile.WriteTransactionally(Path.Combine(output, item.Path), protectedSources,
                    temporary => File.WriteAllBytes(temporary, item.Bytes), token);
            }

            foreach (var plan in plans)
            {
                var rendered = PgSceneRenderer.Render(plan, token);
                Png($"area_{plan.Area:D2}/backdrop.png", plan.Profile.Width, plan.Profile.Height, rendered.Backdrop);
                for (var layer = 0; layer < rendered.Layers.Count; layer++)
                {
                    Png($"area_{plan.Area:D2}/layer_{layer:D2}.png", plan.Profile.Width, plan.Profile.Height,
                        rendered.Layers[layer]);
                }

                Png($"area_{plan.Area:D2}/scene.png", plan.Profile.Width, plan.Profile.Height, rendered.Composite);
            }

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.PgScene.Completed", data.Areas.Count, images.Count, generated.Length, plans.Length));
            return 0;

            void Png(string relative, int width, int height, byte[] pixels)
            {
                SourceSafeOutputFile.WriteTransactionally(
                    Path.Combine(output, relative), protectedSources,
                    temporary => ImageWriter.WritePng(temporary, width, height, pixels), token);
            }
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException or OverflowException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.PgScene.Failure", Markup.Escape(ex.Message)));
            return 1;
        }
    }
}
