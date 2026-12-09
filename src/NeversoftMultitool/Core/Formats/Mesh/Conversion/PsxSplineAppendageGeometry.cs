using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Finds the seven-box controller chains of Spider-Man's spline bosses in the character PSX. The boxes are animation
///     controls the game hides, not render geometry; every frame the boss is active, its code builds Doctor Octopus's
///     four tentacle ribbons and claws, or Scorpion's tail, from their origins
///     (<see cref="PsxSplineAppendageWriter" />, staging-splines/findings.txt).
/// </summary>
internal static class PsxSplineAppendageGeometry
{
    private const int ControllersPerChain = 7;

    /// <summary>
    ///     Discovers appendage controls using the selected model and its own
    ///     embedded animation bank. One-chain rigs need animation evidence to
    ///     distinguish Scorpion's live tail from Lizard's abandoned editor
    ///     controls; four-chain Ock rigs are structurally unambiguous.
    /// </summary>
    internal static IReadOnlyList<PsxSplineControllerChain> DiscoverControllerChains(
        PsxMeshFile psxFile,
        AssetSource source,
        byte[] sourceBytes)
    {
        var structural = FindStructuralControllerChains(psxFile);
        if (structural.Count != 1)
        {
            return structural;
        }

        var animations = DecodeEmbeddedAnimationEvidence(
            source, sourceBytes, psxFile.Objects.Count);
        return ValidateSingleControllerChain(psxFile, structural[0], animations);
    }

    internal static IReadOnlyList<PsxSplineControllerChain> FindControllerChains(
        PsxMeshFile psxFile,
        IReadOnlyList<PsxAnimation>? animationEvidence = null)
    {
        var structural = FindStructuralControllerChains(psxFile);
        return structural.Count == 1
            ? ValidateSingleControllerChain(psxFile, structural[0], animationEvidence ?? [])
            : structural;
    }

    private static List<PsxSplineControllerChain> FindStructuralControllerChains(
        PsxMeshFile psxFile)
    {
        if (!PsxGeometryHelpers.UsesCombinedPsxCharacterAssembly(psxFile)
            || psxFile.Objects.Count < ControllersPerChain)
        {
            return [];
        }

        // Every known spline super stores its controller boxes as one terminal
        // run: seven for Scorpion's tail, or four groups of seven for Ock's
        // tentacles. Requiring that complete structural signature avoids
        // mistaking ordinary cube props (including control.psx) for splines.
        var firstController = psxFile.Objects.Count;
        while (firstController > 0 && IsControllerCube(psxFile, firstController - 1))
        {
            firstController--;
        }

        var controllerCount = psxFile.Objects.Count - firstController;
        if (controllerCount is not ControllersPerChain and not 4 * ControllersPerChain)
        {
            return [];
        }

        var chains = new List<PsxSplineControllerChain>(controllerCount / ControllersPerChain);
        for (var start = firstController; start < psxFile.Objects.Count; start += ControllersPerChain)
        {
            var objectIndices = Enumerable.Range(start, ControllersPerChain).ToArray();
            var centers = objectIndices
                .Select(index => PsxMeshSemantics.GetObjectOffset(psxFile, psxFile.Objects[index]))
                .ToArray();
            var distances = centers.Zip(centers.Skip(1), Vector3.Distance).ToArray();
            var average = distances.Average();
            if (average is < 20f or > 80f
                || distances.Any(distance => MathF.Abs(distance - average) > average * 0.08f))
            {
                return [];
            }

            // The runtime treats every box in a spline as a peer under one
            // character-space parent. Root controls use -1 on PC and are
            // valid; only disagreement within the run is a rejection.
            if (objectIndices
                    .Select(index => psxFile.Objects[index].ParentIndex)
                    .Distinct()
                    .Take(2)
                    .Count() != 1)
            {
                return [];
            }

            chains.Add(new PsxSplineControllerChain(objectIndices, centers));
        }

        // The tentacle builder (final docock.bin 0x801026F0, superock.bin 0x80111A5C) fetches the four runs as
        // tentacles 0 to 3 in the order first, third, second, fourth: parts 18-24, 32-38, 25-31 and 39-45 of
        // docock.psx. The order does not change what is drawn; it keeps the tentacles numbered as the game numbers them.
        return chains.Count == 4 ? [chains[0], chains[2], chains[1], chains[3]] : chains;
    }

