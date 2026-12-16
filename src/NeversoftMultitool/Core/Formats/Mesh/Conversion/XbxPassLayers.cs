// SPDX-License-Identifier: 0BSD

using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;
using ParsedXbxScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Draws the further passes of the Xbox and Windows materials as surfaces of their own, as the PS2 games do.</summary>
/// <remarks>
///     The game mixes the passes in one go (THUG source, get_pixel_shader). Each has texture coordinates of its own, and the corners
///     fade it. Only a pass that lies on the first one just as the pictures lie on each other can go into the first one's picture,
///     and <see cref="XbxPassCompositor" /> does that for the materials that this class leaves alone.
/// </remarks>
internal sealed class XbxPassLayers
{
    private const uint ThroughMask = 12;
    private const uint AroundMask = 13;
    private const byte Solid = 128;

    private readonly MeshChecksumTextureResolver? _textures;
    private readonly string _texturePrefix;
    private readonly Dictionary<uint, XbxMaterial> _materials = [];
    private readonly HashSet<uint> _separate = [];
    private readonly HashSet<uint> _faded = [];
    private readonly Dictionary<(uint Material, int Pass), int?> _made = [];
    private readonly Dictionary<uint, DecodedImage?> _pictures = [];

    /// <summary>Finds the materials of a scene whose passes need surfaces of their own.</summary>
    /// <param name="scene">The scene.</param>
    /// <param name="textures">Finds a picture by its checksum.</param>
    /// <param name="texturePrefix">What the names of the scene's pictures start with.</param>
    public XbxPassLayers(ParsedXbxScene scene, MeshChecksumTextureResolver? textures, string? texturePrefix)
    {
        (_textures, _texturePrefix) = (textures, texturePrefix ?? string.Empty);
        foreach (var material in scene.Materials)
        {
            if (material is { Passes.Length: > 0, NextGenPs3: null, NextGenXen: null, P8Ps3Park: null, ThawXenV3: null, PspGe: null })
            {
                _materials.TryAdd(material.Checksum, material);
            }
        }

        foreach (var mesh in scene.Sectors.SelectMany(static sector => sector.Meshes))
        {
            if (!_materials.TryGetValue(mesh.MaterialChecksum, out var material))
            {
                continue;
            }

            var faded = Array.Exists(mesh.Vertices, static vertex => vertex.HasColor && vertex.Color.W < 0.995f);
            if (faded && !IgnoresCorners(material.Passes[0]))
            {
                _faded.Add(material.Checksum);
            }

            if (scene.NgcPositionPools is null && textures is not null && !_separate.Contains(material.Checksum) &&
                Enumerable.Range(1, Math.Min(material.Passes.Length - 1, mesh.ExtraTexCoords.Length)).Any(number => NeedsOwnSurface(mesh, material, number, faded)))
            {
                _separate.Add(material.Checksum);
            }
        }
    }

    /// <summary>Whether the further passes of a material are drawn on their own, so that its picture shows only the first.</summary>
    /// <param name="material">The material's checksum.</param>
    public bool Separates(uint material) => _separate.Contains(material);

    /// <summary>Whether some corners fade the first pass of a material.</summary>
    /// <param name="material">The material's checksum.</param>
    public bool Fades(uint material) => _faded.Contains(material);

    /// <summary>What a material multiplies the colours of the corners with, or null for nothing.</summary>
    /// <param name="material">The material's checksum.</param>
    public Vector3? Tint(uint material) =>
        _materials.TryGetValue(material, out var found) && found.Passes[0].Tint is var tint && tint != Vector3.One ? tint : null;

    /// <summary>Whether the corners do not fade the first pass of a material.</summary>
    /// <param name="material">The material's checksum.</param>
    public bool IgnoresCorners(uint material) => _materials.TryGetValue(material, out var found) && IgnoresCorners(found.Passes[0]);

