// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

/// <summary>Applies the colour selected for a WorldZone draw to its original vertex channels.</summary>
internal readonly struct Ps2WorldzoneVertexColour
{
    private readonly Vector4 _gain;
    private readonly bool _writeIntegerRgb;

    private Ps2WorldzoneVertexColour(uint packed, bool preserveAlpha, bool writeIntegerRgb)
    {
        _gain = new Vector4((byte)packed, (byte)(packed >> 8), (byte)(packed >> 16),
            preserveAlpha ? 128 : (byte)(packed >> 24)) / 128f;
        _writeIntegerRgb = writeIntegerRgb;
    }

    // The retail VU colour path writes FTOI0 RGB before interpolation and keeps the input alpha.
    internal static Ps2WorldzoneVertexColour FromSector(uint packed) => new(packed, true, true);

    internal static Ps2WorldzoneVertexColour FromNode(uint packed, bool billboard) => new(packed, billboard, false);

    internal Vector4 Apply(Vector4 source)
    {
        var product = Vector4.Min(source * _gain, new Vector4(255));
        return _writeIntegerRgb
            ? new Vector4(MathF.Truncate(product.X), MathF.Truncate(product.Y), MathF.Truncate(product.Z), source.W)
            : product;
    }
}
