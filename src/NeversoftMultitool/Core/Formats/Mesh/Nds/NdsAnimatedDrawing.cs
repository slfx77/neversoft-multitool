// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>Resolves a DS draw's own matrix operands or its separate bones display list.</summary>
internal readonly ref struct NdsAnimatedDrawing
{
    private readonly ReadOnlySpan<byte> _geometryData;
    private readonly ReadOnlySpan<byte> _boneData;
    private readonly NdsGeometryFile? _boneFile;

    internal NdsAnimatedDrawing(ReadOnlySpan<byte> data, NdsGeometryFile geometry,
        ReadOnlySpan<byte> boneData = default, NdsGeometryFile? boneFile = null)
    {
        _geometryData = data;
        Geometry = geometry;
        _boneData = boneData;
        _boneFile = boneFile;
    }

    internal NdsGeometryFile Geometry { get; }
    internal NdsGeometryFile Rig => _boneFile ?? Geometry;
    internal bool UsesSeparateBones => _boneFile is not null;

    internal NdsGxInterpreter ReadBind(bool normals)
    {
        if (_boneFile is not null)
        {
            return NdsGxInterpreter.RunWithBones(_geometryData, Geometry, _boneData, _boneFile, bindNormals: normals);
        }
        return normals ? NdsGxInterpreter.RunBindWithNormals(_geometryData, Geometry)
            : NdsGxInterpreter.RunInterpreter(_geometryData, Geometry);
    }

    internal NdsGxInterpreter ReadPose(NdsAnimationFile clip, int frame, NdsGxPlacedLighting? lighting = null,
        bool bindNormals = false)
    {
        if (_boneFile is not null)
        {
            var posedBones = NdsPoseScatter.Apply(_boneData, _boneFile, clip, frame);
            return NdsGxInterpreter.RunWithBones(_geometryData, Geometry, posedBones, _boneFile, lighting, bindNormals);
        }
        var posed = NdsPoseScatter.Apply(_geometryData, Geometry, clip, frame);
        if (lighting is not null)
        {
            return NdsGxInterpreter.RunPlacedInterpreter(posed, Geometry, lighting, bindNormals);
        }
        return bindNormals ? NdsGxInterpreter.RunBindWithNormals(posed, Geometry)
            : NdsGxInterpreter.RunInterpreter(posed, Geometry);
    }
}