    /// <summary>Adds the further passes of a mesh after its first one.</summary>
    /// <param name="document">The model.</param>
    /// <param name="target">The mesh that has the first pass.</param>
    /// <param name="mesh">The game's mesh.</param>
    /// <param name="coordinateScale">What its places are multiplied with.</param>
    /// <param name="bind">Binds the corners to a skeleton, or null for a mesh that does not move.</param>
    /// <param name="metadata">What the first pass is marked with.</param>
    public void Append(ModelDocument document, ModelMesh target, XbxMesh mesh, float coordinateScale,
        Func<List<ModelBoneInfluences>, ModelSkinBinding>? bind, NativeRenderMetadata? metadata)
    {
        if (!_separate.Contains(mesh.MaterialChecksum))
        {
            return;
        }

        var material = _materials[mesh.MaterialChecksum];
        for (var number = 1; number < material.Passes.Length; number++)
        {
            var pass = material.Passes[number];
            if (!IsDrawn(pass))
            {
                continue;
            }

            var (drawn, places) = (mesh, number <= mesh.ExtraTexCoords.Length ? mesh.ExtraTexCoords[number - 1] : null);
            int look;
            if (pass.BlendMode is ThroughMask or AroundMask)
            {
                if (ApplyMask(mesh, material, number) is not { } masked)
                {
                    continue;
                }

                (drawn, places, look) = (masked.Mesh, null, AddMasked(document, material, number, masked.Picture, masked.Wrap));
            }
            else if (AddMaterial(document, material, number) is { } made)
            {
                look = made;
            }
            else
            {
                continue;
            }

            List<ModelVertex> vertices = [];
            List<int> indices = [];
            List<ModelBoneInfluences>? influences = bind is null ? null : [];
            XbxTriangleWriter.Append(vertices, indices, influences, drawn, coordinateScale, reverseWinding: false, sourceBottomUpUv: false,
                textureAlphaOnly: drawn == mesh && IgnoresCorners(pass), places, sourceSecondary: null, secondaryUvs: null, attributeCorners: null,
                tint: pass.Tint);
            var primitive = ModelDocumentGeometryAdapter.AddPrimitive(target, $"pass_{number}", look, vertices, indices,
                influences is { Count: > 0 } ? bind!(influences) : null);
            if (primitive is not null && metadata is not null)
            {
                primitive.NativeMetadata.Add(metadata);
            }
        }
    }

    // A pass that mirrors its surroundings has no coordinates of its own. A gloss map changes only how another pass mirrors them.
    private static bool IsDrawn(XbxPass pass) =>
        pass.TextureChecksum != 0 && pass.BlendMode is >= 1 and <= 6 or ThroughMask or AroundMask && (pass.Flags & XbxMaterialFlags.Environment) == 0;

    private static bool IgnoresCorners(XbxPass pass) =>
        (pass.Flags & XbxMaterialFlags.PassIgnoreVertexAlpha) != 0 || XbxPassCompositor.HasFixedAlpha(pass);

    private static bool NeedsOwnSurface(XbxMesh mesh, XbxMaterial material, int number, bool faded)
    {
        var pass = material.Passes[number];
        if (!IsDrawn(pass))
        {
            return false;
        }

        // The colour of the first pass would reach the picture of the other one too.
        if (!XbxPassCompositor.CanBakeOverlay(pass) || (faded && !IgnoresCorners(pass)) || material.Passes[0].Tint != Vector3.One)
        {
            return true;
        }

        var places = mesh.ExtraTexCoords[number - 1];
        return !mesh.Vertices.Zip(places).All(static corner => Vector2.DistanceSquared(corner.First.TexCoord, corner.Second) < 1e-6f);
    }

    /// <summary>Adds a pass as a material, or returns null when its picture is missing.</summary>
    private int? AddMaterial(ModelDocument document, XbxMaterial material, int number)
    {
        if (_made.TryGetValue((material.Checksum, number), out var known))
        {
            return known;
        }

        var pass = material.Passes[number];
        var look = CreateLook(material, number);
        XbxSceneMaterials.Apply(document, look, new XbxMaterial { Checksum = material.Checksum, NumPasses = 1, Passes = [pass] }, _textures,
            _texturePrefix.Length == 0 ? null : _texturePrefix);
        if (look.TextureIndex is null)
        {
            return _made[(material.Checksum, number)] = null;
        }

        // It lies exactly on the first pass, and only what is mixed is drawn after that.
        look.AlphaMode = ModelAlphaMode.Blend;
        return _made[(material.Checksum, number)] = ModelDocumentGeometryAdapter.AddMaterial(document, look);
    }

    private int AddMasked(ModelDocument document, XbxMaterial material, int number, byte[] picture, (ModelTextureWrap U, ModelTextureWrap V) wrap)
    {
        var checksumOfPass = material.Passes[number].TextureChecksum;
        var look = CreateLook(material, number);
        look.AlphaMode = ModelAlphaMode.Blend;
        // High, like the other pictures this program makes itself.
        var checksum = BitConverter.ToUInt32(SHA256.HashData(picture)) | 0x80000000u;
        look.TextureIndex = ModelDocumentGeometryAdapter.AddTexture(document,
            $"{_texturePrefix}{ModelDocumentGeometryAdapter.ResolveQbName(checksumOfPass, $"tex_{checksumOfPass:X8}")}__mask",
            picture, checksum, wrap.U, wrap.V, true);
        return ModelDocumentGeometryAdapter.AddMaterial(document, look);
    }

