// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Adapts a PlayStation character, rigid parts on a hierarchy emitted as one bound mesh, for inspection.</summary>
/// <remarks>
///     <para>
///         The game lights a character from the light rig of the level it stands in, which the model file does not
///         carry. The inspection route lights it from the viewer instead and keeps the stored packet colours, textures
///         and the blend equations of textured and untextured faces (<see cref="PsxCharacterBlendMaterials" />). A still
///         picture, at rest or posed by its one clip, shows a texture wibble's clock-zero texels
///         (<see cref="PsxRestTextureWibble" />). With clips that play, the stored texels and colours are drawn: no
///         build passes a character's region to the wibble or pulse routine (the survey of all sixteen executables,
///         December 7, 2026), so the game never moves them.
///     </para>
///     <para>
///         A figure the game draws unlit is drawn unlit. Spider-Man's character viewer (final: shell.bin
///         0x5300-0x53D4) walks every face record of every mesh, lower levels of detail included, and gives the item its
///         light and flags 0x480 only when some face has bit 0x4. With 0x480 the item renderer lights every face (EXE
///         0x80076648-0x800766FC); without 0x80 each face keeps its own bits, and ProcessPolys draws a face without 0x4
///         or 0x8 at its stored colour with no normal (0x8007C774-0x8007C79C). So the figure is lit or unlit as a whole.
///         The file alone cannot prove it: a figure without such a face stores one normal per face, so an item flag 0x80
///         set elsewhere could still light it by its face normals. The rule is therefore applied only where the build's
///         shell carries it (<see cref="PsxSpiderManShell.ViewerLightsOnlyFiguresWithALitFace" />). In gameplay no store
///         of 0x80 or 0x480 into item flags was found in the overlays of such figures, and every overlay that stores 0x480
///         owns figures with lit faces. Every other figure, game and build, and the skater route, keep their light.
///     </para>
///     <para>
///         A figure the viewer lights whatever its faces keeps its light too: after the walk the viewer switches on the
///         figure's type, and Enter Electro's case for type 334, the mercenary (mercthug, which has no lit face), sets
///         flags 0x480 with no test (final: shell.bin 0x372C-0x374C; <see cref="PsxSpiderManShell.ViewerAlwaysLitTypes" />).
///     </para>
/// </remarks>
internal static class PsxCharacterSceneAdapter
{
    /// <summary>The face bit that selects ProcessPolys' lit primitive.</summary>
    private const ushort LitFaceFlag = 0x0004;

    /// <summary>
    ///     Adapts a character for one still picture: in the pose its parts are stored in, or with the one clip the parse
    ///     gave it (<see cref="MeshImportRequest.PsxStillPose" />).
    /// </summary>
    /// <param name="document">The parser's output for one character file, with no clip or one.</param>
    /// <param name="identity">The exact source identity carried by the scene.</param>
    /// <param name="fileName">The model file's name, such as <c>henchman.psx</c>; the build's viewer row is found by it.</param>
    /// <param name="scene">The adapted scene.</param>
    /// <param name="reason">Why the character is not adapted.</param>
    /// <param name="token">Cancels between meshes, faces, materials and primitives.</param>
    /// <returns>Whether the character was adapted.</returns>
    internal static bool TryAdaptRest(ModelDocument document, string identity, string fileName,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        ArgumentNullException.ThrowIfNull(fileName);
        token.ThrowIfCancellationRequested();
        scene = null;
        if (document.NativeSource is not PsxNativeSource { File: { Version: 3 or 4 } } native ||
            !PsxMeshSemantics.DrawsAsSuper(native.File) || document.SourceKind != ModelSourceKind.Psx || document.Skeletons.Count != 1 ||
            document.Skeletons[0].BindMode != ModelSkeletonBindMode.Standard || document.Skeletons[0].Bones.Count == 0 ||
            document.Nodes.Count != 1 || document.Nodes[0].MeshIndex != 0 || document.Meshes.Count != 1 ||
            document.Meshes[0].Primitives.Count == 0)
        {
            reason = StructureReason(document);
            return false;
        }
        if (document.PerspectiveCameras.Count != 0 || document.NativeMetadata.Count != 0 ||
            document.Nodes[0].NativeMetadata.Count != 0 || document.Meshes[0].NativeMetadata.Count != 0)
        {
            reason = "This character declares source effects that the inspection route does not draw.";
            return false;
        }
        if (document.Animations.Count > 1)
        {
            reason = "A still picture of a character shows one clip at most.";
            return false;
        }
        return TryBuildScene(document, native, identity, copyClips: document.Animations.Count == 1, clockRuns: false,
            DrawsUnlit(native, fileName), out scene, out _, out reason, token);
    }

