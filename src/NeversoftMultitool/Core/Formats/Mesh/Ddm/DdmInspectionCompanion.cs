// SPDX-License-Identifier: 0BSD
using Slfx77.Multitool.Core.Models.Sources;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Mesh.Ddm;

/// <summary>Opens the selected model's sibling DDX once and releases it after texture inspection.</summary>
internal static class DdmInspectionCompanion
{
    internal const int MaximumSequentialBytes = 64 * 1024 * 1024;

    internal static DdmInspectionTextures Read(ModelReadContext context, DdmFile model, CancellationToken token)
    {
        if (!model.Objects.Any(obj => obj.Materials.Any(material => DdmInspectionTextures.IsNamedReference(material.TextureName))))
            return DdmInspectionTextures.Unresolved(model, "The DDM contains no named DDX textures.", token);

        var item = context.Item;
        var path = item.Reference.Path;
        var extension = Path.GetExtension(path) == ".DDM" ? ".DDX" : ".ddx";
        try
        {
            var matches = FindSiblings(context, extension, token);
            if (matches.Count == 0 && !item.Source.PathComparer.Equals(".ddx", ".DDX"))
                matches = FindSiblings(context, extension == ".DDX" ? ".ddx" : ".DDX", token);
            if (matches.Count != 1)
                return DdmInspectionTextures.Unresolved(model, matches.Count == 0
                    ? "No same-stem DDX was found beside the DDM." : "Multiple same-stem DDX occurrences match the DDM.", token);
            var sibling = matches[0];
            using var stream = sibling.OpenReadAsync(token).AsTask().GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            if (stream.CanSeek)
            {
                if (sibling.Length is { } declared && declared != stream.Length)
                    throw new InvalidDataException("The opened DDX length differs from its source entry.");
                return DdmInspectionTextures.Read(stream, model, sibling.Reference, token);
            }
            if (sibling.Length > MaximumSequentialBytes)
                throw new NotSupportedException("The forward-only DDX exceeds the 64 MiB inspection limit.");
            var bytes = SourceFileRead.ReadToEndBytes(stream, MaximumSequentialBytes, token);
            if (sibling.Length is { } length && bytes.LongLength != length)
                throw new InvalidDataException("The DDX length differs from its source entry.");
            using var seekable = new MemoryStream(bytes, writable: false);
            return DdmInspectionTextures.Read(seekable, model, sibling.Reference, token);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            token.ThrowIfCancellationRequested();
            return DdmInspectionTextures.Unresolved(model, $"The sibling DDX could not be inspected. {e.Message}", token);
        }
    }

    private static List<ModelSourceItem> FindSiblings(ModelReadContext context, string extension, CancellationToken token)
    {
        var owner = context.Item;
        var expected = Path.ChangeExtension(owner.Reference.Path, extension);
        var basename = Path.GetFileName(expected);
        var directory = Path.GetDirectoryName(expected);
        var matches = context.CompanionResolver(owner, basename, token).AsTask().GetAwaiter().GetResult();
        var siblings = new List<ModelSourceItem>(2);
        foreach (var match in matches)
        {
            token.ThrowIfCancellationRequested();
            if (ReferenceEquals(match.Source, owner.Source) &&
                owner.Source.PathComparer.Equals(Path.GetDirectoryName(match.Reference.Path), directory) &&
                basename.Equals(Path.GetFileName(match.Reference.Path), StringComparison.OrdinalIgnoreCase))
                siblings.Add(match);
            if (siblings.Count == 2) break;
        }
        return siblings;
    }
}