    private static IReadOnlyList<PsxSplineControllerChain> ValidateSingleControllerChain(
        PsxMeshFile psxFile,
        PsxSplineControllerChain chain,
        IReadOnlyList<PsxAnimation> animations)
    {
        if (animations.Count == 0)
        {
            return [];
        }

        var endpointObjectIndex = chain.ObjectIndices[^1];
        var parentIndex = psxFile.Objects[endpointObjectIndex].ParentIndex;
        var controllerObjects = chain.ObjectIndices.ToHashSet();
        var candidates = Enumerable.Range(0, psxFile.Objects.Count)
            .Where(index => !controllerObjects.Contains(index))
            .Where(index => psxFile.Objects[index].ParentIndex == parentIndex)
            .Where(index => IsDrawableObject(psxFile, index))
            .Where(index => HasEndpointAnimationSignature(
                index, endpointObjectIndex, animations))
            .Take(2)
            .ToArray();
        if (candidates.Length != 1)
        {
            return [];
        }

        return [chain with { EmbeddedTipObjectIndex = candidates[0] }];
    }

    private static bool IsDrawableObject(PsxMeshFile psxFile, int objectIndex)
    {
        var meshIndex = PsxMeshSemantics.GetCharacterMeshIndex(psxFile, objectIndex);
        return meshIndex >= 0
               && meshIndex < psxFile.Meshes.Count
               && psxFile.Meshes[meshIndex].Faces.Count > 0;
    }

    private static bool HasEndpointAnimationSignature(
        int tipObjectIndex,
        int endpointObjectIndex,
        IReadOnlyList<PsxAnimation> animations)
    {
        var sawAnimation = false;
        var sawSharedTranslationTrack = false;
        var sawRotationAsymmetry = false;
        foreach (var animation in animations)
        {
            if (tipObjectIndex >= animation.BoneCount
                || endpointObjectIndex >= animation.BoneCount
                || animation.FrameCount <= 0)
            {
                continue;
            }

            sawAnimation = true;
            for (var frame = 0; frame < animation.FrameCount; frame++)
            {
                for (var channel = 3; channel < PsxAnimation.ChannelsPerBone; channel++)
                {
                    if (animation.Channels[tipObjectIndex, channel, frame]
                        != animation.Channels[endpointObjectIndex, channel, frame])
                    {
                        return false;
                    }
                }
            }

            // An all-zero translation grid is the codec's placeholder, not an
            // endpoint relationship. Equality above proves that a non-zero
            // endpoint track is shared by the candidate tip as well.
            if (animation.IsTranslationAnimated(endpointObjectIndex))
            {
                sawSharedTranslationTrack = true;
            }

            if (animation.FrameCount > 1
                && animation.IsRotationAnimated(tipObjectIndex)
                && !animation.IsRotationAnimated(endpointObjectIndex))
            {
                sawRotationAsymmetry = true;
            }
        }

        return sawAnimation && sawSharedTranslationTrack && sawRotationAsymmetry;
    }

    private static PsxAnimation[] DecodeEmbeddedAnimationEvidence(
        AssetSource source,
        byte[] sourceBytes,
        int boneCount)
    {
        var bank = PsxAnimationBank.TryProbe(source, sourceBytes, boneCount);
        if (bank == null || bank.BoneCount != boneCount)
        {
            return [];
        }

        var selections = PsxAnimationBank.ResolveSelections(
            bank.AnimFile, -1, null, null);
        return PsxAnimationBank.Decode(bank, boneCount, selections)
            .Animations
            .Select(static entry => entry.Animation)
            .ToArray();
    }

    internal static HashSet<int> BuildControllerObjectSet(
        IReadOnlyList<PsxSplineControllerChain> chains)
    {
        return chains.SelectMany(static chain => chain.ObjectIndices).ToHashSet();
    }