    /// <summary>
    ///     Why a character document lacks the one skeleton and one bound mesh the inspection routes draw.
    /// </summary>
    /// <param name="document">The parser's output for one character file.</param>
    /// <returns>
    ///     The invisible-figure reason when the file's every face record is one the game skips; otherwise the reason
    ///     that the parts are not on one skeleton with one mesh bound to it.
    /// </returns>
    internal static string StructureReason(ModelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.NativeSource is PsxNativeSource { File: { Version: 3 or 4 } file } && DrawsNoFace(file)
            ? "Every face of this figure is stored invisible (bit 0x80 without 0x40), so the game draws none of it " +
              "unless the object that owns it forces its faces visible."
            : "A PlayStation character needs its parts on one skeleton and one mesh bound to it.";
    }

    /// <summary>
    ///     Whether the file has face records and every one of them is invisible after the loader's rewrite.
    /// </summary>
    /// <param name="file">The parsed file.</param>
    /// <returns>True when ProcessPolys would skip every face of every mesh, lower levels of detail included.</returns>
    /// <remarks>
    ///     Reads the raw face records where the reader kept them, as <see cref="HasALitFace" /> does; a face is
    ///     invisible when both draw bits are clear after the rewrite (<see cref="PsxFaceFlags.IsInvisible" />).
    /// </remarks>
    internal static bool DrawsNoFace(PsxMeshFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var records = 0;
        foreach (var mesh in file.Meshes)
        {
            if (mesh.FaceReadInfos.Count > 0)
            {
                if (mesh.FaceReadInfos.Any(static face => !PsxFaceFlags.IsInvisible(face.Flags)))
                {
                    return false;
                }
                records += mesh.FaceReadInfos.Count;
            }
            else
            {
                if (mesh.Faces.Count != 0)
                {
                    return false;
                }
                records += mesh.InvisibleFaces.Count;
            }
        }
        return records > 0;
    }

