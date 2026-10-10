using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SharpGLTF.Schema2;
using ParsedXbxScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Independent orientation contract, not a normals-based facing heuristic:
///     PSPSDK sceGuFrontFace sends CULL = order ? 0 : 1, pspgu.h defines
///     GU_CCW=1 and GU_CW=0. Thus, native 9B=0 keeps CCW, and 9B=1 keeps CW.
///     https://github.com/pspdev/pspsdk/blob/master/src/gu/sceGuFrontFace.c
///     https://github.com/pspdev/pspsdk/blob/master/src/gu/pspgu.h
///     glTF 2.0 section 3.7.4 requires CCW for positive-determinant transforms.
///     https://registry.khronos.org/glTF/specs/2.0/glTF-2.0.html#instantiation
///     The native (x,z,-y)/16 conversion is a rotation and positive scale, not a
///     reflection. List order and the standard strip parity therefore need one
///     reversal ONLY for an explicitly enabled native CW front-face state.
///     SDK viewport Yscale is -height/2: that y-down framebuffer conversion is
///     already accounted for by GU_CCW, not an additional model-space reflection.
///     https://github.com/pspdev/pspsdk/blob/master/src/gu/sceGuViewport.c
///     Independent PPSSPP software path: TransformUnit.cpp:528 maps 9B=0 to
///     CullType::CW, and SendTriangle reverses that for BinManager's positive
///     screen-cross acceptance. Model CCW with negative viewport Y has negative
///     screen cross, so the internal reversal restores exactly that acceptance.
///     https://github.com/hrydgard/ppsspp/blob/master/GPU/Software/TransformUnit.cpp
///     https://github.com/hrydgard/ppsspp/blob/master/GPU/Software/BinManager.cpp
/// </summary>
public sealed class PspGeCullWindingTests(TestPaths paths)
{
    private const string Remix = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private const string Truck = "cutscenes/au_levelevent2.cut/IsuzuTruck.geom.psp";
    private const string CrystalBall = "models/gameobjects/pickups/crystal_ball/crystal_ball.geom.psp";

    [Fact]
    public void NativeBasis_IsOrientationPreservingNotAnExtraWindingFlip()
    {
        var basis = new Matrix4x4(
            1, 0, 0, 0,
            0, 0, -1, 0,
            0, 1, 0, 0,
            0, 0, 0, 1);
        Assert.Equal(1f, basis.GetDeterminant());
        Assert.Equal(1 / 4096f, (basis * Matrix4x4.CreateScale(1 / 16f)).GetDeterminant());
        var sourceNormal = Vector3.Cross(Vector3.UnitX, Vector3.UnitY);
        var convertedNormal = Vector3.Cross(Vector3.TransformNormal(Vector3.UnitX, basis),
            Vector3.TransformNormal(Vector3.UnitY, basis));
        Assert.Equal(Vector3.TransformNormal(sourceNormal, basis), convertedNormal);
    }

    public static IEnumerable<object?[]> ExplicitStates()
    {
        foreach (var list in new[] { false, true })
        {
            yield return [list, 0u, 0u, false, false];
            yield return [list, 0u, 1u, false, false];
            yield return [list, 0u, null, false, false];
            yield return [list, 1u, 0u, true, false];
            yield return [list, 1u, 1u, true, false];
            yield return [list, 1u, null, false, true];
            yield return [list, 1u, 2u, false, true];
            yield return [list, null, 1u, false, true];
        }
    }

