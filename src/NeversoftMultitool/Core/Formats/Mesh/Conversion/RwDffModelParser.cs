using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal static class RwDffModelParser
{
    internal static ModelDocument Parse(MeshImportRequest request)
    {
        if (request.Thps3SkaterId is { } skater)
        {
            return Thps3ProModelImporter.Read(request, skater);
        }
        var clump = RwDffFile.Parse(request.Source.ReadBytes());
        var textures = MeshCompanionResolver.BuildRwDffTextureProviders(
            request.Source, request.FileName, request.TexturePath, request.CancellationToken);
        return Build(request.OutputStem, new RenderWareDffNativeSource(clump, textures.Compatibility)
        {
            SkaAnimations = request.SkaAnimations?.ToArray() ?? [],
            NativeTextures = textures.Native,
            NativeTextureUnsupportedReason = textures.Reason
        });
    }

    internal static ModelDocument Build(string name, RenderWareDffNativeSource source)
    {
        var document = ModelDocument.CreateNative(name, ModelSourceKind.RenderWareDff, source);
        RwGeometryWriter.PopulateRwDff(document, source.Clump, source.TextureProvider,
            source.GeometryTextures, source.ModelScale);

        if (source.SkaAnimations.Count > 0 && document.Skeletons.Count > 0)
        {
            var skin = source.Clump.BaseHierarchySkin ??
                source.Clump.Atomics.Select(static a => a.SkinData).FirstOrDefault(static s => s != null);
            var boneMap = SkaAnimationWriter.BuildRwDffBoneIndexMap(skin);
            SkaAnimationWriter.PopulateSkaAnimations(document, 0, source.SkaAnimations,
                SkaCompositionMode.Thps3Runtime, boneMap, preserveConstantChannels: true);
        }
        return document;
    }
}
