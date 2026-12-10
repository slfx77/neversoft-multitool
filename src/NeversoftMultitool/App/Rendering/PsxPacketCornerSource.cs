// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Rendering;

/// <summary>Writes the packet colors, texel addresses and sprite positions supplied by the source game.</summary>
internal sealed class PsxPacketCornerSource : INativeScenePs1CornerSource
{
    private readonly PsxPacketSurfaceFrame? _surfaces;
    private readonly PsxSpriteExpansion? _spriteExpansion;

    private PsxPacketCornerSource(SharedModelDocument scene)
    {
        _surfaces = PsxPacketSurfaceFrame.TryCreate(scene);
        _spriteExpansion = PsxSpriteCornerScene.ReadScene(scene);
        var targets = new List<ScenePs1CornerTarget>();
        for (var mesh = 0; mesh < scene.Meshes.Count; mesh++)
        {
            var primitives = scene.Meshes[mesh].Primitives;
            for (var primitive = 0; primitive < primitives.Count; primitive++)
            {
                var channels = ScenePs1CornerChannels.None;
                if (_surfaces?.Draws(mesh, primitive) == true)
                {
                    channels |= ScenePs1CornerChannels.Color | ScenePs1CornerChannels.TexCoord;
                }

                if (_spriteExpansion is not null && PsxSpriteCornerStreams.IsDeclared(primitives[primitive]))
                {
                    channels |= ScenePs1CornerChannels.ClipPosition;
                }

                if (channels != ScenePs1CornerChannels.None)
                {
                    targets.Add(new ScenePs1CornerTarget(mesh, primitive, channels));
                }
            }
        }

        Targets = targets.AsReadOnly();
    }

    public IReadOnlyList<ScenePs1CornerTarget> Targets { get; }

    internal static Func<INativeScenePs1CornerSource>? CreateFactory(SharedModelDocument scene) =>
        PsxPacketSurfaceEffects.ReadScene(scene) is not null || PsxSpriteCornerScene.ReadScene(scene) is not null
            ? () => new PsxPacketCornerSource(scene)
            : null;

    public bool Write(in ScenePs1CornerFrame frame)
    {
        if ((frame.Channels & ScenePs1CornerChannels.ClipPosition) != 0 && !WriteSprite(in frame))
        {
            return false;
        }

        if ((frame.Channels & ScenePs1CornerChannels.Color) != 0)
        {
            WriteSurfaces(in frame);
        }

        return true;
    }

    private bool WriteSprite(in ScenePs1CornerFrame frame)
    {
        if (!frame.IsPerspective || !PsxSpriteCornerProjection.IsSymmetricRigidPerspective(frame.ViewProjection) ||
            !PsxSpriteCornerProjection.TryReadUniformScale(frame.World, out _))
        {
            return false;
        }

        var anchors = frame.Primitive.Attributes[PsxSpriteCornerStreams.AnchorAttribute];
        var mates = frame.Primitive.Attributes[PsxSpriteCornerStreams.MateAttribute];
        var expansion = _spriteExpansion!;
        var corners = frame.Corners;
        for (var index = 0; index < corners.Length; index++)
        {
            var anchor = ReadVector4(anchors.GetTupleBytes(index));
            var mate = ReadVector4(mates.GetTupleBytes(index));
            corners[index].ClipPosition = PsxSpriteCornerProjection.ExpandWithSurfacePosition(
                new Vector3(anchor.X, anchor.Y, anchor.Z), new Vector3(mate.X, mate.Y, mate.Z), anchor.W,
                frame.World, frame.ViewProjection, expansion.CornerScale, expansion.AspectScale, out var surfacePosition);
            corners[index].SurfacePosition = surfacePosition;
        }

        return true;
    }

    private void WriteSurfaces(in ScenePs1CornerFrame frame)
    {
        var surfaces = _surfaces!;
        surfaces.Evaluate(surfaces.Clock.VblanksAt(frame.PresentationTimeSeconds));
        var (offset, length) = surfaces.Range(frame.MeshIndex, frame.PrimitiveIndex);
        var data = surfaces.Bytes.AsSpan(offset, length);
        var corners = frame.Corners;
        for (var index = 0; index < corners.Length; index++)
        {
            var vertex = data[(index * PsxPacketSurfaceFrame.Stride)..];
            corners[index].Color = ReadVector4(vertex);
            corners[index].TexCoord = new Vector2(ReadSingle(vertex[16..]), ReadSingle(vertex[20..]));
        }
    }

    private static Vector4 ReadVector4(ReadOnlySpan<byte> bytes) =>
        new(ReadSingle(bytes), ReadSingle(bytes[4..]), ReadSingle(bytes[8..]), ReadSingle(bytes[12..]));

    private static float ReadSingle(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadSingleLittleEndian(bytes);
}
#endif
