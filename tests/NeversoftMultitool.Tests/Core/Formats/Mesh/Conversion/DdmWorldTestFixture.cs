using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ddm;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Authors small placement inputs independently of the world adapter being checked.</summary>
internal static class DdmWorldTestFixture
{
    /// <summary>Uses the existing DDM writer and fixed-point PSX placement path for two instances of one mesh.</summary>
    internal static ModelDocument Placed()
    {
        const string name = "same_mesh";
        var bank = new DdmFile
        {
            Objects = [new DdmObject
            {
                Name = name, BBoxExtentX = 2, BBoxExtentY = 2, BBoxExtentZ = 2,
                Materials = [new DdmMaterial
                {
                    Name = "opaque", TextureName = "No_Texture_Map",
                    DiffuseR = 255, DiffuseG = 255, DiffuseB = 255, DiffuseA = 255
                }],
                Vertices =
                [
                    new DdmVertex(0, 0, 0, 0, 0, 1, 255, 255, 255, 255, 0, 0),
                    new DdmVertex(2, 0, 0, 0, 0, 1, 255, 255, 255, 255, 1, 0),
                    new DdmVertex(0, 2, 0, 0, 0, 1, 255, 255, 255, 255, 0, 1)
                ],
                Indices = [0, 1, 2], Splits = [new DdmSplit(0, 0, 3)]
            }]
        };
        var layout = new PsxLayoutFile
        {
            MeshNameHashes = [QbKey.Hash(name)],
            Objects =
            [
                new PsxLayoutObject { MeshIndex = 0, RawX = 4096, RawY = 8192, RawZ = 12288 },
                new PsxLayoutObject { MeshIndex = 0, RawX = -16384, RawY = 20480, RawZ = -24576 }
            ]
        };
        var document = new ModelDocument { Name = "placed", SourceKind = ModelSourceKind.DdmPlacedLevel };
        DdmGeometryWriter.PopulateDdmPlacedLevel(document, bank, layout, null, null, null);
        return document;
    }

    /// <summary>Copies immutable fixture geometry into another source kind while retaining the original nodes.</summary>
    internal static ModelDocument WithKind(ModelDocument document, ModelSourceKind kind)
    {
        var copy = new ModelDocument { Name = document.Name, SourceKind = kind };
        copy.Scenes.AddRange(document.Scenes);
        copy.Nodes.AddRange(document.Nodes);
        copy.Meshes.AddRange(document.Meshes);
        copy.Materials.AddRange(document.Materials);
        copy.Textures.AddRange(document.Textures);
        return copy;
    }

    /// <summary>Creates two scenes whose selected roots discriminate full parent transforms from local transforms.</summary>
    internal static ModelDocument Nested()
    {
        var document = Placed();
        document.Nodes.Clear();
        document.Scenes.Clear();
        var root = new ModelNode
        {
            Name = "parent", Transform = Matrix4x4.CreateRotationZ(MathF.PI / 2) * Matrix4x4.CreateTranslation(7, 8, 9)
        };
        root.ChildNodeIndices.Add(1);
        document.Nodes.Add(root);
        document.Nodes.Add(new ModelNode { Name = "same", MeshIndex = 0, Transform = Matrix4x4.CreateTranslation(3, 0, 0) });
        document.Nodes.Add(new ModelNode { Name = "same", MeshIndex = 0, Transform = Matrix4x4.CreateTranslation(-5, 0, 0) });
        var first = new ModelScene { Name = "scene" };
        first.RootNodeIndices.Add(0);
        var second = new ModelScene { Name = "scene" };
        second.RootNodeIndices.Add(2);
        document.Scenes.Add(first);
        document.Scenes.Add(second);
        return document;
    }
}
