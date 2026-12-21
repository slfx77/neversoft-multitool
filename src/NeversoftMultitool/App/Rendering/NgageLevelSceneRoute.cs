// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.Numerics;
using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.WinUI.Direct3D12;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Slfx77.Multitool.WinUI.Direct3D12.Shaders;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.DXGI;
using ModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Rendering;

/// <summary>Draws an N-Gage level's opaque faces as the port's software GPU draws them (route K10, batch 1).</summary>
/// <remarks>
///     A separate route for the same admitted PSX v4 packet scene the PS1 route draws: Shared owns geometry, poses,
///     targets, inspection and submission; this route owns its pipelines and the face records
///     (<see cref="NgageLevelFaces" />) its pixel stage reads (<see cref="NgageLevelShader" />). Every face is tested
///     front or back on the whole face, as the engine does, so the rasterizer culls nothing. When the ordering table
///     inputs are available, the depth test compares the face keys to reproduce opaque packet ordering. A semi-transparent
///     primitive and one whose texture uses a later key or cannot be read (<see cref="NgageClutKeys" />) have no face
///     records and are left out; the preparation names them. The colour pipelines
///     take the host's sample count, as the PS1 route's do; inspection takes one sample.
/// </remarks>
internal sealed class NgageLevelSceneRoute : IDirect3D12NativeSceneDrawRoute
{
    // Winding and wireframe, for the colour programs and then the inspection programs.
    private const int VariantCount = 4;

    private static readonly InputElementDescription[] InputElements =
    [
        new("POSITION", 0, Format.R32G32B32_Float, NativeSceneVertexLayout.PositionOffset, 0)
    ];
    private readonly NgageLevelFaces _faces;
    private readonly PsxOrderingDraw? _ordering;
    private readonly RetiredResourceDisposal _resources = new();
    private NativeBufferBlock? _records;
    private ShaderPipelineResources? _pipelines;
    private int? _threadId;
    private uint _sampleCount;
    private bool _initializationAttempted;
    private bool _initialized;
    private bool _stopping;

    /// <summary>Validates the admitted scene and its records without acquiring graphics ownership.</summary>
    /// <param name="document">The scene the PS1 v4 adapter admitted.</param>
    /// <param name="faces">The scene's face records.</param>
    /// <param name="ordering">Verified N-Gage ordering inputs, or null when ordinary depth must decide.</param>
    /// <exception cref="InvalidDataException">The scene or a drawn primitive's records do not fit.</exception>
    internal NgageLevelSceneRoute(ModelDocument document, NgageLevelFaces faces, PsxSceneOrdering? ordering)
    {
        ArgumentNullException.ThrowIfNull(faces);
        PsxV6StaticSceneAdapter.ValidateV4Scene(document);
        var declarations = new List<NativeScenePrimitiveDrawRoute>();
        var recordCount = faces.Records.Length / NgageLevelFaces.RecordWords;
        for (var mesh = 0; mesh < document.Meshes.Count; mesh++)
        {
            for (var primitive = 0; primitive < document.Meshes[mesh].Primitives.Count; primitive++)
            {
                var triangles = document.Meshes[mesh].Primitives[primitive].Indices.Count / 3;
                if (faces.FirstRecord(mesh, primitive) is { } first && first + triangles > recordCount)
                {
                    throw new InvalidDataException("An N-Gage level primitive has too few face records.");
                }
                declarations.Add(new NativeScenePrimitiveDrawRoute(mesh, primitive, []));
            }
        }
        _faces = faces;
        _ordering = ordering is null ? null : new PsxOrderingDraw(document, ordering);
        Document = document;
        Primitives = declarations.AsReadOnly();
    }

    /// <summary>Gets the exact admitted scene.</summary>
    public ModelDocument Document { get; }
    /// <summary>Gets every primitive; one without records (semi-transparent, or left out for its key) draws nothing.</summary>
    public IReadOnlyList<NativeScenePrimitiveDrawRoute> Primitives { get; }
    /// <summary>Gets successful native cleanup completion.</summary>
    internal bool IsDisposed { get; private set; }

