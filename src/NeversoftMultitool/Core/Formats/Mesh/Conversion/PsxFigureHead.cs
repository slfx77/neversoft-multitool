// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The head of a still PlayStation figure: the head parts one import draws, or for a figure that names none but its
///     hips, the head the shared head rule (<see cref="PortraitHeadNode" />) finds; and the face-and-upper-shoulders
///     region that rule measures.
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
///     <para>
///         The shared rule measures the whole head: the parts below the head in the file's hierarchy (HIER), such as
///         Venom's jaw and tongue, and the parts at the head's own place under the same parent, such as the Human
///         Torch's flame. The file's hierarchy is passed to it, because a still skeleton flattened for a clip of
///         absolute part matrices, such as symbi_02's, keeps no parents.
///     </para>
/// </remarks>
internal sealed class PsxFigureHead
{
    private readonly PsxMeshFile _file;

    private PsxFigureHead(PsxMeshFile file, int[] parts, bool findsHead)
    {
        _file = file;
        Parts = parts;
        FindsHead = findsHead;
    }

    /// <summary>The head parts the import draws, as mesh indices in file order; empty when it draws none.</summary>
    internal IReadOnlyList<int> Parts { get; }

    /// <summary>
    ///     Whether the shared head rule finds the head of this figure from its built pose: the file is emitted as one
    ///     character, names no head part (<see cref="PsxCharacterSubject.HeadParts" />) and names its hips
    ///     (<see cref="PsxCharacterSubject.HasAHipsPart" />), as Mysterio's files do, whose head is no part of its own.
    /// </summary>
    /// <remarks>
    ///     A file that names a head the import leaves out keeps the whole figure. So does one that names neither head nor
    ///     hips, such as a character file of another game, props included. A Tony Hawk skater names its head
    ///     (hawk_head beside hawk_pelvis), so a skater pictured at rest, outside its install or without its own
    ///     character-select clip, is cropped to it.
    /// </remarks>
    internal bool FindsHead { get; }

    /// <summary>Finds the head parts one import of a character file draws.</summary>
    /// <param name="native">The parsed file and the objects the import left out.</param>
    /// <returns>
    ///     The figure's head. Its <see cref="Parts" /> are empty for a file that is not emitted as one character, that
    ///     names no head part (<see cref="PsxCharacterSubject.HeadParts" />), or whose head parts are all left out; of
    ///     those, a file that names its hips <see cref="FindsHead" />.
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
            return new PsxFigureHead(file, [], false);
        }

        var named = PsxCharacterSubject.HeadParts(file);
        if (named.Length == 0)
        {
            return new PsxFigureHead(file, named, PsxCharacterSubject.HasAHipsPart(file));
        }

        var notDrawn = PsxCharacterUndrawnObjects.MeshesNotDrawn(file, native.UndrawnObjectIndices);
        var drawn = named.Where(mesh => mesh < file.Meshes.Count && !notDrawn.Contains(mesh) &&
                                        file.Meshes[mesh].Faces.Count != 0 &&
                                        PsxMeshSemantics.GetCharacterObjectIndex(file, mesh) >= 0).ToArray();
        return new PsxFigureHead(file, drawn, false);
    }

    /// <summary>
    ///     Measures the face-and-upper-shoulders region of the posed figure from its first head part that has geometry,
    ///     or from the head the shared rule finds.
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
    ///     False when the import draws no head part and none is to be found, the pose is not of such a still scene, or
    ///     nothing measures (<see cref="PortraitHeadNode.TryMeasure" />).
    /// </returns>
    internal bool TryMeasure(ScenePoseWorkspace pose, Vector3 restFront, float aspect,
        [NotNullWhen(true)] out PortraitRegion? region, out Vector3 facing, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(pose);
        token.ThrowIfCancellationRequested();
        region = null;
        facing = default;
        // The still scene has one skin, whose first joints are the file's objects in order; a spline boss's added
        // joints follow them (PsxSplineAppendageRig).
        if ((Parts.Count == 0 && !FindsHead) || !pose.HasPose || pose.Document.SourceFormat != "PSX" ||
            pose.Document.Skins is not [var skin] || skin.JointNodeIndices.Count < _file.Objects.Count)
        {
            return false;
        }

        var parents = Hierarchy(pose.Document.Nodes.Count, skin.JointNodeIndices);
        if (Parts.Count == 0)
        {
            return PortraitHeadNode.TryMeasure(pose, null, restFront, Vector3.UnitY, aspect, parents, out region,
                out facing, token);
        }

        foreach (var mesh in Parts)
        {
            var joint = PsxMeshSemantics.GetCharacterObjectIndex(_file, mesh);
            if (PortraitHeadNode.TryMeasure(pose, skin.JointNodeIndices[joint], restFront, Vector3.UnitY, aspect,
                    parents, out region, out facing, token))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     The file's hierarchy on the still scene's nodes: each joint's parent is the joint of its object's HIER parent,
    ///     also when the scene's skeleton is flat, and every other node is a root.
    /// </summary>
    /// <param name="nodeCount">The still scene's node count.</param>
    /// <param name="joints">The skin's joints, joint i being object i; joints past the object table are added roots.</param>
    /// <returns>One parent node per scene node, minus one for a root.</returns>
    /// <remarks>An object whose parent is itself or outside the object table is a root, as the skeleton writer reads it.</remarks>
    private int[] Hierarchy(int nodeCount, IReadOnlyList<int> joints)
    {
        var parents = new int[nodeCount];
        Array.Fill(parents, -1);
        var objects = _file.Objects.Count;
        for (var part = 0; part < objects; part++)
        {
            var parent = _file.Objects[part].ParentIndex;
            parents[joints[part]] = parent >= 0 && parent < objects && parent != part ? joints[parent] : -1;
        }

        return parents;
    }
}
