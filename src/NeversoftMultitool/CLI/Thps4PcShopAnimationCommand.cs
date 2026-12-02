// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.CLI;

/// <summary>Runs the explicit animation choices authored for a named THPS4 Windows shop actor.</summary>
internal static class Thps4PcShopAnimationCommand
{
    internal static void Run(string input, string id, string? clipName, string destination, MeshOutputFormat format,
        TextWriter output, Action<MeshImportRequest, IReadOnlyList<string?>> write, CancellationToken token)
    {
        var catalog = Thps4PcSkaterCatalog.Find(input, token)
            ?? throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.ShopAnimationRequiresWindows"));
        var actor = catalog.Entries.FirstOrDefault(entry => entry.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));

        if (clipName is null)
        {
            if (actor.ShopClips.Count == 0)
            {
                throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.ShopAnimationUnavailable", actor.DisplayName));
            }
            foreach (var clip in actor.ShopClips)
            {
                output.WriteLine(clip.Name);
            }
            return;
        }

        var selected = actor.FindShopClip(clipName)
            ?? throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.UnknownShopAnimation", clipName, actor.DisplayName));
        if (!MeshRenderCommand.IsValidSkaterId(selected.Name))
        {
            throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.UnknownShopAnimation", clipName, actor.DisplayName));
        }
        var source = new FileSystemAssetSource(catalog.ProfilePath);
        var stem = $"{actor.Id}__{selected.Name}";
        var inputs = actor.ShopClipInputs(source.FileSystemPath, selected);
        if (format is MeshOutputFormat.Glb or MeshOutputFormat.Both)
        {
            TransactionalOutputFile.RejectSourceAliases(Path.Combine(destination, stem + ".glb"), inputs);
        }
        if (format is MeshOutputFormat.Blend or MeshOutputFormat.Both)
        {
            TransactionalOutputFile.RejectSourceAliases(Path.Combine(destination, stem + ".blend"), inputs);
        }
        write(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = stem,
            SourceKind = ModelSourceKind.XbxScene,
            Thps4PcSkater = actor,
            Thps4PcShopClip = selected.Name,
            CancellationToken = token
        }, inputs);
    }
}
