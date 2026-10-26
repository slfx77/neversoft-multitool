// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.WinUI.Direct3D12;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Slfx77.Multitool.WinUI.Direct3D12.Shaders;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.DXGI;
using ModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Rendering;

/// <summary>Original rigid Xbox DDM texture-stage arithmetic on Shared's opaque display-domain target.</summary>
/// <remarks>Shared owns geometry, resources, scheduling and retirement. Each callback draws only its named primitive.
/// Integer D24 and source blend equations do not claim bit-identical NV2A interpolation or depth quantization.
/// The original normal-startup AA profile is selected; alternate runtime AA overrides are not reproduced.
/// Opaque texture-pointer hash order is unavailable outside the original runtime; transparent sphere order is retained.</remarks>
internal sealed class DdmNativeSceneRoute : IDirect3D12NativeSceneDrawRoute
{
    private const int Variants = 8;
    private const int Modes = 4;
    private const int Words = 20;
    internal const string ShaderText = """
        cbuffer DdmConstants : register(b0)
        {
            row_major float4x4 ViewProjection;
            uint InstanceWord;
            uint InspectionFaces;
            uint AlphaMode;
            float DetailScale;
        };
        Texture2D<float4> BaseTexture : register(t0);
        Texture2D<float4> DetailTexture : register(t1);
        SamplerState BaseSampler : register(s0);
        SamplerState DetailSampler : register(s1);
        struct VertexInput { float3 Position : POSITION0; float4 Color : COLOR0; float2 UV : TEXCOORD0; };
        struct PixelInput { float4 Position : SV_Position; float4 Color : COLOR0; float2 UV : TEXCOORD0; };
        PixelInput VSMain(VertexInput input)
        {
            PixelInput output;
            output.Position = mul(float4(input.Position, 1), ViewProjection);
            output.Color = input.Color;
            output.UV = input.UV;
            return output;
        }
        float4 Surface(PixelInput input)
        {
            float4 value = saturate(input.Color * BaseTexture.Sample(BaseSampler, input.UV));
            if ((AlphaMode & 256u) != 0)
                value.rgb = saturate(2 * value.rgb * DetailTexture.Sample(DetailSampler, input.UV * DetailScale).rgb);
            if ((AlphaMode & 255u) == 2 && value.a <= 149.0 / 255.0) discard;
            if ((AlphaMode & 255u) == 3 && value.a <= 0) discard;
            return value;
        }
        float4 PSColor(PixelInput input) : SV_Target { return Surface(input); }
        uint4 PSInspection(PixelInput input, uint primitiveId : SV_PrimitiveID, bool frontFace : SV_IsFrontFace) : SV_Target
        {
            Surface(input);
            if ((InspectionFaces == 1 && !frontFace) || (InspectionFaces == 2 && frontFace)) discard;
            uint depth = asuint(input.Position.z);
            return uint4(InstanceWord, primitiveId + 1u, depth, depth);
        }
        """;
    private static readonly InputElementDescription[] InputElements =
    [
        new("POSITION", 0, Format.R32G32B32_Float, NativeSceneVertexLayout.PositionOffset, 0),
        new("COLOR", 0, Format.R32G32B32A32_Float, NativeSceneVertexLayout.ColorOffset, 0),
        new("TEXCOORD", 0, Format.R32G32_Float, NativeSceneVertexLayout.BaseColorTexCoordOffset, 0)
    ];
    private readonly DdmNativeMaterial[] _materials;
    private ShaderPipelineResources? _pipelines;
    private int? _thread;
    private uint _samples;
    private bool _attempted;
    private bool _initialized;
    private bool _stopping;

    /// <summary>Snapshots exact application declarations without acquiring graphics resources.</summary>
    internal DdmNativeSceneRoute(ModelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;
        _materials = document.Materials.Select(material => DdmNativeMaterial.Read(document, material)).ToArray();
        var declarations = new List<NativeScenePrimitiveDrawRoute>();
        for (var mesh = 0; mesh < document.Meshes.Count; mesh++)
        {
            for (var primitive = 0; primitive < document.Meshes[mesh].Primitives.Count; primitive++)
            {
                var index = document.Meshes[mesh].Primitives[primitive].MaterialIndex
                    ?? throw new InvalidDataException("A source DDM primitive has no material.");
                var alpha = _materials[index].Alpha;
                declarations.Add(new NativeScenePrimitiveDrawRoute(mesh, primitive, [], NativeSceneNormalPolicy.Material,
                    alpha is DdmSourceAlphaMode.AlphaBlend or DdmSourceAlphaMode.Additive
                        ? NativeSceneBlendSubmission.Complete : NativeSceneBlendSubmission.StockSplit));
            }
        }
        Primitives = declarations.AsReadOnly();
    }

