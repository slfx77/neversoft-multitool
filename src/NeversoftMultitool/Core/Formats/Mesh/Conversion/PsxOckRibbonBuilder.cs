// SPDX-License-Identifier: 0BSD

using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Builds Doctor Octopus's tentacle ribbons as the game's ribbon class lays them out.</summary>
/// <remarks>
///     <para>
///         The ribbon object (final ctor 0x8002F318 with n = 18, init 0x8002F3D8) has 19 points of width 10 and RGB
///         (128, 128, 128) and 18 faces with flags 0x0A81: textured, drawn opaque, double-sided and Gouraud. Face k joins
///         vertices (2k, 2k + 2, 2k + 1, 2k + 3), where vertex 2i is point i less its side and 2i + 1 point i plus its
///         side, and every face carries the whole texture entry (0x8002F618 by checksum), so each segment shows the
///         image once: u runs from point k to point k + 1 and v from the minus side to the plus side.
///     </para>
///     <para>
///         Every point is a joint (<see cref="PsxSplineAppendageRig" />), and its two vertices sit at minus and plus the
///         half-width along the joint's +X, wholly bound to it, so a viewer that turns each joint about its axis toward
///         the camera draws the game's ribbon exactly (<see cref="PsxSplineRibbonMetadata" />). The faces are split per
///         quad because neighbouring faces give a shared point different texels. The face path depth-cues the corner
///         colours as it does the figure's other faces.
///     </para>
///     <para>
///         The texture entry's corners are taken as the image's corner texels, top left, top right, bottom left and
///         bottom right; the loader's placement of an entry inside its image was not read.
///     </para>
/// </remarks>
internal static class PsxOckRibbonBuilder
{
    /// <summary>The ribbon texture, set by checksum (it is listed in claw.psx's texture table).</summary>
    internal const uint TextureHash = 0x9809FFF5u;

    /// <summary>The half-width of every point, in world units (0x8002F7CC, the immediate 10).</summary>
    internal const float HalfWidthWorldUnits = 10f;

    /// <summary>The colour of a corner the game draws at RGB (128, 128, 128) on a textured face: the texel as stored.</summary>
    private static readonly Vector4 NeutralColor = PsxGeometryHelpers.DisplayRgbToLinear(Vector4.One, true);

    /// <summary>The packet colour of that corner, 128 of 255.</summary>
    private static readonly Vector4 NeutralPacket = PsxGeometryHelpers.ToPsxPacketColor(Vector4.One, true);

    /// <summary>Appends one tentacle's ribbon.</summary>
    /// <param name="rig">The planned joints.</param>
    /// <param name="rest">The rest frame of every added joint.</param>
    /// <param name="tentacle">The tentacle, 0 to 3.</param>
    /// <param name="texture">The ribbon texture's size in texels.</param>
    /// <param name="vertices">Receives the corners.</param>
    /// <param name="indices">Receives the triangles.</param>
    /// <param name="influences">Receives each corner's joint.</param>
    /// <returns>The ribbon's joints and half-width.</returns>
    internal static PsxSplineRibbonMetadata Append(PsxSplineAppendageRig rig,
        IReadOnlyList<PsxSplineAppendageFrames.Frame> rest, int tentacle, (int Width, int Height) texture,
        List<ModelVertex> vertices, List<int> indices, List<ModelBoneInfluences> influences)
    {
        var halfWidth = HalfWidthWorldUnits * rig.WorldUnit;
        var joints = new PsxSplineRibbonJoint[PsxSplineAppendageRig.RibbonPoints];
        for (var point = 0; point < joints.Length; point++)
        {
            var bone = rig.RibbonBone(tentacle, point);
            var frame = rest[bone - rig.FirstBone];
            joints[point] = new PsxSplineRibbonJoint(bone, frame.Turn(Vector3.UnitY), frame.Turn(Vector3.UnitZ));
        }

        var left = TexelUv(0, 0, texture);
        var right = TexelUv(texture.Width - 1, 0, texture);
        var bottomLeft = TexelUv(0, texture.Height - 1, texture);
        var bottomRight = TexelUv(texture.Width - 1, texture.Height - 1, texture);
        for (var segment = 0; segment < joints.Length - 1; segment++)
        {
            var near = joints[segment].BoneIndex;
            var far = joints[segment + 1].BoneIndex;
            var nearFrame = rest[near - rig.FirstBone];
            var farFrame = rest[far - rig.FirstBone];
            AddQuad(vertices, indices, influences,
                (Corner(nearFrame, -halfWidth, left), near),
                (Corner(farFrame, -halfWidth, right), far),
                (Corner(nearFrame, halfWidth, bottomLeft), near),
                (Corner(farFrame, halfWidth, bottomRight), far));
        }

        return new PsxSplineRibbonMetadata(joints, halfWidth);
    }

