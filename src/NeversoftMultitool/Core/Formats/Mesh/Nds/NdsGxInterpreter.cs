using System.Collections.Frozen;
using System.Numerics;
using static NeversoftMultitool.Core.Formats.Mesh.Nds.NdsGxMatrixEncoding;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>
///     Runs the DS geometry engine over a display list and returns triangles.
///     Fixed-point conventions are the hardware's: matrices and translations 20.12,
///     vertex coordinates 4.12, VTX_10's three 10-bit fields scaled to 4.12 by a
///     left shift of 6, texcoords 12.4 texels, COLOR is BGR555.
///     Two details are easy to get wrong and both were measured rather than assumed.
///     VTX_DIFF's 10-bit deltas are added to the 4.12 coordinate with NO further
///     scaling; the widely copied "sign extend then divide by 8" reading inflates
///     every axis, and the header's own bounding box shows it (Sk8land 0067ee06
///     declares 21.78/79.01/0.24 and the unscaled reading reproduces it exactly).
///     And each matrix mode needs its own stack: sharing one matrix across
///     projection, position and texture lets a texture transform move the geometry.
/// </summary>
public sealed class NdsGxInterpreter
{
    private const int MatrixSlots = 32;
    private readonly Dictionary<NdsMaterialKey, NdsGeometryGroup> _byMaterial = [];
    private readonly List<NdsGeometryGroup> _groups = [];

    private readonly Matrix4x4[] _matrices = new Matrix4x4[4];
    private readonly Dictionary<int, int> _siteTextures = [];
    private readonly int[] _slotProvenance = new int[MatrixSlots];

    /// <summary>
    ///     The position-matrix stack and the MTX_STORE/MTX_RESTORE slots are THE SAME
    ///     32-entry memory on the GX — PUSH writes <c>slots[ptr++]</c>, POP moves the
    ///     pointer and reloads, STORE/RESTORE address the array directly. A compiled
    ///     display list may lean on that aliasing (a matrix pushed at depth d
    ///     RESTOREd by slot number), so the stack is modelled the hardware's way.
    ///     Measured against the separate-storage model this changes no shipped
    ///     Sk8land model's output — the carts' lists happen to keep the two roles
    ///     disjoint — but only the hardware model is safe to patch animation
    ///     through, and the provenance tracking below depends on the pointer.
    /// </summary>
    private readonly Matrix4x4[] _slots = new Matrix4x4[MatrixSlots];

    private readonly List<Matrix4x4>[] _stacks =
        [[], [], [], []];

    private readonly List<int> _strip = [];
    private readonly Dictionary<int, Matrix4x4> _usedMatrices = [];
    private readonly NdsGxPlacedLighting? _lighting;
    private readonly bool _retainPolygonOrder;
    private uint _nextPolygonOrdinal;
    private NdsGxBoneAncestry? _boneAncestry;
    private NdsGxPlacedLighting? _bindNormalBasis;
    private NdsAuthoredNormal _lastNormal = new(-1, Vector3.Zero, -1);
    private Vector4 _color = Vector4.One;
    private NdsGeometryGroup? _group;
    private NdsMaterialKey _material = new(0, 0, 0, -1);
    private bool _colorFromLighting;
    private Matrix4x4 _savedTextureMatrix = Matrix4x4.Identity;

    private int _mode;

    private int _positionStackPointer;
    private int _primitive = -1;
    private int _provenance = -1;
    private NdsGeometryGroup? _stripGroup;
    private Vector2 _texCoord = Vector2.Zero;
    private int _vx, _vy, _vz;

    public NdsGxInterpreter() : this(null) { }

    internal NdsGxInterpreter(NdsGxPlacedLighting? lighting, bool retainPolygonOrder = false)
    {
        _lighting = lighting;
        _retainPolygonOrder = retainPolygonOrder;
        for (var i = 0; i < _matrices.Length; i++)
        {
            _matrices[i] = Matrix4x4.Identity;
        }

        for (var i = 0; i < MatrixSlots; i++)
        {
            _slots[i] = Matrix4x4.Identity;
            _slotProvenance[i] = -1;
        }
    }