    [Theory]
    [MemberData(nameof(ExplicitStates))]
    public void OnlyExplicitEnabledCw_ReversesFinalTrianglesAndProjectsCulling(
        bool list, uint? enable, uint? mode, bool singleSided, bool unapplied)
    {
        var state = State(enable, mode);
        var scene = SyntheticScene(list, state, false);
        var source = scene.Sectors[0].Meshes[0];
        var originalIndices = source.FaceIndices.ToArray();
        var originalVertices = source.Vertices.ToArray();
        var document = BuildDocument(scene);
        var material = Assert.Single(document.Materials);
        Assert.Equal(!singleSided, material.DoubleSided);
        Assert.Equal(unapplied, Assert.IsType<PspGeMaterialRenderMetadata>(
            Assert.Single(material.NativeMetadata)).CullUnapplied);
        var reverse = enable == 1 && mode == 1;
        AssertCornerChannels(document, source.Vertices, reverse, false);
        Assert.Equal(originalIndices, source.FaceIndices);
        Assert.Equal(originalVertices, source.Vertices);
        AssertGltfPositions(document, ExpectedCorners(source.Vertices, reverse), !singleSided);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CwSkin_ReordersInfluencesWithEveryCornerWithoutChangingTheRig(bool list)
    {
        var scene = SyntheticScene(list, State(1, 1), true);
        var rig = IdentityRig();
        var document = BuildDocument(scene, rig);
        AssertCornerChannels(document, scene.Sectors[0].Meshes[0].Vertices, true, true);
        var skeleton = Assert.Single(document.Skeletons);
        Assert.Equal(4, skeleton.Bones.Count);
        Assert.All(skeleton.Bones, bone => Assert.Equal(Matrix4x4.Identity, bone.InverseBindMatrix));
        AssertGltfPositions(document, ExpectedCorners(scene.Sectors[0].Meshes[0].Vertices, true), false);
    }

    [Theory]
    [InlineData(32, 0x38D4, 0x04040004u, 0x4B64, 0u)]
    [InlineData(92, 0x3C98, 0x04030006u, 0x5FD4, 0u)]
    [InlineData(98, 0x3CB8, 0x04040005u, 0x6184, 1u)]
    [InlineData(144, 0x3FD0, 0x04030006u, 0x7064, 1u)]
    public void AuthoredTruck_ListAndStripModesReachGlbWithTheProvenOrientation(
        int draw, int commandOffset, uint command, int vertexOffset, uint mode)
    {
        var bytes = ReadFixture(Truck);
        Assert.Equal(29_616, bytes.Length);
        Assert.Equal("551F294C49A660664D08E5B4A1A36C4CE0C6EDC57FDDC09492E15A25C734B2A2",
            Convert.ToHexString(SHA256.HashData(bytes)));
        Assert.Equal(PspGeMeshFile.Magic, U32(bytes, 0xC0));
        Assert.Equal(0x35E0u, U32(bytes, 0xC0 + 0x2C));
        Assert.Equal(command, U32(bytes, commandOffset));
        // Mode1's list at 3FD0 inherits 9B=1 across intervening FF groups,
        // the immediately following 9B=0 changes the next draw, not this one.
        Assert.Equal(0x9B000001u, U32(bytes, 0x3CB4));
        Assert.Equal(0x9B000000u, U32(bytes, 0x3FD4));
        var file = PspGeMeshFile.Parse(bytes);
        var meshes = file.Scene.Sectors.SelectMany(sector => sector.Meshes).ToArray();
        Assert.Equal(155, meshes.Length);
        var mesh = meshes[draw];
        var material = Assert.Single(file.Scene.Materials, item => item.Checksum == mesh.MaterialChecksum);
        Assert.Equal(1u, material.PspGe!.CullEnable);
        Assert.Equal(mode, material.PspGe.CullMode);
        Assert.Equal((command & 0x70000) == 0x30000, mesh.IsPreTriangulated);

        // These raw signed-int16 triples are separately pinned, before the
        // parser's basis rotation or the writer's facing conversion.
        short[][] firstRaw = draw switch
        {
            32 => [[-456, -1702, 1975], [486, -1696, 1975], [-456, -251, 1976]],
            98 => [[-597, -465, -1753], [-597, -465, -1584], [-591, -631, -1753]],
            _ => [[608, -631, -1752], [562, -990, -1497], [564, -972, -1575]]
        };
        var decoded = new Vector3[3];
        for (var i = 0; i < 3; i++)
        {
            var raw = new short[3];
            for (var component = 0; component < 3; component++)
            {
                raw[component] = BinaryPrimitives.ReadInt16LittleEndian(
                    bytes.AsSpan(vertexOffset + i * 16 + 10 + component * 2));
            }

            Assert.Equal(firstRaw[i], raw);
            decoded[i] = new Vector3(raw[0], raw[2], -raw[1]) / 16f;
            Assert.Equal(decoded[i], mesh.Vertices[i].Position);
        }

        var document = BuildDocument(Scene([material], [mesh]));
        Assert.False(Assert.Single(document.Materials).DoubleSided);
        var first = Assert.Single(Assert.Single(document.Meshes).Primitives).Vertices.Take(3).ToArray();
        var expected = mode == 0 ? decoded : [decoded[0], decoded[2], decoded[1]];
        Assert.Equal(expected, first.Select(vertex => vertex.Position));
        if (draw == 98)
        {
            // An independent, localized outward-normal witness. Do not turn
            // it into a facing heuristic: draw144 repeats draw92's exact
            // positions AND normals but authors the opposite 9B mode.
            var rawPositions = firstRaw.Select(raw => new Vector3(raw[0], raw[1], raw[2])).ToArray();
            var normalSum = Vector3.Zero;
            for (var i = 0; i < 3; i++)
            {
                var at = vertexOffset + i * 16 + 6;
                normalSum += new Vector3(unchecked((sbyte)bytes[at]), unchecked((sbyte)bytes[at + 1]),
                    unchecked((sbyte)bytes[at + 2]));
            }

            Assert.Equal(new Vector3(-378, 0, 14), normalSum);
            var cross = Vector3.Cross(rawPositions[1] - rawPositions[0], rawPositions[2] - rawPositions[0]);
            Assert.Equal(-10_604_412f, Vector3.Dot(cross, normalSum));
            Assert.Equal(10_604_412f, Vector3.Dot(-cross, normalSum));
        }

        AssertGltfPositions(document, expected, false, true);
    }

    [Fact]
    public void AuthoredMissingMode_RemainsUnresolvedUntilTheFirstExplicit9B()
    {
        var bytes = ReadFixture(CrystalBall);
        Assert.Equal(6_512, bytes.Length);
        Assert.Equal("E316A01C8BD9DC5E432B9A58CCD68C0DB2DB0DC9941AAC33C98C8120004C2059",
            Convert.ToHexString(SHA256.HashData(bytes)));
        Assert.Equal(0x0403000Cu, U32(bytes, 0x1054));
        Assert.Equal(0x9B000000u, U32(bytes, 0x1058));
        var file = PspGeMeshFile.Parse(bytes);
        var meshes = file.Scene.Sectors.SelectMany(sector => sector.Meshes).ToArray();
        Assert.Equal(17, meshes.Length);
        var firstMaterial =
            Assert.Single(file.Scene.Materials, item => item.Checksum == meshes[0].MaterialChecksum);
        Assert.Equal(1u, firstMaterial.PspGe!.CullEnable);
        Assert.Null(firstMaterial.PspGe.CullMode);
        var firstDocument = BuildDocument(Scene([firstMaterial], [meshes[0]]));
        var firstOutput = Assert.Single(firstDocument.Materials);
        Assert.True(firstOutput.DoubleSided);
        Assert.True(Assert.IsType<PspGeMaterialRenderMetadata>(Assert.Single(firstOutput.NativeMetadata))
            .CullUnapplied);
        var nextMaterial =
            Assert.Single(file.Scene.Materials, item => item.Checksum == meshes[1].MaterialChecksum);
        Assert.Equal(0u, nextMaterial.PspGe!.CullMode);
        Assert.False(Assert.Single(BuildDocument(Scene([nextMaterial], [meshes[1]])).Materials).DoubleSided);
    }

    [CorpusFact]
    public void FullNativeCorpus_PinsEveryCullModeAndExactly636ProjectableEnabledDraws()
    {
        Assert.SkipUnless(paths.SampleBuildsDir != null, "Sample builds unavailable");
        string[] builds =
        [
            Remix, "Tony Hawk's Project 8 (2006-10-15, PSP - Final)",
            "Tony Hawk's Project 8 (2007-2-17, PSP - Rev1)"
        ];
        string[] suffixes = [".skin.psp", ".mdl.psp", ".geom.psp", ".skin", ".mdl"];
        var pairs = new Dictionary<(uint? Enable, uint? Mode), int>();
        var candidates = 0;
        var accepted = 0;
        var projectableEnabled = 0;
        foreach (var build in builds)
        {
            var directory = Path.Combine(paths.SampleBuildsDir!, build);
            Assert.SkipUnless(Directory.Exists(directory), "All three PSP builds are required for the exact gate");
            foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                         .Where(path =>
                             suffixes.Any(suffix => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))))
            {
                candidates++;
                var bytes = File.ReadAllBytes(path);
                if (!PspGeMeshFile.TryParse(bytes, out var file))
                {
                    continue;
                }

                accepted++;
                var materials = file!.Scene.Materials.ToDictionary(material => material.Checksum);
                var meshes = file.Scene.Sectors.SelectMany(sector => sector.Meshes).ToArray();
                var payload = file.Summary.PayloadOffset;
                var start = checked(payload + (int)U32(bytes, payload + 0x2C));
                var end = checked(start + (int)U32(bytes, payload + 0x30));
                uint? enable = null;
                uint? mode = null;
                var draw = 0;
                for (var at = start; at < end; at += 4)
                {
                    var word = U32(bytes, at);
                    var command = word >> 24;
                    if (command == 0x1D)
                    {
                        enable = word & 0xFFFFFF;
                    }

                    if (command == 0x9B)
                    {
                        mode = word & 0xFFFFFF;
                    }

                    if (command != 4)
                    {
                        continue;
                    }
                    // This independent raw walk does not reset the inherited
                    // mode at FF or infer the mode from vertex normals.
                    var state = materials[meshes[draw++].MaterialChecksum].PspGe;
                    Assert.NotNull(state);
                    Assert.Equal(enable, state.CullEnable);
                    Assert.Equal(mode, state.CullMode);
                    var key = (enable, mode);
                    pairs[key] = pairs.GetValueOrDefault(key) + 1;
                    var metadata = new PspGeMaterialRenderMetadata(0, null, state);
                    if (enable == 1 && mode is 0 or 1)
                    {
                        Assert.False(metadata.CullUnapplied);
                        projectableEnabled++;
                    }
                    else
                    {
                        Assert.Equal(enable != 0, metadata.CullUnapplied);
                    }
                }

                Assert.Equal(meshes.Length, draw);
            }
        }