    /// <summary>Creates the pipelines and uploads the records once.</summary>
    /// <param name="context">Borrowed preparation device access, valid only for this callback.</param>
    /// <param name="sampleCount">The host's colour sample count; inspection uses one sample.</param>
    public void Initialize(in Direct3D12PreparationContext context, uint sampleCount)
    {
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (_initializationAttempted)
        {
            throw new InvalidOperationException("The N-Gage level route initializes once.");
        }
        ArgumentOutOfRangeException.ThrowIfZero(sampleCount);
        _initializationAttempted = true;
        _threadId = Environment.CurrentManagedThreadId;
        _sampleCount = sampleCount;
        _pipelines = new ShaderPipelineResources(context.Device, VariantCount * 2);
        _resources.Add(_pipelines, "N-Gage level pipelines");
        var bytes = Math.Max((long)_faces.Records.Length * sizeof(uint), 16);
        // The block is placed whole, so the budget is the buffer's allocation size, not its byte count.
        var allocation = context.Device.GetResourceAllocationInfo(0, ResourceDescription.Buffer((ulong)bytes));
        var blocks = new NativeBufferBlocks(context.Device, HeapType.Upload, checked((long)allocation.SizeInBytes), 1);
        _resources.Add(blocks, "N-Gage level face records");
        _records = blocks.EnsureBlock(0, bytes);
        var words = MemoryMarshal.AsBytes(_faces.Records.AsSpan()).ToArray();
        Marshal.Copy(words, 0, _records.MappedPointer, words.Length);
        var orderConstants = _ordering is null ? 0 : PsxOrderingDraw.ConstantWordCount;
        var roots = new List<RootParameter1>
        {
            new(new RootConstants(0, 0, checked((uint)(NgageLevelShader.ConstantWordCount + orderConstants))),
                ShaderVisibility.All),
            new(new RootDescriptorTable1(new DescriptorRange1(DescriptorRangeType.ShaderResourceView, 1, 0)), ShaderVisibility.Pixel),
            new(new RootDescriptorTable1(new DescriptorRange1(DescriptorRangeType.Sampler, 1, 0)), ShaderVisibility.Pixel),
            new(RootParameterType.ShaderResourceView, new RootDescriptor1(1, 0, RootDescriptorFlags.DataStatic), ShaderVisibility.Pixel)
        };
        if (_ordering is not null)
        {
            roots.Add(PsxOrderingDraw.RootParameter);
            _ordering.Initialize(context.Device, _resources);
        }
        _pipelines.Initialize(new VersionedRootSignatureDescription(new RootSignatureDescription1(
            RootSignatureFlags.AllowInputAssemblerInputLayout, roots.ToArray(), [])));
        var source = new ShaderSource("nmt-ngage-level.hlsl",
            (_ordering is null ? string.Empty : PsxOrderingDraw.ShaderDefine) + NgageLevelShader.Source);
        var vertex = ShaderCompiler.CompileSource(source, "VSMain", "vs_5_1");
        var color = ShaderCompiler.CompileSource(source, "PSColor", "ps_5_1");
        var inspection = ShaderCompiler.CompileSource(source, "PSInspection", "ps_5_1");
        for (var variant = 0; variant < VariantCount; variant++)
        {
            _pipelines.CreateGraphics(variant, Pipeline(vertex, color, variant, _sampleCount, false));
            _pipelines.CreateGraphics(variant + VariantCount, Pipeline(vertex, inspection, variant, 1, true));
        }
        _initialized = true;
    }

    /// <summary>Records display-encoded colour.</summary>
    /// <param name="context">The active primitive and camera sample.</param>
    public void RecordColor(in NativeSceneDrawContext context)
    {
        if (context.Pass != NativeSceneDrawPass.Color)
        {
            throw new ArgumentException("A color callback requires the color pass.", nameof(context));
        }
        Record(in context, false);
    }

    /// <summary>Records instance and triangle identities over exactly the pixels the colour pass draws.</summary>
    /// <param name="context">The active integer inspection pass.</param>
    public void RecordInspection(in NativeSceneDrawContext context)
    {
        if (context.Pass != NativeSceneDrawPass.Inspection)
        {
            throw new ArgumentException("An inspection callback requires the inspection pass.", nameof(context));
        }
        Record(in context, true);
    }

    /// <summary>Releases the pipelines and records after the renderer retires their GPU users.</summary>
    public void Dispose()
    {
        VerifyThread();
        _stopping = true;
        _resources.Dispose();
        IsDisposed = true;
    }

    /// <summary>Creates one opaque variant: no rasterizer culling, since the pixel stage tests whole faces.</summary>
    /// <param name="vertex">The vertex program.</param>
    /// <param name="pixel">The colour or identity program.</param>
    /// <param name="variant">Bit 0: clockwise front faces. Bit 1: wireframe.</param>
    /// <param name="samples">The target's sample count.</param>
    /// <param name="inspection">Whether the target stores integer identities.</param>
    /// <returns>The state description.</returns>
    private GraphicsPipelineStateDescription Pipeline(byte[] vertex, byte[] pixel, int variant, uint samples,
        bool inspection)
    {
        var wireframe = (variant & 2) != 0;
        var blend = BlendDescription.Opaque;
        // Vortice's opaque preset enables One/Zero blending, which integer inspection targets forbid.
        blend.RenderTarget[0].BlendEnable = false;
        return new GraphicsPipelineStateDescription
        {
            RootSignature = _pipelines!.RootSignature,
            VertexShader = vertex, PixelShader = pixel,
            BlendState = blend,
            RasterizerState = new RasterizerDescription
            {
                FillMode = wireframe ? FillMode.Wireframe : FillMode.Solid,
                // The winding only gives SV_IsFrontFace its meaning for the inspection filter.
                CullMode = CullMode.None, FrontCounterClockwise = (variant & 1) == 0, DepthClipEnable = true,
                MultisampleEnable = samples > 1, AntialiasedLineEnable = wireframe && samples == 1
            },
            DepthStencilState = new DepthStencilDescription
            {
                DepthEnable = true, DepthWriteMask = DepthWriteMask.All,
                DepthFunc = _ordering is null ? ComparisonFunction.LessEqual : ComparisonFunction.Less,
                StencilEnable = false
            },
            InputLayout = new InputLayoutDescription(InputElements),
            PrimitiveTopologyType = PrimitiveTopologyType.Triangle,
            RenderTargetFormats = [inspection ? Format.R32G32B32A32_UInt : Format.B8G8R8A8_UNorm],
            DepthStencilFormat = Format.D32_Float,
            SampleDescription = new SampleDescription(samples, 0), SampleMask = uint.MaxValue
        };
    }