    public IReadOnlyList<NdsGeometryGroup> Groups => _groups;

    /// <summary>
    ///     Every matrix a vertex was transformed by, keyed by provenance. These are
    ///     the model's effective joint globals for the pose the list was run with —
    ///     the bind pose on unpatched data, an animation frame on patched data.
    /// </summary>
    public IReadOnlyDictionary<int, Matrix4x4> UsedMatrices => _usedMatrices;

    /// <summary>The position matrices explicitly stored by the bones list, keyed by operand provenance.</summary>
    internal IReadOnlyDictionary<int, Matrix4x4> BoneMatrices =>
        _boneAncestry is { } bones ? bones.Matrices : FrozenDictionary<int, Matrix4x4>.Empty;

    /// <summary>The stored bone that each unambiguous draw matrix inherits from.</summary>
    internal IReadOnlyDictionary<int, int> BoneByDrawProvenance =>
        _boneAncestry is { } bones ? bones.Parents : FrozenDictionary<int, int>.Empty;

    /// <summary>Modes 1 (position) and 2 (position+vector) share the position matrix.</summary>
    private int Slot => _mode == 2 ? 1 : _mode;

    private ref Matrix4x4 Current => ref _matrices[Slot];

    public static IReadOnlyList<NdsGeometryGroup> Run(ReadOnlySpan<byte> data, NdsGeometryFile file)
    {
        return RunInterpreter(data, file).Groups;
    }

    /// <summary>Runs the list and returns the interpreter itself, for callers that also need <see cref="UsedMatrices" />.</summary>
    public static NdsGxInterpreter RunInterpreter(ReadOnlySpan<byte> data, NdsGeometryFile file)
        => Read(data, file, null);

    internal static NdsGxInterpreter RunBindWithNormals(ReadOnlySpan<byte> data, NdsGeometryFile file) =>
        Read(data, file, null, new NdsGxPlacedLighting());

    internal static IReadOnlyList<NdsGeometryGroup> RunPlaced(ReadOnlySpan<byte> data, NdsGeometryFile file,
        NdsGxPlacedLighting lighting) => Read(data, file, lighting).Groups;

    internal static IReadOnlyList<NdsGeometryGroup> RunLevel(ReadOnlySpan<byte> data, NdsGeometryFile file,
        NdsGxPlacedLighting? lighting = null) => Read(data, file, lighting, retainPolygonOrder: true).Groups;

    internal static NdsGxInterpreter RunPlacedInterpreter(ReadOnlySpan<byte> data, NdsGeometryFile file,
        NdsGxPlacedLighting lighting, bool bindNormals = false) =>
        Read(data, file, lighting, bindNormals ? new NdsGxPlacedLighting() : null);

    /// <summary>Replays a separate bone matrix list before the geometry that restores its slots.</summary>
    internal static NdsGxInterpreter RunWithBones(ReadOnlySpan<byte> geometry, NdsGeometryFile file,
        ReadOnlySpan<byte> bones, NdsGeometryFile boneFile, NdsGxPlacedLighting? lighting = null,
        bool bindNormals = false)
    {
        var interpreter = new NdsGxInterpreter(lighting)
        {
            _boneAncestry = new NdsGxBoneAncestry(),
            _bindNormalBasis = bindNormals ? new NdsGxPlacedLighting() : null
        };
        interpreter.Replay(bones, boneFile, bonePrelude: true);
        interpreter.Replay(geometry, file);
        return interpreter;
    }

    private static NdsGxInterpreter Read(ReadOnlySpan<byte> data, NdsGeometryFile file, NdsGxPlacedLighting? lighting,
        NdsGxPlacedLighting? normalBasis = null, bool retainPolygonOrder = false)
    {
        var interpreter = new NdsGxInterpreter(lighting, retainPolygonOrder) { _bindNormalBasis = normalBasis };
        interpreter.Replay(data, file);
        return interpreter;
    }