    private static RenderMaterial CreateLook(XbxMaterial material, int number)
    {
        var pass = material.Passes[number];
        var look = new RenderMaterial { Name = $"{ModelDocumentGeometryAdapter.ResolveQbName(material.Checksum, $"mat_{material.Checksum:X8}")}__pass{number}" };
        look.NativeMetadata.Add(new XbxMaterialRenderMetadata(material.Checksum, material.NameChecksum, 0, material.Sorted, material.DrawOrder,
            material.ZBias, pass.TextureChecksum, pass.BlendMode, pass.FixedAlpha, 1));
        return look;
    }

    /// <summary>Gives a pass that shows through the alpha of the one before it that alpha as its own.</summary>
    private (XbxMesh Mesh, byte[] Picture, (ModelTextureWrap U, ModelTextureWrap V) Wrap)? ApplyMask(XbxMesh mesh, XbxMaterial material, int number)
    {
        var (pass, mask) = (material.Passes[number], material.Passes[number - 1]);
        int[] corners = [.. XbxGeometryWriter.EnumerateTriangleIndices(mesh).SelectMany(static triangle => new[] { triangle.I0, triangle.I1, triangle.I2 })];
        if (corners.Length is 0 or > ushort.MaxValue || Picture(pass) is not { } picture)
        {
            return null;
        }

        var (surface, painted) = Ps2GeomMaskedLayers.Paint(Surface(mesh, corners, number, pass), picture,
            [new Ps2SurfaceTexels(Surface(mesh, corners, number - 1, mask), Picture(mask))], pass.BlendMode == AroundMask);
        var vertices = new XbxVertex[corners.Length];
        for (var i = 0; i < vertices.Length; i++)
        {
            var vertex = mesh.Vertices[corners[i]];
            var corner = surface.Vertices[i];
            vertex.TexCoord = new Vector2(corner.U, 1f - corner.V);
            vertex.Color = (vertex.HasColor ? vertex.Color : Vector4.One) with { W = corner.A / (float)Solid };
            vertex.HasColor = true;
            vertices[i] = vertex;
        }

        return (new XbxMesh
        {
            MaterialChecksum = mesh.MaterialChecksum,
            Vertices = vertices,
            FaceIndices = [.. Enumerable.Range(0, corners.Length).Select(static i => (ushort)i)],
            IsPreTriangulated = true
        }, PngExporter.Encode(painted), (Wrap(surface.DmaClamp1 & 3), Wrap(surface.DmaClamp1 >> 2 & 3)));
    }

    // Three corners for each triangle. All but the last of the three count as the start of a strip.
    private static Ps2GeomLeaf Surface(XbxMesh mesh, int[] corners, int number, XbxPass pass)
    {
        var places = number > 0 && number <= mesh.ExtraTexCoords.Length ? mesh.ExtraTexCoords[number - 1] : null;
        var vertices = new Ps2Vertex[corners.Length];
        for (var i = 0; i < vertices.Length; i++)
        {
            var vertex = mesh.Vertices[corners[i]];
            var place = places?[corners[i]] ?? vertex.TexCoord;
            var alpha = vertex.HasColor && (pass.Flags & XbxMaterialFlags.PassIgnoreVertexAlpha) == 0 ? vertex.Color.W : 1f;
            vertices[i] = new Ps2Vertex(vertex.Position, vertex.Normal, Solid, Solid, Solid, (byte)Math.Clamp(alpha * Solid + 0.5f, 0, byte.MaxValue),
                place.X, 1f - place.Y, vertex.HasNormal, vertex.HasColor, hasUV: true, isStripRestart: i % 3 != 2);
        }

        return new Ps2GeomLeaf
        {
            Vertices = vertices,
            TextureChecksum = pass.TextureChecksum,
            DmaClamp1 = (pass.UAddressing == XbxPass.Clamp ? 1ul : 0) | (pass.VAddressing == XbxPass.Clamp ? 4ul : 0)
        };
    }

    private DecodedImage? Picture(XbxPass pass)
    {
        if (_pictures.TryGetValue(pass.TextureChecksum, out var known))
        {
            return known;
        }

        if (pass.TextureChecksum == 0 || _textures!(pass.TextureChecksum) is not { Length: > 0 } png)
        {
            return _pictures[pass.TextureChecksum] = null;
        }

        using var input = new MemoryStream(png, false);
        return _pictures[pass.TextureChecksum] = ImageFrameDecoder.DecodeFirstFrame(input, "PNG", validateCompleteImage: true, skipMetadata: false);
    }

    private static ModelTextureWrap Wrap(ulong clamp) => clamp == 0 ? ModelTextureWrap.Repeat : ModelTextureWrap.ClampToEdge;
}