    /// <summary>
    ///     Whether a face the mesh draws uses a stitch reference whose source vertex the file does not hold.
    /// </summary>
    /// <param name="file">The parsed file, with its map of stitch sources.</param>
    /// <param name="mesh">One mesh of the file.</param>
    /// <returns>True when some drawn corner would need the missing source's position.</returns>
    /// <remarks>
    ///     A vertex reaches the screen only through a face that names it. Apocalypse's vertex loop (0x80080EF4)
    ///     transforms every vertex of a part; a stitch reference (0x800810B8) copies the transformed slot its index
    ///     names and ANDs that slot's outcode into the part's. A reference no face uses therefore draws nothing: its
    ///     stale slot can only clear outcode bits, so at most it keeps a part off screen from being culled whole, and
    ///     a picture of the figure in view is unchanged. Croc's mesh 9 holds one such reference. The other games'
    ///     stitch paths, such as THPS2's skater patching, were not read for the outcode.
    /// </remarks>
    internal static bool DrawsAnUnresolvedStitch(PsxMeshFile file, PsxMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.StitchFailureCount == 0)
        {
            return false;
        }
        foreach (var face in mesh.Faces)
        {
            for (var slot = 0; slot < (face.IsQuad ? 4 : 3); slot++)
            {
                // The reader keeps no face with a corner past the vertex list.
                var index = (int)PsxGeometryHelpers.GetPsxFaceVertexIndex(face, slot);
                if (mesh.Vertices[index].AttachmentTargetIndex is { } target &&
                    !file.AttachmentVertexMap.ContainsKey(target))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>Builds the lit scene for an already checked character document.</summary>
    /// <param name="document">One skeleton, one node and one mesh whose primitives are all bound to that skeleton.</param>
    /// <param name="native">The parsed file the document was emitted from.</param>
    /// <param name="identity">The exact source identity carried by the scene.</param>
    /// <param name="withClips">Whether the document's clips are copied; a picture at rest needs none.</param>
    /// <param name="scene">The adapted scene.</param>
    /// <param name="reason">Why the character is not adapted.</param>
    /// <param name="token">Cancels between meshes, faces, materials and primitives.</param>
    /// <returns>Whether the scene was built.</returns>
    internal static bool TryBuild(ModelDocument document, PsxNativeSource native, string identity, bool withClips,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? reason, CancellationToken token) =>
        TryBuildScene(document, native, identity, copyClips: withClips, clockRuns: withClips, unlit: false, out scene,
            out _, out reason, token);

    /// <summary>Whether the build's own code proves that the game draws this figure without light.</summary>
    /// <param name="native">The parsed file and the facts of the build it came from.</param>
    /// <param name="fileName">The model file's name, such as <c>henchman.psx</c>.</param>
    /// <returns>
    ///     True when the build's viewer lights only figures with a lit face, this figure has none, and the viewer does
    ///     not light its type whatever its faces.
    /// </returns>
    internal static bool DrawsUnlit(PsxNativeSource native, string fileName)
    {
        ArgumentNullException.ThrowIfNull(native);
        ArgumentNullException.ThrowIfNull(fileName);
        return native.SpiderManShell is { ViewerLightsOnlyFiguresWithALitFace: true } shell &&
               !shell.ViewerAlwaysLights(Path.GetFileNameWithoutExtension(fileName)) && !HasALitFace(native.File);
    }

    /// <summary>Whether some face record of some mesh, lower levels of detail included, carries bit 0x4.</summary>
    /// <param name="file">The parsed file.</param>
    /// <returns>True when the viewer's walk would find a lit face.</returns>
    /// <remarks>Reads the raw face records, as the viewer's walk and <see cref="PsxMesh.UsesDynamicLighting" /> do.</remarks>
    internal static bool HasALitFace(PsxMeshFile file)
    {
        foreach (var mesh in file.Meshes)
        {
            var lit = mesh.FaceReadInfos.Count > 0
                ? mesh.FaceReadInfos.Any(static face => (face.Flags & LitFaceFlag) != 0)
                : mesh.Faces.Concat(mesh.InvisibleFaces).Any(static face => (face.Flags & LitFaceFlag) != 0);
            if (lit)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Material ordinals requiring stock display-RGB blending over an opaque backing in this inspection scene.</summary>
    /// <remarks>
    ///     Every Blend, Additive and Subtractive material a primitive draws, since the display-blend declaration requires
    ///     each to occur.
    /// </remarks>
    internal static int[] DisplayBlendMaterials(SharedModelDocument scene)
    {
        var drawn = scene.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Select(static primitive => primitive.MaterialIndex).OfType<int>().ToHashSet();
        return Enumerable.Range(0, scene.Materials.Count)
            .Where(i => (scene.Materials[i].AlphaMode is SceneAlphaMode.Blend or SceneAlphaMode.Additive or
                SceneAlphaMode.Subtractive) && drawn.Contains(i)).ToArray();
    }

    /// <summary>Builds the scene, lit or unlit, for an already checked character document.</summary>
    /// <param name="copyClips">Whether the document's clips are copied.</param>
    /// <param name="clockRuns">
    ///     Whether the clips play, drawing the stored texels; otherwise the picture is still and a wibble shows its
    ///     clock-zero texels.
    /// </param>
    /// <param name="omitted">
    ///     The parts left out by name: what the game draws only at moments a clip cannot show, such as Scorpion's attack
    ///     trail. Doctor Octopus's ribbons and claws and Scorpion's tail are drawn as the game builds them; the ribbon
    ///     joints face the camera (<see cref="PsxSplineRibbonScene" />).
    /// </param>
    internal static bool TryBuildScene(ModelDocument document, PsxNativeSource native, string identity, bool copyClips,
        bool clockRuns, bool unlit, [NotNullWhen(true)] out SharedModelDocument? scene,
        out IReadOnlyList<string> omitted, out string? reason, CancellationToken token)
    {
        scene = null;
        reason = null;
        var leftOut = new List<string>();
        omitted = leftOut;
        var resolved = document.Textures.Select(t => t.NativeChecksum).ToHashSet();
        // A lower level of detail is never drawn, and neither are the parts the writer left out: alternate parts that
        // were not chosen and the spline controller boxes the game hides. Their textures and effects are not asked for.
        var notDrawn = PsxCharacterUndrawnObjects.MeshesNotDrawn(native.File, native.UndrawnObjectIndices);
        for (var meshIndex = 0; meshIndex < native.File.Meshes.Count; meshIndex++)
        {
            token.ThrowIfCancellationRequested();
            if (notDrawn.Contains(meshIndex))
            {
                continue;
            }
            var mesh = native.File.Meshes[meshIndex];
            // A stitch reference without its source is refused only where a drawn face uses it.
            if (mesh.HasSpriteVertices || DrawsAnUnresolvedStitch(native.File, mesh))
            {
                reason = "Unresolved stitches or camera-facing sprites require the original PSX presentation.";
                return false;
            }
            foreach (var face in mesh.Faces)
            {
                token.ThrowIfCancellationRequested();
                if (face.IsTextured && !resolved.Contains(face.TextureHash))
                {
                    reason = "An unresolved character texture requires the original PSX presentation.";
                    return false;
                }
            }
        }

        var meshSource = document.Meshes[0];
        var gains = Enumerable.Repeat(1f, document.Materials.Count).ToArray();
        foreach (var part in meshSource.Primitives)
        {
            if ((uint)part.MaterialIndex >= gains.Length)
            {
                reason = "The character has an unresolved material index.";
                return false;
            }
            ref var gain = ref gains[part.MaterialIndex];
            for (var i = 0; i < part.Vertices.Length; i++)
            {
                if ((i & 0x3fff) == 0) token.ThrowIfCancellationRequested();
                var rgb = part.Vertices[i].Color;
                var peak = MathF.Max(rgb.X, MathF.Max(rgb.Y, rgb.Z));
                if (!float.IsFinite(peak))
                {
                    reason = "The character has a nonfinite packet color.";
                    return false;
                }
                // A textured PSX packet can exceed neutral gray. Power-of-two scaling
                // preserves its exact float multiplier through vertex interpolation.
                while (peak > gain) gain *= 2;
                if (!float.IsFinite(gain))
                {
                    reason = "The character's packet gain exceeds the floating-point material range.";
                    return false;
                }
            }
        }
        var (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(document, true, token);
        for (var i = 0; i < samplers.Count; i++)
        {
            samplers[i] = new SceneSampler(samplers[i].WrapU, samplers[i].WrapV, SceneTextureFilter.Nearest, SceneTextureFilter.Nearest);
        }
        // Each ABR rate maps onto a stock material; a texture holding solid and STP texels gains a blended copy.
        if (!PsxCharacterBlendMaterials.TryCreate(document, gains, unlit, images, samplers, out var materials,
                out var blendedCopies, out reason, token))
        {
            return false;
        }
        PsxRestTextureWibble? atRest = null;
        if (!clockRuns && !PsxRestTextureWibble.TryCreate(document, native.File, notDrawn,
                native.EngineProfile.WibbleSineGate, out atRest, out reason, token))
        {
            return false;
        }

        var primitives = new List<ScenePrimitive>(meshSource.Primitives.Count);
        var blendedPrimitives = new List<ScenePrimitive>();
        // The parts a spline boss's code builds every frame are drawn; their metadata says how.
        var ribbons = new List<PsxSplineRibbonMetadata>();
        var ribbonMaterials = new HashSet<int>();
        foreach (var part in meshSource.Primitives)
        {
            token.ThrowIfCancellationRequested();
            var builtAtRunTime = false;
            switch (part.NativeMetadata)
            {
                case [PsxSplineRibbonMetadata ribbon]:
                    ribbons.Add(ribbon);
                    ribbonMaterials.Add(part.MaterialIndex);
                    builtAtRunTime = true;
                    break;
                case [PsxScorpionTailMetadata]:
                    if (!leftOut.Contains(PsxScorpionTailMetadata.TrailNotDrawn))
                    {
                        leftOut.Add(PsxScorpionTailMetadata.TrailNotDrawn);
                    }
                    builtAtRunTime = true;
                    break;
            }
            if (part.Topology != ModelPrimitiveTopology.Triangles || part.Skin is not { SkeletonIndex: 0 } skin ||
                skin.Influences.Length != part.Vertices.Length || (part.NativeMetadata.Count != 0 && !builtAtRunTime) ||
                part.MorphTargets is { Count: > 0 } || (uint)part.MaterialIndex >= gains.Length)
            {
                reason = "The character's indexed triangles require complete original material and skin bindings.";
                return false;
            }
            Vector2?[]? texCoords = null;
            if (atRest is not null && !atRest.TryResolve(part, out texCoords, out reason, token))
            {
                return false;
            }
            var vertices = NeutralSceneCopy.Vertices(part, primitives.Count, null, token);
            if (texCoords is { } moved)
            {
                vertices = vertices.Select((v, i) => moved[i] is { } uv ? v with { TexCoord = uv } : v);
            }
            if (PsxCharacterBlendMaterials.TakesPacketColour(document.Materials[part.MaterialIndex]))
            {
                // TryCreate found the packet on every corner; its linear colour never exceeds one, so the gain stays 1.
                var corners = part.Vertices;
                vertices = vertices.Select((v, i) => v with { Color = PsxCharacterBlendMaterials.PacketColour(corners[i]) });
            }
            var gain = gains[part.MaterialIndex];
            if (gain > 1)
            {
                var divisor = new Vector4(gain, gain, gain, 1);
                vertices = vertices.Select(v => v with { Color = v.Color / divisor });
            }
            if (blendedCopies.TryGetValue(part.MaterialIndex, out var blended))
            {
                // The STP texels of the same corners draw again in the blended pass, after every solid group.
                var shared = vertices.ToArray();
                vertices = shared;
                blendedPrimitives.Add(new ScenePrimitive($"{part.Name}__stp", shared, part.Indices, blended,
                    skinInfluences: DffSkinnedSceneAdapter.CopyInfluences(skin, token)));
            }
            primitives.Add(new ScenePrimitive(part.Name, vertices,
                part.Indices, part.MaterialIndex, skinInfluences: DffSkinnedSceneAdapter.CopyInfluences(skin, token)));
        }
        primitives.AddRange(blendedPrimitives);
        PsxSplineRibbonScene.DrawUnlit(materials, ribbonMaterials);

        var (nodes, skins, jointNodes, roots) = PsxV6SceneAdapter.CopyHierarchy(document, [0], token);
        PsxSplineRibbonScene.FaceCamera(nodes, jointNodes[0], ribbons);
        var definitions = NeutralSceneCopy.Scenes(document).Select(s =>
            new SceneDefinition(s.Name, s.RootNodeIndices.Concat(roots)));
        var candidate = new SharedModelDocument("PSX", document.Name, definitions, nodes,
            [new SceneMesh(meshSource.Name, primitives)], materials, images, samplers,
            copyClips ? PsxV6SceneAdapter.CopyAnimations(document, jointNodes, token) : [], sourceIdentity: identity, skins: skins);
        // The stock native shader multiplies the sampled material (including HDR RGB)
        // by the bounded vertex color and the texture. Alpha is independent of this gain.
        // Pose admission keeps the ribbon joints' facing for the presentation that turns them to the camera.
        if (gains.Any(static gain => gain > 1))
        {
            _ = ScenePoseEvaluator.CreateRetainingSourceMaterials(candidate, token);
        }
        else if (ribbons.Count != 0)
        {
            SceneValidation.ValidatePose(candidate, token);
        }
        else
        {
            SceneValidation.Validate(candidate, token);
        }

        scene = candidate;
        return true;
    }
}