    private void Replay(ReadOnlySpan<byte> data, NdsGeometryFile file, bool bonePrelude = false)
    {
        foreach (var subObject in file.SubObjects)
        {
            foreach (var site in subObject.PatchSites)
            {
                _siteTextures[bonePrelude ? ~site : site] = subObject.TextureIndex;
            }
        }

        // Bone offsets start beyond the file header. Their complements keep matrix identities
        // disjoint from geometry's raw offsets and leave -1 available for the initial matrix.
        NdsDisplayList.Walk(data, file.DisplayListStart, file.DisplayListEnd,
            bonePrelude ? ExecuteBoneCommand : Execute);
    }

    private void ExecuteBoneCommand(byte opcode, ReadOnlySpan<uint> parameters, int offset)
    {
        Execute(opcode, parameters, ~offset);
        if (opcode == NdsGxCommand.MatrixStore && Slot == 1 && _provenance < -1)
        {
            _boneAncestry!.Store(_provenance, Current);
        }
    }

    public void Execute(byte opcode, ReadOnlySpan<uint> p)
    {
        Execute(opcode, p, -1);
    }

    public void Execute(byte opcode, ReadOnlySpan<uint> p, int parameterOffset)
    {
        _lighting?.Execute(opcode, p, _mode);
        _bindNormalBasis?.Execute(opcode, p, _mode);
        switch (opcode)
        {
            case NdsGxCommand.MatrixMode:
                _mode = (int)(p[0] & 3);
                break;
            case NdsGxCommand.MatrixPush:
                if (Slot == 3)
                {
                    _savedTextureMatrix = Current;
                }
                else if (Slot == 1)
                {
                    if (_positionStackPointer < 31)
                    {
                        _slots[_positionStackPointer] = Current;
                        _slotProvenance[_positionStackPointer] = _provenance;
                    }

                    _positionStackPointer = Math.Min(_positionStackPointer + 1, 63);
                }
                else
                {
                    _stacks[Slot].Add(Current);
                }

                break;
            case NdsGxCommand.MatrixPop:
                PopMatrix((int)(p[0] & 0x3F));
                break;
            case NdsGxCommand.MatrixStore:
                if (Slot == 3)
                {
                    _savedTextureMatrix = Current;
                    break;
                }
                _slots[p[0] & 31] = Current;
                _slotProvenance[p[0] & 31] = _provenance;
                break;
            case NdsGxCommand.MatrixRestore:
                if (Slot == 3)
                {
                    Current = _savedTextureMatrix;
                    break;
                }
                Current = _slots[p[0] & 31];
                _provenance = _slotProvenance[p[0] & 31];
                break;
            case NdsGxCommand.MatrixIdentity:
                Current = Matrix4x4.Identity;
                Mutated(parameterOffset);
                break;
            case NdsGxCommand.MatrixLoad4x4:
                Current = Read4X4(p);
                Mutated(parameterOffset);
                break;
            case NdsGxCommand.MatrixLoad4x3:
                Current = Read4X3(p);
                Mutated(parameterOffset);
                break;
            case NdsGxCommand.MatrixMultiply4x4:
                Current = Read4X4(p) * Current;
                Mutated(parameterOffset, relative: true);
                break;
            case NdsGxCommand.MatrixMultiply4x3:
                Current = Read4X3(p) * Current;
                Mutated(parameterOffset, relative: true);
                break;
            case NdsGxCommand.MatrixMultiply3x3:
                Current = Read3X3(p) * Current;
                Mutated(parameterOffset, relative: true);
                break;
            case NdsGxCommand.MatrixScale:
                Current = Matrix4x4.CreateScale(Fixed(p[0]), Fixed(p[1]), Fixed(p[2])) * Current;
                Mutated(parameterOffset, relative: true);
                break;
            case NdsGxCommand.MatrixTranslate:
                Current = Matrix4x4.CreateTranslation(Fixed(p[0]), Fixed(p[1]), Fixed(p[2])) * Current;
                Mutated(parameterOffset, relative: true);
                break;
            case NdsGxCommand.Color:
                _color = FromBgr555(p[0]);
                _colorFromLighting = false;
                break;
            case NdsGxCommand.Normal:
                if (_bindNormalBasis is not null)
                    _lastNormal = new((int)(p[0] & 0x3FFFFFFF), _bindNormalBasis.TransformedNormal(p[0]), _provenance);
                if (_lighting is not null && _lighting.TryShade(p[0], out var shaded))
                {
                    _color = shaded;
                    _colorFromLighting = false;
                }
                else
                    _colorFromLighting = true;
                break;
            case NdsGxCommand.DiffuseAmbient:
                // The set-colour bit copies DIF directly to the current vertex colour.
                if ((p[0] & 0x8000) != 0)
                {
                    _color = FromBgr555(p[0]);
                    _colorFromLighting = false;
                }
                break;
            case NdsGxCommand.TexCoord:
                _texCoord = NdsGxMatrixEncoding.ReadTextureCoordinate(p[0], _material.TexImageParam, _matrices[3]);
                break;
            case NdsGxCommand.Vertex16:
                _vx = (short)(p[0] & 0xFFFF);
                _vy = (short)(p[0] >> 16);
                _vz = (short)(p[1] & 0xFFFF);
                Emit();
                break;
            case NdsGxCommand.Vertex10:
                _vx = (short)((p[0] & 0x3FF) << 6);
                _vy = (short)(((p[0] >> 10) & 0x3FF) << 6);
                _vz = (short)(((p[0] >> 20) & 0x3FF) << 6);
                Emit();
                break;
            case NdsGxCommand.VertexXy:
                _vx = (short)(p[0] & 0xFFFF);
                _vy = (short)(p[0] >> 16);
                Emit();
                break;
            case NdsGxCommand.VertexXz:
                _vx = (short)(p[0] & 0xFFFF);
                _vz = (short)(p[0] >> 16);
                Emit();
                break;
            case NdsGxCommand.VertexYz:
                _vy = (short)(p[0] & 0xFFFF);
                _vz = (short)(p[0] >> 16);
                Emit();
                break;
            case NdsGxCommand.VertexDiff:
                _vx += (short)((p[0] & 0x3FF) << 6) >> 6;
                _vy += (short)(((p[0] >> 10) & 0x3FF) << 6) >> 6;
                _vz += (short)(((p[0] >> 20) & 0x3FF) << 6) >> 6;
                Emit();
                break;
            case NdsGxCommand.PolygonAttr:
                SetMaterial(_material with { PolygonAttr = p[0] });
                break;
            case NdsGxCommand.TexImageParam:
                // The parameter's VRAM address is blank on disk; the texture is
                // named by whichever sub-object lists THIS word as a patch site.
                SetMaterial(_material with
                {
                    TexImageParam = p[0],
                    TextureIndex = _siteTextures.GetValueOrDefault(parameterOffset, -1)
                });
                break;
            case NdsGxCommand.PaletteBase:
                SetMaterial(_material with { PaletteBase = p[0] });
                break;
            case NdsGxCommand.BeginVertices:
                _primitive = (int)(p[0] & 3);
                _strip.Clear();
                break;
            case NdsGxCommand.EndVertices:
                _primitive = -1;
                _strip.Clear();
                break;
        }
    }

