using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Script;
using Slfx77.Multitool.Media.Models;

namespace NeversoftMultitool.CLI;

internal static class SkaterMeshCommand
{
    internal static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var profile = new Argument<string>("roster") { Description = CliHelp.Get("CLI.MeshSkater.Input") };
        var id = new Argument<string?>("id")
        {
            Arity = ArgumentArity.ZeroOrOne, Description = CliHelp.Get("CLI.MeshSkater.Id")
        };
        var format = MeshExportCliOptions.CreateFormatOption();
        var blender = MeshExportCliOptions.CreateBlenderHelperOption();
        var gbaAnimation = new Option<int?>("--gba-animation")
        {
            Description = CliHelp.Get("CLI.MeshSkater.GbaAnimation")
        };
        var listGbaAnimations = new Option<bool>("--list-gba-animations")
        {
            Description = CliHelp.Get("CLI.MeshSkater.ListGbaAnimations")
        };
        var ndsAnimation = new Option<int?>("--nds-animation")
        {
            Description = CliHelp.Get("CLI.MeshSkater.NdsAnimation")
        };
        var listNdsAnimations = new Option<bool>("--list-nds-animations")
        {
            Description = CliHelp.Get("CLI.MeshSkater.ListNdsAnimations")
        };
        var shopAnimation = new Option<string?>("--shop-animation")
        {
            Description = CliHelp.Get("CLI.MeshSkater.ShopAnimation")
        };
        var listShopAnimations = new Option<bool>("--list-shop-animations")
        {
            Description = CliHelp.Get("CLI.MeshSkater.ListShopAnimations")
        };
        var destination = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var command = new Command("skater", CliHelp.Get("CLI.MeshSkater.Help"));
        command.Arguments.Add(profile);
        command.Arguments.Add(id);
        command.Options.Add(destination);
        command.Options.Add(format);
        command.Options.Add(blender);
        command.Options.Add(gbaAnimation);
        command.Options.Add(listGbaAnimations);
        command.Options.Add(ndsAnimation);
        command.Options.Add(listNdsAnimations);
        command.Options.Add(shopAnimation);
        command.Options.Add(listShopAnimations);
        command.SetAction((parsed, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            var options = new ExportOptions(parsed.GetValue(destination)!, parsed.GetValue(format),
                parsed.GetValue(blender), parsed.GetValue(gbaAnimation), parsed.GetValue(listGbaAnimations),
                parsed.GetValue(shopAnimation), parsed.GetValue(listShopAnimations),
                parsed.GetValue(ndsAnimation), parsed.GetValue(listNdsAnimations));
            return Task.FromResult(Export(parsed.GetValue(profile)!, parsed.GetValue(id), options,
                parsed.InvocationConfiguration, token));
        });
        return command;
    }

    internal static string? FindPlayStationRoster(string input)
    {
        if (Directory.Exists(input)) return ThpsPsxInstall.FindExecutable(input);
        return ThpsPsxRoster.IsExecutable(Path.GetFileName(input)) ? input : null;
    }

    internal static P8SkaterCatalog.Entry SelectProject8Skater(P8SkaterCatalog catalog, string id)
    {
        if (catalog.FindEntry(id) is { } entry) return entry;
        throw new InvalidDataException(catalog.FindProfile(id) is { } profile
            ? CliHelp.Format("CLI.MeshSkater.UnavailableProject8Outfit", profile.DisplayName)
            : CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));
    }

    internal static IReadOnlyList<PspRemixSkaterPortraits.Actor>? ReadPspRoster(string input, CancellationToken token)
    {
        if (PspRemixSkaterPortraits.ReadInstall(input, token) is { } remix)
        {
            return remix;
        }

        var project8 = PspProject8SkaterPortraits.ReadInstall(input, token, includePosedPortrait: true);
        return project8.Count > 0 ? project8 : null;
    }

    internal static PspRemixSkaterPortraits.Actor SelectPspSkater(IReadOnlyList<PspRemixSkaterPortraits.Actor> roster,
        string id)
    {
        var actor = roster.FirstOrDefault(row => row.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));
        if (actor.ModelOwner is null)
        {
            var message = actor.IsProject8 ? "CLI.MeshSkater.UnavailableProject8PspOutfit" : "CLI.MeshSkater.UnavailableRemixOutfit";
            throw new InvalidDataException(CliHelp.Format(message, actor.Name));
        }
        return actor;
    }

    private sealed record ExportOptions(string Destination, string? Format, string? Blender,
        int? GbaAnimation, bool ListGbaAnimations, string? ShopAnimation, bool ListShopAnimations,
        int? NdsAnimation, bool ListNdsAnimations);

    private static int Export(string profile, string? id, ExportOptions options,
        InvocationConfiguration invocation, CancellationToken token)
    {
        var (destination, format, blender, gbaAnimation, listGbaAnimations, shopAnimation, listShopAnimations,
            ndsAnimation, listNdsAnimations) = options;
        if (id is not null && !MeshRenderCommand.IsValidSkaterId(id))
        {
            invocation.Error.WriteLine(CliHelp.Get("CLI.Console.MeshRender.InvalidSkaterId"));
            return 1;
        }
        if (!MeshExportCliOptions.TryParseFormat(format, out var selected))
        {
            invocation.Error.WriteLine(CliHelp.Get("CLI.MeshSkater.Format"));
            return 1;
        }
        try
        {
            token.ThrowIfCancellationRequested();
            if (ndsAnimation.HasValue || listNdsAnimations)
            {
                NdsSkaterExportCommand.RunAnimation(profile, id, ndsAnimation, listNdsAnimations,
                    gbaAnimation.HasValue || listGbaAnimations || shopAnimation is not null || listShopAnimations,
                    invocation.Output, Write, token);
                return 0;
            }
            if (shopAnimation is not null || listShopAnimations)
            {
                var conflictingOptions = gbaAnimation.HasValue || listGbaAnimations ||
                    shopAnimation is not null && listShopAnimations;
                SkaterShopAnimationCommand.Run(profile, id, shopAnimation, conflictingOptions, destination,
                    selected, invocation.Output, WriteExport, token);
                return 0;
            }
            if (gbaAnimation.HasValue || listGbaAnimations)
            {
                if (id is null)
                {
                    throw new ArgumentException(CliHelp.Get("CLI.MeshSkater.GbaAnimationRequiresId"));
                }
                if (gbaAnimation.HasValue && listGbaAnimations)
                {
                    throw new ArgumentException(CliHelp.Get("CLI.MeshSkater.GbaAnimationSelectionConflict"));
                }
                GbaSkaterExportCommand.RunAnimation(profile, id, gbaAnimation, invocation.Output, WriteGbaClip, token);
                return 0;
            }

            if (FindPlayStationRoster(profile) is { } executable)
            {
                var roster = ThpsPsxInstall.ReadRoster(executable, token);
                if (roster.Count == 0)
                    throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingRoster"));
                if (id is null)
                {
                    foreach (var entry in roster)
                        invocation.Output.WriteLine($"{Path.GetFileNameWithoutExtension(entry.GameplayFile)}\t{entry.Name}");
                    return 0;
                }
                var skater = roster.FirstOrDefault(entry =>
                    Path.GetFileNameWithoutExtension(entry.GameplayFile).Equals(id, StringComparison.OrdinalIgnoreCase));
                if (skater is null)
                    throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.UnknownPsxId", id));
                ExportPlayStation(executable, skater, id, Write, token);
            }
            else if (TryExportThps4Ps2(profile, id, invocation.Output, Write, token))
            {
                return 0;
            }
            else if (N64SkaterExportCommand.TryRun(profile, id, invocation.Output, Write, token))
            {
                return 0;
            }
            else if (P8SkaterCatalog.Find(profile, token) is { } project8)
            {
                if (id is null)
                {
                    if (project8.Entries.Count == 0)
                    {
                        throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingProject8Outfits"));
                    }
                    foreach (var entry in project8.Entries)
                    {
                        invocation.Output.WriteLine($"{entry.Id}\t{entry.DisplayName}");
                    }
                    return 0;
                }
                var actor = SelectProject8Skater(project8, id);
                Write(new MeshImportRequest
                {
                    Source = actor.Skin,
                    FileName = actor.Skin.EntryName,
                    OutputStem = actor.Id,
                    SourceKind = ModelSourceKind.XbxScene,
                    P8Skater = actor,
                    CancellationToken = token
                });
            }
            else if (ThawXenSkaterCatalog.Find(profile, token) is { } wasteland)
            {
                if (id is null)
                {
                    foreach (var entry in wasteland.Entries)
                    {
                        invocation.Output.WriteLine($"{entry.Id}\t{entry.DisplayName}");
                    }
                    return 0;
                }
                var actor = wasteland.FindEntry(id)
                    ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));
                var source = new FileSystemAssetSource(wasteland.ProfilePath);
                Write(new MeshImportRequest
                {
                    Source = source,
                    FileName = source.EntryName,
                    OutputStem = actor.Id,
                    SourceKind = ModelSourceKind.XbxScene,
                    ThawXenSkater = actor,
                    CancellationToken = token
                });
            }
            else if (Thps4PcSkaterCatalog.Find(profile, token) is { } windows)
            {
                if (windows.Entries.Count == 0)
                    throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingOutfits"));
                if (id is null)
                {
                    foreach (var entry in windows.Entries) invocation.Output.WriteLine($"{entry.Id}\t{entry.DisplayName}");
                    return 0;
                }
                var skater = windows.Entries.FirstOrDefault(entry => entry.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));
                var source = new FileSystemAssetSource(windows.ProfilePath);
                Write(new MeshImportRequest
                {
                    Source = source, FileName = source.EntryName, OutputStem = skater.Id, SourceKind = ModelSourceKind.XbxScene,
                    Thps4PcSkater = skater, CancellationToken = token
                });
            }
            else if (ReadPspRoster(profile, token) is { } pspRoster)
            {
                if (id is null)
                {
                    var outfits = pspRoster.Where(entry => entry.ModelOwner is not null).ToArray();
                    if (outfits.Length == 0)
                    {
                        var message = pspRoster.Any(actor => actor.IsProject8)
                            ? "CLI.MeshSkater.MissingProject8PspOutfits" : "CLI.MeshSkater.MissingRemixOutfits";
                        throw new InvalidDataException(CliHelp.Get(message));
                    }
                    foreach (var entry in outfits)
                    {
                        invocation.Output.WriteLine($"{entry.Id}\t{entry.Name}");
                    }
                    return 0;
                }
                var actor = SelectPspSkater(pspRoster, id);
                Write(new MeshImportRequest
                {
                    Source = actor.Artwork, FileName = actor.Artwork.EntryName, OutputStem = actor.Id,
                    SourceKind = ModelSourceKind.XbxScene, PspRemixSkater = actor, CancellationToken = token
                });
            }
            else if (Thug2XbxSkaterCatalog.Read(profile, token) is { } underground)
            {
                if (id is null)
                {
                    foreach (var entry in underground.FixedSkaters)
                    {
                        invocation.Output.WriteLine($"{entry.Id}\t{entry.DisplayName}");
                    }
                    return 0;
                }
                var skater = underground.FindFixedSkater(id)
                    ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));
                var source = new FileSystemAssetSource(underground.PhysicalSource);
                Write(new MeshImportRequest
                {
                    Source = source,
                    FileName = source.EntryName,
                    OutputStem = skater.Id,
                    SourceKind = ModelSourceKind.XbxScene,
                    Thug2Skater = new(underground, skater),
                    CancellationToken = token
                });
            }
            else if (DhjHandsetSkaterExportCommand.TryRun(profile, id, invocation.Output, new MeshExportRequest
                     {
                         OutputDirectory = destination,
                         Format = selected,
                         BlenderHelperPath = blender,
                         CancellationToken = token
                     }, ReportPublished) ||
                     NgageSkaterExportCommand.TryRun(profile, id, invocation.Output, WriteExport, token) ||
                     NdsSkaterExportCommand.TryRun(profile, id, invocation.Output, Write, token) ||
                     GbaSkaterExportCommand.TryRun(profile, id, invocation.Output, Write, token))
            {
                return 0;
            }
            else
            {
                ExportThps3Ps2(profile, id, invocation.Output, Write, token);
            }
            return 0;
        }
        catch (Exception e) when (!MeshExportCliOptions.HasPendingRetirement(e) &&
            e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException
                or ArgumentException or InvalidOperationException or FormatException)
        {
            invocation.Error.WriteLine(e.Message);
            return 1;
        }

        void Write(MeshImportRequest request) => WriteExport(request, null);

        void WriteExport(MeshImportRequest request, IReadOnlyList<string?>? protectedSourcePaths)
        {
            var stem = request.Thps4PcShopClip is not null || request.NdsSkaterClipIndex.HasValue ||
                request.PspProject8SelectorAction is not null ? request.OutputStem :
                request.Thps4Ps2Skater?.Entry.Id ?? request.Thps4PcSkater?.Id
                ?? request.Thug2Skater?.Profile.Id ?? request.ThawXenSkater?.Id ?? request.P8Skater?.Id
                ?? request.NdsSkater?.Id ?? request.PspRemixSkater?.Id
                ?? (request.SourceKind == ModelSourceKind.GbaModel ? request.OutputStem : null);
            MeshExportCliOptions.ExportRequest(request, destination, selected, blender, token, exportStem: stem,
                onPublished: ReportPublished, protectedSourcePaths: protectedSourcePaths);
        }

        void WriteGbaClip(GbaSkaterRoster.Entry rider, int clip)
        {
            var request = new GbaClipExportRequest(rider.Source, rider.Source.EntryName, rider.Id, clip,
                destination, rider.Id, selected, GltfExportIntent.Interchange, blender,
                ProtectedSourcePath: rider.Source.Backend.ArchivePath);
            var result = MeshExportCliOptions.ExecuteWithInputRetirement(() =>
                GbaClipExportOperations.Execute(request, ReportPublished, token));
            if (result.SkipReason is { } diagnostic)
            {
                throw new InvalidDataException(diagnostic);
            }
        }

        void ReportPublished(MeshExportResult result)
        {
            foreach (var path in result.OutputPaths)
            {
                invocation.Output.WriteLine(path);
            }
            foreach (var warning in result.Warnings)
            {
                invocation.Error.WriteLine(warning);
            }
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "The finally block disposes the catalog unless a pending writer has taken ownership.")]
    private static bool TryExportThps4Ps2(string input, string? id, TextWriter output,
        Action<MeshImportRequest> write, CancellationToken token)
    {
        var shop = MeshExportCliOptions.ExecuteWithInputRetirement(() => Thps4Ps2ShopCatalog.TryOpen(input, token));
        if (shop is null)
        {
            return false;
        }
        try
        {
            if (shop.Entries.Count == 0)
            {
                throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingPs2Outfits"));
            }
            if (id is null)
            {
                foreach (var entry in shop.Entries)
                {
                    output.WriteLine($"{entry.Id}\t{entry.DisplayName}");
                }
                return true;
            }
            var selected = shop.Find(id)
                ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));
            write(new MeshImportRequest
            {
                Source = shop.ProfileSource,
                FileName = shop.ProfileSource.EntryName,
                OutputStem = selected.Id,
                SourceKind = ModelSourceKind.Ps2Scene,
                Thps4Ps2Skater = new(shop, selected),
                CancellationToken = token
            });
            return true;
        }
        catch (Exception failure) when (MeshExportCliOptions.HasPendingRetirement(failure))
        {
            MeshExportCliOptions.RetainSourceBehindPending(failure, shop);
            shop = null;
            throw;
        }
        finally
        {
            shop?.Dispose();
        }
    }

    private static void ExportThps3Ps2(string input, string? id, TextWriter output,
        Action<MeshImportRequest> write, CancellationToken token)
    {
        var install = Thps3SkaterInstall.TryOpen(input, token);
        try
        {
            var profile = install?.Profile;
            if (profile is null)
            {
                // Keep explicit QB inputs usable when a caller supplies an individual extracted script.
                if (!File.Exists(input) || !Path.GetExtension(input).Equals(".qb", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingRoster"));
                }
                profile = new FileSystemAssetSource(input);
            }
            if (id is null)
            {
                var roster = Thps3ProRoster.Read(ScriptAssetParser.ParseQb(profile, token), token);
                foreach (var row in roster.Where(row => !row.Id.Equals("custom", StringComparison.OrdinalIgnoreCase)))
                {
                    output.WriteLine($"{row.Id}\t{row.DisplayName}");
                }
                return;
            }
            write(new MeshImportRequest
            {
                Source = profile, FileName = profile.EntryName, OutputStem = id, SourceKind = ModelSourceKind.RenderWareDff,
                Thps3SkaterId = id, CancellationToken = token
            });
        }
        catch (Exception failure) when (install is not null && MeshExportCliOptions.HasPendingRetirement(failure))
        {
            MeshExportCliOptions.RetainSourceBehindPending(failure, install);
            install = null;
            throw;
        }
        finally
        {
            install?.Dispose();
        }
    }

    private static void ExportPlayStation(string executable, ThpsPsxRoster.Entry skater, string outputStem,
        Action<MeshImportRequest> write, CancellationToken token)
    {
        var install = Path.GetDirectoryName(Path.GetFullPath(executable))!;
        var loose = ThpsPsxInstall.FindLoose(install, skater);
        var disc = loose is null && FileSystemAssetSource.FindRelativeFile(install, ThpsPsxInstall.DiscName) is { } wad
            ? ArchiveAssetBackend.TryOpen(wad) : null;
        try
        {
            AssetSource model = loose is not null ? new FileSystemAssetSource(loose)
                : ThpsPsxInstall.FindMember(disc, skater)
                    ?? throw new FileNotFoundException(CliHelp.Format("CLI.MeshSkater.MissingModel", skater.GameplayFile));
            write(new MeshImportRequest
            {
                Source = model, FileName = model.EntryName, OutputStem = outputStem,
                SourceKind = ModelSourceKind.Psx, PsxSkater = skater, CancellationToken = token
            });
        }
        catch (Exception failure) when (disc != null && MeshExportCliOptions.HasPendingRetirement(failure))
        {
            MeshExportCliOptions.RetainSourceBehindPending(failure, disc.FileSystem);
            disc = null;
            throw;
        }
        finally
        {
            disc?.FileSystem.Dispose();
        }
    }
}