    /// <summary>A corner of a textured Gouraud face the game draws at RGB (128, 128, 128).</summary>
    /// <param name="position">The corner's rest position.</param>
    /// <param name="normal">The corner's rest normal.</param>
    /// <param name="uv">The corner's texture coordinate.</param>
    /// <returns>The corner, with its PlayStation packet colour and flags.</returns>
    internal static ModelVertex NeutralCorner(Vector3 position, Vector3 normal, Vector2 uv)
    {
        return new ModelVertex(position, normal, NeutralColor, uv)
        {
            PsxPacketColor = NeutralPacket,
            PsxPrimitiveFlags = new Vector3(1f, 1f, 1f)
        };
    }

    /// <summary>The texture coordinate of a texel's centre, as the skinned writer maps PlayStation UV bytes.</summary>
    /// <param name="u">The texel column.</param>
    /// <param name="v">The texel row.</param>
    /// <param name="texture">The texture's size in texels.</param>
    /// <returns>The normalised coordinate.</returns>
    internal static Vector2 TexelUv(int u, int v, (int Width, int Height) texture)
    {
        return new Vector2((u + 0.5f) / Math.Max(texture.Width, 1), (v + 0.5f) / Math.Max(texture.Height, 1));
    }

    /// <summary>
    ///     Appends one PlayStation quad from its four slots as the skinned writer emits one: triangles (0, 2, 1) and
    ///     (1, 2, 3), whose front is counter-clockwise in document space.
    /// </summary>
    /// <param name="vertices">Receives the four corners.</param>
    /// <param name="indices">Receives the two triangles.</param>
    /// <param name="influences">Receives each corner's joint, wholly bound.</param>
    /// <param name="slot0">Slot 0 and its joint.</param>
    /// <param name="slot1">Slot 1 and its joint.</param>
    /// <param name="slot2">Slot 2 and its joint.</param>
    /// <param name="slot3">Slot 3 and its joint.</param>
    internal static void AddQuad(List<ModelVertex> vertices, List<int> indices, List<ModelBoneInfluences> influences,
        (ModelVertex Corner, int Joint) slot0, (ModelVertex Corner, int Joint) slot1,
        (ModelVertex Corner, int Joint) slot2, (ModelVertex Corner, int Joint) slot3)
    {
        var offset = vertices.Count;
        foreach (var (corner, joint) in new[] { slot0, slot1, slot2, slot3 })
        {
            vertices.Add(corner);
            influences.Add(ModelBoneInfluences.Single(joint));
        }

        indices.Add(offset);
        indices.Add(offset + 2);
        indices.Add(offset + 1);
        indices.Add(offset + 1);
        indices.Add(offset + 2);
        indices.Add(offset + 3);
    }

    private static ModelVertex Corner(PsxSplineAppendageFrames.Frame frame, float side, Vector2 uv)
    {
        return NeutralCorner(frame.Place(new Vector3(side, 0f, 0f)), frame.Turn(Vector3.UnitZ), uv);
    }
}
