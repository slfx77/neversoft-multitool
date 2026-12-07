// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The head of a still PlayStation figure: the head parts one import draws, and the face-and-upper-shoulders region
///     the shared head rule (<see cref="PortraitHeadNode" />) measures from the first of them that has geometry.
/// </summary>
/// <remarks>
///     <para>
///         A character file is emitted as one mesh bound to one skeleton with one bone per object, in object order
///         (<see cref="PsxSkinnedGeometryWriter.BuildPsxSkeleton" />), whether the skeleton keeps the file's hierarchy
///         or is flat for a clip of absolute part matrices. A corner is bound wholly to the bone of the object that
///         owns its mesh (<see cref="PsxMeshSemantics.GetCharacterObjectIndex" />), and a stitched corner to the bone
///         of the part it is stitched to. The still scene's one skin lists the joints in bone order
///         (<see cref="PsxV6SceneAdapter.CopyHierarchy" />), so a head part's joint is that entry of the skin.
///     </para>
///     <para>
///         The corners are stored where the stored pose puts them and each bone's inverse bind is a translation, so
///         the bind space of the head is the document's own space and the figure's front there is its front in the
///         stored pose.
///     </para>
/// </remarks>
internal sealed class PsxFigureHead
{
    private readonly PsxMeshFile _file;

    private PsxFigureHead(PsxMeshFile file, int[] parts)
    {
        _file = file;
        Parts = parts;
    }

    /// <summary>The head parts the import draws, as mesh indices in file order; empty when it draws none.</summary>
    internal IReadOnlyList<int> Parts { get; }

    /// <summary>Finds the head parts one import of a character file draws.</summary>
    /// <param name="native">The parsed file and the objects the import left out.</param>
    /// <returns>
    ///     The figure's head. Its <see cref="Parts" /> are empty for a file that is not emitted as one character, that
    ///     names no head part (<see cref="PsxCharacterSubject.HeadParts" />), or whose head parts are all left out.
    /// </returns>
    /// <remarks>
    ///     A head part is drawn when the writer emits its mesh: the mesh has faces, is no lower level of detail and is
    ///     reached by an object the import draws (<see cref="PsxCharacterUndrawnObjects.MeshesNotDrawn" />).
    /// </remarks>
    internal static PsxFigureHead Find(PsxNativeSource native)
    {
        ArgumentNullException.ThrowIfNull(native);
        var file = native.File;
        if (!PsxGeometryHelpers.UsesCombinedPsxCharacterAssembly(file))
        {
            return new PsxFigureHead(file, []);
        }

        var named = PsxCharacterSubject.HeadParts(file);
        if (named.Length == 0)
        {
            return new PsxFigureHead(file, named);
        }

        var notDrawn = PsxCharacterUndrawnObjects.MeshesNotDrawn(file, native.UndrawnObjectIndices);
        var drawn = named.Where(mesh => mesh < file.Meshes.Count && !notDrawn.Contains(mesh) &&
                                        file.Meshes[mesh].Faces.Count != 0 &&
                                        PsxMeshSemantics.GetCharacterObjectIndex(file, mesh) >= 0).ToArray();
        return new PsxFigureHead(file, drawn);
    }

    /// <summary>
    ///     Measures the face-and-upper-shoulders region of the posed figure from its first head part that has geometry.
    /// </summary>
    /// <param name="pose">
    ///     A published pose of the still scene adapted from the same import
    ///     (<see cref="PsxCharacterSceneAdapter.TryAdaptRest" />).
    /// </param>
    /// <param name="restFront">The figure's front in the stored pose, in document coordinates.</param>
    /// <param name="aspect">The tile's width divided by its height.</param>
    /// <param name="region">The measured region.</param>
    /// <param name="facing">The unit facing of the posed head, level with the ground; zero when nothing is measured.</param>
    /// <param name="token">Cancels the measurement.</param>
    /// <returns>
    ///     False when the import draws no head part, the pose is not of such a still scene, or no head part measures
    ///     (<see cref="PortraitHeadNode.TryMeasure" />).
    /// </returns>
    internal bool TryMeasure(ScenePoseWorkspace pose, Vector3 restFront, float aspect,
        [NotNullWhen(true)] out PortraitRegion? region, out Vector3 facing, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(pose);
        token.ThrowIfCancellationRequested();
        region = null;
        facing = default;
        // The still scene has one skin, whose joints are the file's objects in order.
        if (Parts.Count == 0 || !pose.HasPose || pose.Document.SourceFormat != "PSX" ||
            pose.Document.Skins is not [var skin] || skin.JointNodeIndices.Count != _file.Objects.Count)
        {
            return false;
        }

        foreach (var mesh in Parts)
        {
            var joint = PsxMeshSemantics.GetCharacterObjectIndex(_file, mesh);
            if (PortraitHeadNode.TryMeasure(pose, skin.JointNodeIndices[joint], restFront, Vector3.UnitY, aspect, null,
                    out region, out facing, token))
            {
                return true;
            }
        }

        return false;
    }
}