    /// <inheritdoc />
    public ModelDocument Document { get; }
    /// <inheritdoc />
    public IReadOnlyList<NativeScenePrimitiveDrawRoute> Primitives { get; }

    /// <inheritdoc />
    public void Initialize(in Direct3D12PreparationContext context, uint sampleCount)
    {
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (_attempted)
        {
            throw new InvalidOperationException("The DDM route initializes once.");
        }
        ArgumentOutOfRangeException.ThrowIfZero(sampleCount);
        _attempted = true;
        _thread = Environment.CurrentManagedThreadId;
        _samples = sampleCount;
        var hasBackground = Document.Nodes.Any(static node => node.Presentation?.IsSky == true);
        _pipelines = new ShaderPipelineResources(context.Device, Variants * Modes * (hasBackground ? 8 : 4));
        _pipelines.Initialize(new VersionedRootSignatureDescription(new RootSignatureDescription1(
            RootSignatureFlags.AllowInputAssemblerInputLayout,
            [
                new RootParameter1(new RootConstants(0, 0, Words), ShaderVisibility.All),
                Table(DescriptorRangeType.ShaderResourceView, 0), Table(DescriptorRangeType.Sampler, 0),
                Table(DescriptorRangeType.ShaderResourceView, 1), Table(DescriptorRangeType.Sampler, 1)
            ], [])));
        var source = new ShaderSource("nmt-ddm-source.hlsl", ShaderText);
        var vertex = ShaderCompiler.CompileSource(source, "VSMain", "vs_5_1");
        var color = ShaderCompiler.CompileSource(source, "PSColor", "ps_5_1");
        var pick = ShaderCompiler.CompileSource(source, "PSInspection", "ps_5_1");
        for (var mode = 0; mode < Modes; mode++)
        {
            for (var variant = 0; variant < Variants * (hasBackground ? 2 : 1); variant++)
            {
                for (var bias = 0; bias < 2; bias++)
                {
                    var index = Index(mode, variant, bias != 0, false);
                    _pipelines.CreateGraphics(index, Pipeline(vertex, color, mode, variant, bias != 0, sampleCount, false));
                    _pipelines.CreateGraphics(Index(mode, variant, bias != 0, true),
                        Pipeline(vertex, pick, mode, variant, bias != 0, 1, true));
                }
            }
        }
        _initialized = true;
    }

    /// <inheritdoc />
    public void RecordColor(in NativeSceneDrawContext context)
    {
        if (context.Pass != NativeSceneDrawPass.Color)
        {
            throw new ArgumentException("Expected the complete color pass.", nameof(context));
        }
        Record(in context, false);
    }

    /// <inheritdoc />
    public void RecordInspection(in NativeSceneDrawContext context)
    {
        if (context.Pass != NativeSceneDrawPass.Inspection)
        {
            throw new ArgumentException("Expected the inspection pass.", nameof(context));
        }
        Record(in context, true);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        VerifyThread();
        _stopping = true;
        _pipelines?.Dispose();
    }

    private static RootParameter1 Table(DescriptorRangeType type, uint register) => new(
        new RootDescriptorTable1(new DescriptorRange1(type, 1, register)), ShaderVisibility.Pixel);

    private static int Index(int mode, int variant, bool bias, bool inspection) =>
        mode * Variants + (variant & 7) + (bias ? Modes * Variants : 0) + (inspection ? Modes * Variants * 2 : 0) +
        ((variant & 8) != 0 ? Modes * Variants * 4 : 0);