    /// <summary>
    ///     Finds the ribbon texture a claw mesh carries on its hidden, fully mapped template face: a square image no
    ///     drawn face of the claw file uses. The claw locator uses it to recognise a claw inside a bank; the tentacle
    ///     ribbon itself takes the checksum the game sets (<see cref="PsxOckRibbonBuilder.TextureHash" />), which this
    ///     rule finds in claw.psx as well.
    /// </summary>
    internal static uint? FindMappedTubeTextureHash(
        PsxMeshFile clawFile,
        int meshIndex,
        MeshChecksumTextureResolver textureProvider)
    {
        if (meshIndex < 0 || meshIndex >= clawFile.Meshes.Count)
        {
            return null;
        }

        var renderedTextureHashes = clawFile.Meshes
            .SelectMany(static mesh => mesh.Faces)
            .Where(static face => face.IsTextured && face.TextureHash != 0)
            .Select(static face => face.TextureHash)
            .ToHashSet();

        // The claw's terminal invisible face is a fully UV-mapped spline
        // template. Its preceding invisible face carries a degenerate preload
        // mapping, while unrelated unused texture slots have no template face
        // at all. Follow that source association instead of relying on texture
        // table order.
        foreach (var faceRead in clawFile.Meshes[meshIndex].FaceReadInfos.Reverse())
        {
            if (faceRead.TextureHash is not { } textureHash
                || textureHash == 0
                || renderedTextureHashes.Contains(textureHash))
            {
                continue;
            }

            if (faceRead.IsAccepted
                || !string.Equals(
                    faceRead.RejectionReason,
                    "invisible (M3dInit STP toggle)",
                    StringComparison.Ordinal)
                || !HasUsableTemplateMapping(faceRead))
            {
                continue;
            }

            var pngBytes = textureProvider(textureHash);
            if (!IsSquareSplineTexture(pngBytes))
            {
                continue;
            }

            return textureHash;
        }

        return null;
    }

    private static bool HasUsableTemplateMapping(PsxFaceReadInfo faceRead)
    {
        var vertexCount = (faceRead.Flags & 0x0010) == 0 ? 4 : 3;
        if (faceRead.TextureCoordinates.Count < vertexCount)
        {
            return false;
        }

        // PSX quads are emitted as (0,2,1) and (1,2,3). Treating their four
        // slots as a polygon can report zero for the valid strip ordering
        // 0,1 / 0,0 / 1,1 / 1,0 because that order self-crosses. Test the
        // actual rendered triangles instead.
        return TriangleUvArea(faceRead.TextureCoordinates, 0, 2, 1) != 0
               || (vertexCount == 4
                   && TriangleUvArea(faceRead.TextureCoordinates, 1, 2, 3) != 0);
    }

    private static long TriangleUvArea(
        IReadOnlyList<PsxTextureCoordinate> textureCoordinates,
        int first,
        int second,
        int third)
    {
        var a = textureCoordinates[first];
        var b = textureCoordinates[second];
        var c = textureCoordinates[third];
        return (long)(b.U - a.U) * (c.V - a.V)
               - (long)(c.U - a.U) * (b.V - a.V);
    }

    private static bool IsSquareSplineTexture(byte[]? pngBytes)
    {
        return pngBytes != null
               && ModelDocumentGeometryAdapter.TryExtractPngDimensions(pngBytes) is { } dimensions
               && dimensions.Width == dimensions.Height
               && dimensions.Width >= 32;
    }

    private static bool IsControllerCube(PsxMeshFile psxFile, int objectIndex)
    {
        var meshIndex = PsxMeshSemantics.GetCharacterMeshIndex(psxFile, objectIndex);
        if (meshIndex < 0 || meshIndex >= psxFile.Meshes.Count)
        {
            return false;
        }

        var mesh = psxFile.Meshes[meshIndex];
        if (mesh.Vertices.Count != 8
            || mesh.Faces.Count != 6
            || mesh.Vertices.Any(static vertex => vertex.Type != 0)
            || mesh.Faces.Any(static face => !face.IsQuad || face.IsTextured))
        {
            return false;
        }

        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        foreach (var vertex in mesh.Vertices)
        {
            var position = new Vector3(vertex.X, vertex.Y, vertex.Z);
            min = Vector3.Min(min, position);
            max = Vector3.Max(max, position);
        }

        var size = max - min;
        var smallest = MathF.Min(size.X, MathF.Min(size.Y, size.Z));
        var largest = MathF.Max(size.X, MathF.Max(size.Y, size.Z));
        return smallest >= 5f && largest <= 30f && smallest / largest >= 0.9f;
    }
}
