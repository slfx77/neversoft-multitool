// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Rendering;

/// <summary>Evaluates retained revision-6 surface colors on the existing presentation clock.</summary>
internal sealed class PsxDisplayCornerSource : INativeScenePs1CornerSource
{
    private readonly PsxNativeColourPulse _pulse;
    private readonly Dictionary<(int Mesh, int Primitive), SceneAttributeStream> _streams;
    private readonly Vector4[] _colors;
    private uint? _colorFrame;

    private PsxDisplayCornerSource(PsxNativeColourPulse pulse,
        Dictionary<(int Mesh, int Primitive), SceneAttributeStream> streams)
    {
        _pulse = pulse;
        _streams = streams;
        _colors = new Vector4[pulse.ChannelCount];
        Targets = streams.Keys.Select(static key =>
            new ScenePs1CornerTarget(key.Mesh, key.Primitive, ScenePs1CornerChannels.Color)).ToArray();
    }

    public IReadOnlyList<ScenePs1CornerTarget> Targets { get; }

    internal static Func<INativeScenePs1CornerSource>? CreateFactory(SharedModelDocument scene)
    {
        if (PsxNativeColourPulse.ReadScene(scene) is not { } pulse)
        {
            return null;
        }

        var streams = new Dictionary<(int Mesh, int Primitive), SceneAttributeStream>();
        for (var meshIndex = 0; meshIndex < scene.Meshes.Count; meshIndex++)
        {
            var primitives = scene.Meshes[meshIndex].Primitives;
            for (var primitiveIndex = 0; primitiveIndex < primitives.Count; primitiveIndex++)
            {
                var stream = primitives[primitiveIndex].Attributes.SingleOrDefault(
                    static attribute => attribute.Semantic == PsxNativeColourPulse.Semantic);
                if (stream is not null && HasPulsedCorners(stream))
                {
                    streams.Add((meshIndex, primitiveIndex), stream);
                }
            }
        }

        return streams.Count == 0 ? null : () => new PsxDisplayCornerSource(pulse, streams);
    }

    public bool Write(in ScenePs1CornerFrame frame)
    {
        var colorFrame = PsxNativeColourPulse.FrameAtTime(frame.PresentationTimeSeconds);
        if (_colorFrame != colorFrame)
        {
            for (var channel = 0; channel < _colors.Length; channel++)
            {
                _colors[channel] = _pulse.SampleChannelAtFrame(channel, colorFrame);
            }

            _colorFrame = colorFrame;
        }

        var stream = _streams[(frame.MeshIndex, frame.PrimitiveIndex)];
        var vertices = frame.Primitive.Vertices;
        var corners = frame.Corners;
        for (var index = 0; index < corners.Length; index++)
        {
            var code = stream.GetTupleBytes(index)[0];
            corners[index].Color = code == 0 ? vertices[index].Color : _colors[code - 1];
        }

        return true;
    }

    private static bool HasPulsedCorners(SceneAttributeStream stream)
    {
        for (var index = 0; index < stream.Count; index++)
        {
            if (stream.GetTupleBytes(index)[0] != 0)
            {
                return true;
            }
        }

        return false;
    }
}
#endif
