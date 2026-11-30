// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>Evaluates the diffuse, ambient and emissive NORMAL state used by static DS level placements.</summary>
internal sealed class NdsGxPlacedLighting
{
    private readonly NdsGxDirectionMatrix?[] _stack = new NdsGxDirectionMatrix?[32];
    private readonly (int X, int Y, int Z)?[] _directions = new (int, int, int)?[4];
    private readonly int[] _colors = new int[4];
    private NdsGxDirectionMatrix? _basis;
    private uint? _diffuseAmbient;
    private uint? _specularEmission;
    private uint _polygon, _activeLights;
    private int _pointer;

    // An unlit bind-pose read still needs the original GX vector matrix and its stack.
    internal NdsGxPlacedLighting() => _basis = NdsGxDirectionMatrix.Identity;

    internal Vector3 TransformedNormal(uint word)
    {
        var value = Transform(word, _basis) ??
            throw new InvalidDataException("No vector matrix is available for the DS selection normal.");
        return new Vector3(SignExtend(value.X, 11), SignExtend(value.Y, 11), SignExtend(value.Z, 11)) / 512f;
    }

    internal NdsGxPlacedLighting(IReadOnlyList<NdsGxLight> slots, NdsGxDirectionMatrix modelBasis)
    {
        if (slots.Count != 4) throw new ArgumentException("Four GX light slots are required.", nameof(slots));
        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            if ((slot.ColorWord >> 30) != i || slot.VectorWord is { } word && (word >> 30) != i)
                throw new ArgumentException("A GX light word addresses a different slot.", nameof(slots));
            // The level submits directions in the world frame before installing the
            // model basis. An inactive slot can retain an unspecified previous vector.
            if (slot.VectorWord is { } vector) SetDirection(vector, NdsGxDirectionMatrix.Identity);
            _colors[i] = (int)(slot.ColorWord & 0x7FFF);
        }
        _basis = modelBasis;
    }

    internal void Execute(byte command, ReadOnlySpan<uint> words, int matrixMode)
    {
        switch (command)
        {
            case NdsGxCommand.DiffuseAmbient: _diffuseAmbient = words[0]; break;
            case NdsGxCommand.SpecularEmission: _specularEmission = words[0]; break;
            case NdsGxCommand.PolygonAttr: _polygon = words[0]; break;
            case NdsGxCommand.BeginVertices: _activeLights = _polygon & 15; break;
            case NdsGxCommand.LightColor: _colors[words[0] >> 30] = (int)(words[0] & 0x7FFF); break;
            case NdsGxCommand.LightVector: SetDirection(words[0], _basis); break;
            default:
                if (matrixMode is 1 or 2 && command is >= NdsGxCommand.MatrixPush and <= NdsGxCommand.MatrixMultiply3x3)
                    MatrixCommand(command, words, matrixMode);
                break;
        }
    }

    private void MatrixCommand(byte command, ReadOnlySpan<uint> words, int mode)
    {
        // Both position modes save and restore the vector stack. Only mode 2 loads
        // or multiplies its basis. MTX_SCALE operates on position alone.
        switch (command)
        {
            case NdsGxCommand.MatrixPush:
                _stack[_pointer & 31] = _basis;
                _pointer = (_pointer + 1) & 63;
                break;
            case NdsGxCommand.MatrixPop:
                int count = SignExtend((int)words[0], 6);
                _pointer = (_pointer - count) & 63;
                _basis = _stack[_pointer & 31];
                break;
            case NdsGxCommand.MatrixStore: _stack[words[0] & 31] = _basis; break;
            case NdsGxCommand.MatrixRestore: _basis = _stack[words[0] & 31]; break;
            case NdsGxCommand.MatrixIdentity when mode == 2:
                _basis = NdsGxDirectionMatrix.Identity;
                break;
            case NdsGxCommand.MatrixLoad4x4 or NdsGxCommand.MatrixLoad4x3 when mode == 2:
                _basis = NdsGxDirectionMatrix.Read(words, command == NdsGxCommand.MatrixLoad4x4);
                break;
            case NdsGxCommand.MatrixMultiply4x4 or NdsGxCommand.MatrixMultiply4x3 or
                 NdsGxCommand.MatrixMultiply3x3 when mode == 2:
                var local = NdsGxDirectionMatrix.Read(words, command == NdsGxCommand.MatrixMultiply4x4);
                _basis = _basis is { } parent ? local?.Multiply(parent) : null;
                break;
        }
    }

    private void SetDirection(uint word, NdsGxDirectionMatrix? basis)
    {
        var transformed = Transform(word, basis);
        _directions[word >> 30] = transformed is { } v
            ? (SignExtend(-v.X, 11), SignExtend(-v.Y, 11), SignExtend(-v.Z, 11)) : null;
    }

    internal bool TryShade(uint packedNormal, out Vector4 color)
    {
        color = default;
        if (_diffuseAmbient is not { } diffuse || _specularEmission is not { } emission ||
            (emission & 0x7FFF) != 0 || Transform(packedNormal, _basis) is not { } n)
            return false;

        int nx = SignExtend(n.X, 11), ny = SignExtend(n.Y, 11), nz = SignExtend(n.Z, 11);
        Span<int> channels = stackalloc int[3];
        for (var c = 0; c < channels.Length; c++) channels[c] = Channel(emission >> 16, c) << 14;
        for (var i = 0; i < _colors.Length; i++)
        {
            if ((_activeLights & (1 << i)) == 0 || _colors[i] == 0) continue;
            if (_directions[i] is not { } light) return false;
            // Each signed product loses its own nine fractional bits before the dot sum.
            var dot = ((nx * light.X) >> 9) + ((ny * light.Y) >> 9) + ((nz * light.Z) >> 9);
            for (var c = 0; c < channels.Length; c++)
            {
                var intensity = Channel((uint)_colors[i], c);
                var ambient = (Channel(diffuse >> 16, c) * intensity) << 9;
                var reflected = dot <= 0 ? 0 : (Channel(diffuse, c) * intensity * SignExtend(dot, 11)) & 0xFFFFF;
                channels[c] += ambient + reflected;
            }
        }
        color = new Vector4(ToFloat(channels[0]), ToFloat(channels[1]), ToFloat(channels[2]), 1f);
        return true;
    }

    private static (int X, int Y, int Z)? Transform(uint word, NdsGxDirectionMatrix? basis) =>
        basis?.Transform(SignExtend((int)word, 10), SignExtend((int)(word >> 10), 10),
            SignExtend((int)(word >> 20), 10));

    private static int SignExtend(int value, int bits) => (value << (32 - bits)) >> (32 - bits);
    private static int Channel(uint value, int c) => (int)(value >> (5 * c) & 31);
    private static float ToFloat(int channel) => Math.Min(31, channel >> 14) / 31f;
}