    /// <summary>A position-mode mutation site becomes the current matrix's identity.</summary>
    private void Mutated(int parameterOffset, bool relative = false)
    {
        if (Slot == 1)
        {
            if (parameterOffset >= 0)
            {
                _boneAncestry?.AssociateDraw(parameterOffset, relative ? _provenance : -1);
            }

            _provenance = parameterOffset;
        }
    }

    private void PopMatrix(int count)
    {
        if (Slot == 3)
        {
            Current = _savedTextureMatrix;
            return;
        }
        // The pop count is a 6-bit SIGNED stack-pointer delta: positive pops,
        // negative moves the pointer back up, zero reloads the current top.
        var n = count >= 0x20 ? count - 64 : count;
        if (Slot == 1)
        {
            _positionStackPointer = Math.Clamp(_positionStackPointer - n, 0, 63);
            if (_positionStackPointer < 31)
            {
                Current = _slots[_positionStackPointer];
                _provenance = _slotProvenance[_positionStackPointer];
            }

            return;
        }

        var stack = _stacks[Slot];
        for (var i = 0; i < Math.Max(1, Math.Abs(n)) && stack.Count > 0; i++)
        {
            Current = stack[^1];
            stack.RemoveAt(stack.Count - 1);
        }
    }

    private void SetMaterial(NdsMaterialKey key)
    {
        _material = key;
        _group = null;
    }

