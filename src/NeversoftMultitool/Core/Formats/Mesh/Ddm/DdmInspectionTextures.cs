// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Sources;

namespace NeversoftMultitool.Core.Formats.Mesh.Ddm;

/// <summary>Resolves authored texture names against the first matching DDS in the sibling Xbox DDX.</summary>
internal sealed class DdmInspectionTextures
{
    private static readonly SceneTextureDescriptor Unknown = new();
    private readonly Dictionary<string, SceneImageSource> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _missingReason;

    private DdmInspectionTextures(string missingReason) => _missingReason = missingReason;

    internal static bool IsNamedReference(string name) => !string.IsNullOrWhiteSpace(name) &&
        !name.Equals("No_Texture_Map", StringComparison.OrdinalIgnoreCase);

    internal static DdmInspectionTextures Unresolved(DdmFile model, string reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(model);
        token.ThrowIfCancellationRequested();
        return new DdmInspectionTextures(reason);
    }

    internal SceneImage ForReference(string textureName) => new(textureName,
        _entries.TryGetValue(ReferenceStem(textureName), out var source) ? source : Source(Unknown, null, _missingReason));

    private static string ReferenceStem(string reference)
    {
        var name = Path.GetFileName(reference.Replace('\\', '/'));
        return name.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    internal static DdmInspectionTextures Read(Stream stream, DdmFile model, AssetReference reference, CancellationToken token)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var obj in model.Objects)
        foreach (var material in obj.Materials)
        {
            token.ThrowIfCancellationRequested();
            if (IsNamedReference(material.TextureName)) names.Add(ReferenceStem(material.TextureName));
        }

        var textures = new DdmInspectionTextures("The sibling DDX has no entry matching this texture name.");
        var entries = DdxArchive.GetFirstEntries(stream, names, ModelSourceCoverage.MaximumElements, token);
        var identity = reference.ToString();
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var location = new SceneSourceLocation(identity, entry.Name, entry.Offset, entry.Size, reference);
            SceneImageSource source;
            try
            {
                using var member = new BorrowedReadOnlyRangeStream(stream, entry.Offset, entry.Size, token);
                var descriptor = DdmDdsDescriptor.Read(member, token);
                source = Source(descriptor, location, "Encoded DDS bytes were omitted during texture inspection.");
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or EndOfStreamException)
            {
                token.ThrowIfCancellationRequested();
                source = Source(Unknown, location, $"The stored DDS could not be inspected. {error.Message}");
            }
            textures._entries.Add(DdxArchive.GetEntryStem(entry.Name), source);
        }
        return textures;
    }

    private static SceneImageSource Source(SceneTextureDescriptor descriptor, SceneSourceLocation? location, string reason)
        => new("DDS", descriptor, null, location, origin: SceneImageOrigin.SourceReference, missingReason: reason);
}