    /// <summary>Binds one primitive's constants, image and records, then draws its triangles.</summary>
    /// <param name="context">The callback-scoped primitive and view state.</param>
    /// <param name="inspection">Whether integer identities are required.</param>
    private void Record(in NativeSceneDrawContext context, bool inspection)
    {
        VerifyThread();
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (!_initialized)
        {
            throw new InvalidOperationException("The N-Gage level route has not initialized.");
        }
        if (!ReferenceEquals(context.Pose.Document, Document))
        {
            throw new ArgumentException("The shader callback must retain the exact admitted document.", nameof(context));
        }
        if (context.ColorFormat != (inspection ? Format.R32G32B32A32_UInt : Format.B8G8R8A8_UNorm)
            || context.DepthFormat != Format.D32_Float || context.SampleCount != (inspection ? 1 : _sampleCount))
        {
            throw new ArgumentException("The target differs from the prepared N-Gage pipelines.", nameof(context));
        }
        var instance = context.Instance;
        // A semi-transparent face waits for its 12-bit blend. A texture with a later key or unread data is also omitted.
        if (_faces.FirstRecord(instance.MeshIndex, instance.PrimitiveIndex) is not { } first)
        {
            return;
        }
        var matrices = context.Pose.WorldMatrices.Span;
        if ((uint)instance.NodeIndex >= (uint)matrices.Length)
        {
            throw new InvalidOperationException("The posed scene has no world matrix for an N-Gage level primitive's node.");
        }
        var commands = context.Commands;
        commands.SetGraphicsRootSignature(_pipelines!.RootSignature);
        var view = context.ViewProjection;
        var faceToClip = matrices[instance.NodeIndex] * view;
        var framing = context.Framing;
        var origin = new Vector2(framing.X, framing.Y) + context.ViewportTranslation;
        ReadOnlySpan<float> values = stackalloc float[]
        {
            view.M11, view.M12, view.M13, view.M14, view.M21, view.M22, view.M23, view.M24,
            view.M31, view.M32, view.M33, view.M34, view.M41, view.M42, view.M43, view.M44
        };
        for (var index = 0; index < values.Length; index++)
        {
            commands.SetGraphicsRoot32BitConstant(0, BitConverter.SingleToUInt32Bits(values[index]), checked((uint)index));
        }
        commands.SetGraphicsRoot32BitConstant(0, checked((uint)context.InstanceIndex + 1), 16);
        commands.SetGraphicsRoot32BitConstant(0, (uint)context.InspectionFaces, 17);
        commands.SetGraphicsRoot32BitConstant(0, context.WindingClockwise ? 1u : 0u, 18);
        commands.SetGraphicsRoot32BitConstant(0, checked((uint)first), 19);
        ReadOnlySpan<float> placement = stackalloc float[]
        {
            faceToClip.M11, faceToClip.M12, faceToClip.M13, faceToClip.M14,
            faceToClip.M21, faceToClip.M22, faceToClip.M23, faceToClip.M24,
            faceToClip.M31, faceToClip.M32, faceToClip.M33, faceToClip.M34,
            faceToClip.M41, faceToClip.M42, faceToClip.M43, faceToClip.M44,
            origin.X, origin.Y, framing.Width, framing.Height
        };
        for (var index = 0; index < placement.Length; index++)
        {
            commands.SetGraphicsRoot32BitConstant(0, BitConverter.SingleToUInt32Bits(placement[index]),
                checked((uint)(20 + index)));
        }
        commands.SetGraphicsRootShaderResourceView(3, _records!.Resource.GPUVirtualAddress);
        _ordering?.Bind(in context, 4, NgageLevelShader.ConstantWordCount);
        context.BindBaseColorLevelZeroAndSampler(1, 2);
        commands.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.BindGeometry();
        var variant = (context.WindingClockwise ? 1 : 0) | (context.Wireframe ? 2 : 0);
        commands.SetPipelineState(_pipelines.GetPipeline(variant + (inspection ? VariantCount : 0)));
        commands.DrawIndexedInstanced(checked((uint)context.Primitive.Indices.Count), 1, 0, 0, 0);
    }

    /// <summary>Rejects callback or release access from a thread other than the initializing graphics owner.</summary>
    private void VerifyThread()
    {
        if (_threadId is { } thread && thread != Environment.CurrentManagedThreadId)
        {
            throw new InvalidOperationException("N-Gage level pipelines belong to their initializing graphics thread.");
        }
    }
}
#endif