        Assert.Equal(10_052, candidates);
        Assert.Equal(9_509, accepted);
        Assert.Equal(1_023_922, pairs.Values.Sum());
        Assert.Equal(6, pairs.Count);
        Assert.Equal(722_041, pairs[(0, 0)]);
        Assert.Equal(296_038, pairs[(0, 1)]);
        Assert.Equal(5_203, pairs[(0, null)]);
        Assert.Equal(519, pairs[(1, 0)]);
        Assert.Equal(117, pairs[(1, 1)]);
        Assert.Equal(4, pairs[(1, null)]);
        Assert.Equal(636, projectableEnabled);
    }

    private byte[] ReadFixture(string relative)
    {
        Assert.SkipUnless(paths.SampleBuildsDir != null, "Sample builds unavailable");
        var path = Path.Combine(paths.SampleBuildsDir!, Remix, "PSP_GAME", "USRDIR", "datap", relative);
        Assert.SkipUnless(File.Exists(path), "Bounded PSP culling fixture unavailable");
        return File.ReadAllBytes(path);
    }

    private static uint U32(byte[] bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
    }

    private static PspGeMaterialInfo State(uint? enable, uint? mode)
    {
        return new PspGeMaterialInfo(
            enable, 0, 0, 0, null, null, null, null, null, null, null, CullMode: mode);
    }

    private static ParsedXbxScene SyntheticScene(bool list, PspGeMaterialInfo state, bool skinned)
    {
        Vector3[] points = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitX + Vector3.UnitY];
        var vertices = points.Select((point, i) => new XbxVertex
        {
            Position = point,
            Normal = Vector3.UnitZ,
            HasNormal = true,
            Color = new Vector4(i / 4f, 0.25f, 0.5f, 1f),
            HasColor = true,
            TexCoord = new Vector2(i / 4f, 0.5f),
            HasSkinData = skinned,
            BoneIndex0 = i,
            BoneWeight0 = 1f
        }).ToArray();
        var material = new XbxMaterial { Checksum = 1, Passes = [], PspGe = state };
        var mesh = new XbxMesh
        {
            MaterialChecksum = 1,
            Vertices = vertices,
            IsPreTriangulated = list,
            FaceIndices = list ? [0, 1, 2, 2, 1, 3] : [0, 1, 2, 3]
        };
        return Scene([material], [mesh], skinned);
    }

    private static ParsedXbxScene Scene(XbxMaterial[] materials, XbxMesh[] meshes, bool skinned = false)
    {
        return new ParsedXbxScene
        {
            Materials = materials,
            Links = [],
            NativeSkinProfile = XbxNativeSkinProfile.Psp,
            Sectors = [new XbxSector { Meshes = meshes, Flags = skinned ? 0x10 : 0 }]
        };
    }

    private static ModelDocument BuildDocument(ParsedXbxScene scene, Ps2Skeleton? rig = null)
    {
        var document = new ModelDocument { Name = "psp-culling", SourceKind = ModelSourceKind.XbxScene };
        foreach (var material in scene.Materials)
        {
            document.Materials.Add(new RenderMaterial { Name = $"mat_{material.Checksum:X8}" });
        }

        XbxGeometryWriter.PopulateXbxScene(document, scene, null, explicitSkeleton: rig);
        return document;
    }

    private static int[] CornerIds(bool reverse)
    {
        return reverse ? [0, 2, 1, 2, 3, 1] : [0, 1, 2, 2, 1, 3];
    }

    private static Vector3[] ExpectedCorners(XbxVertex[] source, bool reverse)
    {
        return CornerIds(reverse).Select(index => source[index].Position).ToArray();
    }

    private static void AssertCornerChannels(ModelDocument document, XbxVertex[] source, bool reverse, bool skinned)
    {
        var primitive = Assert.Single(Assert.Single(document.Meshes).Primitives);
        var ids = CornerIds(reverse);
        Assert.Equal(2, document.TriangleCount);
        Assert.Equal(6, primitive.Vertices.Length);
        if (skinned)
        {
            Assert.NotNull(primitive.Skin);
        }
        else
        {
            Assert.Null(primitive.Skin);
        }

        for (var i = 0; i < ids.Length; i++)
        {
            var expected = source[ids[i]];
            var actual = primitive.Vertices[i];
            Assert.Equal(expected.Position, actual.Position);
            Assert.Equal(expected.Normal, actual.Normal);
            Assert.Equal(expected.Color, actual.Color);
            Assert.Equal(expected.TexCoord, actual.TexCoord);
            if (skinned)
            {
                Assert.Equal(ModelBoneInfluences.Single(ids[i]), primitive.Skin!.Influences[i]);
            }
        }
    }

    private static void AssertGltfPositions(ModelDocument document, Vector3[] expected, bool doubleSided,
        bool firstTriangleOnly = false)
    {
        var (bytes, _) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(bytes);
        using var stream = new MemoryStream(bytes);
        var glb = ModelRoot.ReadGLB(stream);
        var primitive = Assert.Single(Assert.Single(glb.LogicalMeshes).Primitives);
        Assert.Equal(doubleSided, primitive.Material.DoubleSided);
        var positions = primitive.GetVertexAccessor("POSITION").AsVector3Array();
        var indices = primitive.IndexAccessor!.AsIndicesArray();
        var actual = indices.Take(firstTriangleOnly ? 3 : indices.Count).Select(index => positions[(int)index]);
        Assert.Equal(expected, actual);
    }

    private static Ps2Skeleton IdentityRig()
    {
        return new Ps2Skeleton
        {
            Version = 2,
            Flags = 0,
            Bones = Enumerable.Range(0, 4).Select(i => new Ps2Bone
            {
                NameChecksum = (uint)i + 1,
                ParentChecksum = 0,
                FlipChecksum = (uint)i + 1,
                ParentIndex = -1,
                LocalRotation = Quaternion.Identity,
                LocalTranslation = Vector3.Zero,
                InverseBindMatrix = Matrix4x4.Identity
            }).ToArray()
        };
    }
}