    private NdsGeometryGroup Group()
    {
        if (_group != null)
        {
            return _group;
        }

        if (!_byMaterial.TryGetValue(_material, out var group))
        {
            group = new NdsGeometryGroup { Material = _material };
            _byMaterial[_material] = group;
            _groups.Add(group);
        }

        _group = group;
        return group;
    }

    private void Emit()
    {
        if (_primitive < 0)
        {
            return;
        }

        var group = Group();
        var texGen = _material.TexImageParam >> 30;
        group.UsesUnresolvedVertexState |= _colorFromLighting || _material.HasTexture && texGen >= 2;
        if (!ReferenceEquals(group, _stripGroup))
        {
            // Vertex indices are per group, so a render-state change mid-primitive
            // would otherwise index the previous group's vertex list.
            _strip.Clear();
            _stripGroup = group;
        }

        var localPosition = new Vector3(_vx / 4096f, _vy / 4096f, _vz / 4096f);
        var position = Vector3.Transform(localPosition, _matrices[1]);
        _usedMatrices[_provenance] = _matrices[1];
        group.Vertices.Add(new NdsVertex(position, _color, _texCoord, _provenance)
        {
            LocalPosition = localPosition
        });
        if (_bindNormalBasis is not null) (group.BindNormals ??= []).Add(_lastNormal);
        _strip.Add(group.Vertices.Count - 1);
        var previousIndexCount = group.Indices.Count;
        Assemble(group);
        if (_retainPolygonOrder && group.Indices.Count != previousIndexCount)
        {
            // One vertex submission completes one GX polygon. Both triangles of a quad carry its ordinal.
            var ordinal = _nextPolygonOrdinal++;
            var polygons = group.PolygonOrdinals ??= [];
            for (var index = previousIndexCount; index < group.Indices.Count; index += 3)
            {
                polygons.Add(ordinal);
            }
        }
    }

    private void Assemble(NdsGeometryGroup group)
    {
        var n = _strip.Count;
        switch (_primitive)
        {
            case 0 when n == 3:
                Triangle(group, _strip[0], _strip[1], _strip[2]);
                _strip.Clear();
                break;
            case 1 when n == 4:
                Triangle(group, _strip[0], _strip[1], _strip[2]);
                Triangle(group, _strip[0], _strip[2], _strip[3]);
                _strip.Clear();
                break;
            case 2 when n >= 3:
                // Triangle strip: alternate winding so every face keeps one orientation.
                if (n % 2 == 1)
                {
                    Triangle(group, _strip[n - 3], _strip[n - 2], _strip[n - 1]);
                }
                else
                {
                    Triangle(group, _strip[n - 2], _strip[n - 3], _strip[n - 1]);
                }

                break;
            case 3 when n >= 4 && n % 2 == 0:
                Triangle(group, _strip[n - 4], _strip[n - 3], _strip[n - 1]);
                Triangle(group, _strip[n - 4], _strip[n - 1], _strip[n - 2]);
                break;
        }
    }

    private static void Triangle(NdsGeometryGroup group, int a, int b, int c)
    {
        group.Indices.Add(a);
        group.Indices.Add(b);
        group.Indices.Add(c);
    }

    private static Vector4 FromBgr555(uint value)
    {
        return new Vector4(
            (value & 31) / 31f,
            ((value >> 5) & 31) / 31f,
            ((value >> 10) & 31) / 31f,
            1f);
    }

}