    private GraphicsPipelineStateDescription Pipeline(byte[] vertex, byte[] pixel, int mode, int variant,
        bool bias, uint samples, bool inspection)
    {
        var blend = BlendDescription.Opaque;
        var transparent = mode >= 2;
        blend.RenderTarget[0].BlendEnable = !inspection && transparent;
        if (transparent && !inspection)
        {
            blend.RenderTarget[0].SourceBlend = Blend.SourceAlpha;
            blend.RenderTarget[0].DestinationBlend = mode == 3 ? Blend.One : Blend.InverseSourceAlpha;
            blend.RenderTarget[0].BlendOperation = BlendOperation.Add;
            blend.RenderTarget[0].SourceBlendAlpha = Blend.SourceAlpha;
            blend.RenderTarget[0].DestinationBlendAlpha = mode == 3 ? Blend.One : Blend.InverseSourceAlpha;
            blend.RenderTarget[0].BlendOperationAlpha = BlendOperation.Add;
        }
        var wire = (variant & 4) != 0;
        return new GraphicsPipelineStateDescription
        {
            RootSignature = _pipelines!.RootSignature, VertexShader = vertex, PixelShader = pixel, BlendState = blend,
            RasterizerState = new RasterizerDescription
            {
                FillMode = wire ? FillMode.Wireframe : FillMode.Solid,
                CullMode = wire || (variant & 2) != 0 ? CullMode.None : CullMode.Back,
                // The original context culls projected CCW triangles. Shared reports reflection parity separately.
                FrontCounterClockwise = (variant & 1) != 0,
                DepthClipEnable = true, MultisampleEnable = samples > 1,
                DepthBias = bias ? -6 : 0, SlopeScaledDepthBias = bias ? -1.5f : 0
            },
            DepthStencilState = new DepthStencilDescription
            {
                DepthEnable = true, DepthWriteMask = inspection || !transparent ? DepthWriteMask.All : DepthWriteMask.Zero,
                DepthFunc = (variant & 8) != 0 ? ComparisonFunction.Less : ComparisonFunction.LessEqual, StencilEnable = false
            },
            InputLayout = new InputLayoutDescription(InputElements), PrimitiveTopologyType = PrimitiveTopologyType.Triangle,
            RenderTargetFormats = [inspection ? Format.R32G32B32A32_UInt : Format.B8G8R8A8_UNorm],
            DepthStencilFormat = Format.D24_UNorm_S8_UInt, SampleDescription = new SampleDescription(samples, 0), SampleMask = uint.MaxValue
        };
    }

    private void Record(in NativeSceneDrawContext context, bool inspection)
    {
        VerifyThread();
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (!_initialized || !ReferenceEquals(context.Pose.Document, Document))
        {
            throw new InvalidOperationException("The DDM route requires its initialized exact source document.");
        }
        if (context.ColorFormat != (inspection ? Format.R32G32B32A32_UInt : Format.B8G8R8A8_UNorm) ||
            context.DepthFormat != Format.D24_UNorm_S8_UInt || context.SampleCount != (inspection ? 1 : _samples))
        {
            throw new InvalidOperationException("The DDM route requires matching display-domain color and integer D24 targets.");
        }
        var materialIndex = context.Primitive.MaterialIndex!.Value;
        var material = Document.Materials[materialIndex];
        var state = _materials[materialIndex];
        var variant = (context.WindingClockwise ? 1 : 0) | (material.DoubleSided ? 2 : 0) | (context.Wireframe ? 4 : 0) |
            (Document.Nodes[context.Instance.NodeIndex].Presentation?.IsSky == true ? 8 : 0);
        var commands = context.Commands;
        commands.SetPipelineState(_pipelines!.GetPipeline(Index((int)state.Alpha - 1, variant, state.PolygonOffset, inspection)));
        commands.SetGraphicsRootSignature(_pipelines.RootSignature);
        var m = context.ViewProjection;
        ReadOnlySpan<float> matrix =
            [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];
        for (var index = 0; index < matrix.Length; index++)
        {
            commands.SetGraphicsRoot32BitConstant(0, BitConverter.SingleToUInt32Bits(matrix[index]), checked((uint)index));
        }
        commands.SetGraphicsRoot32BitConstant(0, checked((uint)context.InstanceIndex + 1), 16);
        commands.SetGraphicsRoot32BitConstant(0, (uint)DdmNativeMaterial.SourceInspectionFaces(context.InspectionFaces), 17);
        commands.SetGraphicsRoot32BitConstant(0, (uint)state.Alpha | (state.Detail is null ? 0u : 256u), 18);
        commands.SetGraphicsRoot32BitConstant(0, BitConverter.SingleToUInt32Bits(state.Detail is null ? 0 : state.DetailScale), 19);
        context.BindTextureAndSampler(1, 2, material.Texture, linear: true);
        context.BindTextureAndSampler(3, 4, state.Detail, linear: true);
        commands.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.BindGeometry();
        commands.DrawIndexedInstanced(checked((uint)context.Primitive.Indices.Count), 1, 0, 0, 0);
    }

    private void VerifyThread()
    {
        if (_thread is { } thread && thread != Environment.CurrentManagedThreadId)
        {
            throw new InvalidOperationException("DDM native pipelines belong to their initializing graphics thread.");
        }
    }
}
#endif
