// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Media.Models;
using Slfx77.Multitool.WinUI.Direct3D12;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Slfx77.Multitool.WinUI.Direct3D12.Shaders;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.DXGI;
using ModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Rendering;

/// <summary>Draws admitted PS2 skin slot-zero materials with original byte color and cutout arithmetic.</summary>
/// <remarks>Shared owns posed geometry, images, submission and retirement. Viewer lighting is explicit and does not
/// reproduce an unavailable original world light packet. Integer texture filtering and material arithmetic do not
/// establish original GS raster, interpolation, depth or VU skinning parity.</remarks>
internal sealed class DffPs2SkinSceneRoute : IDirect3D12NativeSceneDrawRoute
{
    private const int Variants = 8;
    private const int Words = 36;
    internal const string ShaderText = """
        cbuffer SkinConstants : register(b0)
        {
            row_major float4x4 ViewProjection;
            float4 MaterialFactor;
            float4 LightDirection;
            float4 Ambient;
            uint InstanceWord;
            uint InspectionFaces;
            uint LinearFilter;
            uint HasTexture;
            uint RepeatU;
            uint RepeatV;
            uint BlendFactor;
            uint Padding1;
        };
        Texture2D<float4> SourceTexture : register(t0);
        struct VertexInput
        {
            float3 Position : POSITION0;
            float3 Normal : NORMAL0;
            float4 Color : COLOR0;
            float2 UV : TEXCOORD0;
        };
        struct PixelInput
        {
            float4 Position : SV_Position;
            noperspective float4 Color : COLOR0;
            float2 UV : TEXCOORD0;
        };
        PixelInput VSMain(VertexInput input)
        {
            PixelInput output;
            output.Position = mul(float4(input.Position, 1), ViewProjection);
            float diffuse = max(0, dot(normalize(input.Normal), LightDirection.xyz)) * LightDirection.w;
            // Prelit vertices start with authored RGB. Lighting here belongs to the viewer.
            precise float3 lit = min(255, max(0, (input.Color.rgb + Ambient.rgb + diffuse) * 255));
            precise float4 packet = float4(lit, input.Color.a * 255) * MaterialFactor;
            output.Color = trunc(packet);
            output.UV = input.UV;
            return output;
        }
        int Address(int value, int extent, uint repeat)
        {
            int address;
            if (repeat == 0)
            {
                address = clamp(value, 0, extent - 1);
            }
            else
            {
                // Reduced UVs and the linear half-texel offset bound every input to [-1, extent].
                address = value < 0 ? extent - 1 : (value >= extent ? 0 : value);
            }
            return address;
        }
        uint4 ReadTexel(int2 position, int2 extent)
        {
            int2 address = int2(Address(position.x, extent.x, RepeatU), Address(position.y, extent.y, RepeatV));
            return (uint4)round(SourceTexture.Load(int3(address, 0)) * 255);
        }
        uint4 FilterTexture(float2 uv)
        {
            uint width, height;
            SourceTexture.GetDimensions(width, height);
            int2 extent = int2(width, height);
            // Reduce before integer conversion; repeat and edge clamp need no unbounded integer coordinates.
            float2 coordinate = float2(RepeatU != 0 ? frac(uv.x) : saturate(uv.x),
                                       RepeatV != 0 ? frac(uv.y) : saturate(uv.y)) * float2(extent);
            uint4 filtered;
            if (LinearFilter == 0)
            {
                filtered = ReadTexel((int2)floor(coordinate), extent);
            }
            else
            {
                coordinate -= 0.5;
                int2 lower = (int2)floor(coordinate);
                uint2 fraction = (uint2)floor(frac(coordinate) * 16);
                // GS linear filtering keeps four fractional bits and truncates each separable interpolation.
                uint4 upper = (ReadTexel(lower, extent) * (16 - fraction.x) +
                               ReadTexel(lower + int2(1, 0), extent) * fraction.x) >> 4;
                uint4 lowerRow = (ReadTexel(lower + int2(0, 1), extent) * (16 - fraction.x) +
                                  ReadTexel(lower + int2(1, 1), extent) * fraction.x) >> 4;
                filtered = (upper * (16 - fraction.y) + lowerRow * fraction.y) >> 4;
            }
            return filtered;
        }
        float4 Surface(PixelInput input)
        {
            precise float4 value = input.Color;
            if (HasTexture != 0) value = value * float4(FilterTexture(input.UV)) / 128;
            value = min(255, max(0, trunc(value)));
            // The original TEST is GREATER with AREF zero and KEEP on failure, including inspection depth.
            if (value.a <= 0) discard;
            return value;
        }
        float4 PSColor(PixelInput input) : SV_Target { return float4(Surface(input).rgb / 255, 1); }
        float4 PSDecal(PixelInput input) : SV_Target
        {
            float4 value = Surface(input);
            // 0x44 uses filtered As. 0x64 uses FIX after testing the fragment's actual alpha.
            float alpha = BlendFactor <= 128 ? (float)BlendFactor : value.a;
            return float4(value.rgb / 255, alpha / 128);
        }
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
        new("NORMAL", 0, Format.R32G32B32_Float, NativeSceneVertexLayout.NormalOffset, 0),
        new("COLOR", 0, Format.R32G32B32A32_Float, NativeSceneVertexLayout.ColorOffset, 0),
        new("TEXCOORD", 0, Format.R32G32_Float, NativeSceneVertexLayout.BaseColorTexCoordOffset, 0)
    ];
    private readonly MaterialState[] _materials;
    private ShaderPipelineResources? _pipelines;
    private int? _thread;
    private uint _samples;
    private bool _attempted;
    private bool _initialized;
    private bool _stopping;

    /// <summary>Snapshots an intrinsically admitted immutable scene without acquiring graphics resources.</summary>
    internal DffPs2SkinSceneRoute(ModelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!DffPs2SkinSceneAdapter.UsesNativeRoute(document))
        {
            throw new InvalidDataException("The PS2 skin route requires its exact admitted source scene.");
        }
        Document = document;
        _materials = document.Materials.Select(material => ReadMaterial(document, material)).ToArray();
        var declarations = new List<NativeScenePrimitiveDrawRoute>();
        for (var mesh = 0; mesh < document.Meshes.Count; mesh++)
        {
            for (var primitive = 0; primitive < document.Meshes[mesh].Primitives.Count; primitive++)
            {
                if (document.Meshes[mesh].Primitives[primitive].MaterialIndex is not { } index ||
                    (uint)index >= (uint)_materials.Length)
                {
                    throw new InvalidDataException("An admitted PS2 skin primitive has no exact material.");
                }
                declarations.Add(new NativeScenePrimitiveDrawRoute(mesh, primitive, [], NativeSceneNormalPolicy.Source));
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
            throw new InvalidOperationException("The PS2 skin route initializes once.");
        }
        ArgumentOutOfRangeException.ThrowIfZero(sampleCount);
        _attempted = true;
        _thread = Environment.CurrentManagedThreadId;
        _samples = sampleCount;
        // Retain the owner before any fallible native creation so the host can retry failed cleanup.
        var hasDecals = _materials.Any(static material => material.Blended);
        _pipelines = new ShaderPipelineResources(context.Device, Variants * (hasDecals ? 3 : 2));
        _pipelines.Initialize(new VersionedRootSignatureDescription(new RootSignatureDescription1(
            RootSignatureFlags.AllowInputAssemblerInputLayout,
            [
                new RootParameter1(new RootConstants(0, 0, Words), ShaderVisibility.All),
                Table(DescriptorRangeType.ShaderResourceView), Table(DescriptorRangeType.Sampler)
            ], [])));
        var source = new ShaderSource("nmt-dff-ps2-skin.hlsl", ShaderText);
        var vertex = ShaderCompiler.CompileSource(source, "VSMain", "vs_5_1");
        var color = ShaderCompiler.CompileSource(source, "PSColor", "ps_5_1");
        var inspection = ShaderCompiler.CompileSource(source, "PSInspection", "ps_5_1");
        var decal = hasDecals ? ShaderCompiler.CompileSource(source, "PSDecal", "ps_5_1") : null;
        for (var variant = 0; variant < Variants; variant++)
        {
            _pipelines.CreateGraphics(variant, Pipeline(vertex, color, variant, sampleCount, false));
            _pipelines.CreateGraphics(variant + Variants, Pipeline(vertex, inspection, variant, 1, true));
            if (decal is not null)
                _pipelines.CreateGraphics(variant + Variants * 2, Pipeline(vertex, decal, variant, sampleCount, false, true));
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

    private static RootParameter1 Table(DescriptorRangeType type) => new(
        new RootDescriptorTable1(new DescriptorRange1(type, 1, 0)), ShaderVisibility.Pixel);

    private static MaterialState ReadMaterial(ModelDocument document, SceneMaterial material)
    {
        if (!material.Unlit || material.AlphaMode != SceneAlphaMode.Opaque || material.Texture?.Transform is not null ||
            material.Texture?.EffectiveTextureCoordinateSet is > 0)
        {
            throw new InvalidDataException("The PS2 skin route requires its original slot-zero material domain.");
        }
        var sampler = material.Texture is { } texture ? document.Samplers[texture.SamplerIndex] :
            new SceneSampler(SceneTextureWrap.ClampToEdge, SceneTextureWrap.ClampToEdge,
                SceneTextureFilter.Nearest, SceneTextureFilter.Nearest);
        if (sampler.MinFilter is not (SceneTextureFilter.Nearest or SceneTextureFilter.Linear) ||
            sampler.MagFilter != sampler.MinFilter || sampler.Anisotropy is not null ||
            sampler.WrapU is not (SceneTextureWrap.Repeat or SceneTextureWrap.ClampToEdge) ||
            sampler.WrapV is not (SceneTextureWrap.Repeat or SceneTextureWrap.ClampToEdge))
        {
            throw new InvalidDataException("The PS2 skin route requires original level-zero nearest/linear repeat/clamp sampling.");
        }
        var color = material.BaseColor;
        var rgbScale = BitConverter.UInt32BitsToSingle(0x3B808081);
        var alphaScale = BitConverter.UInt32BitsToSingle(0x3B011B50);
        // Reconstruct the original material bytes before applying the retained VU packet constants.
        var factor = new Vector4(MathF.Round(color.X * 255) * rgbScale, MathF.Round(color.Y * 255) * rgbScale,
            MathF.Round(color.Z * 255) * rgbScale, MathF.Round(color.W * 255) * alphaScale);
        var blendFactor = DffPs2SkinBlend.FragmentAlpha;
        var blended = material.ExtrasJson is not null;
        if (material.ExtrasJson is { } extras && (!DffPs2SkinBlend.TryReadFactor(extras, out blendFactor) || material.Texture is null))
            throw new InvalidDataException("Unrecognized PS2 skin material declaration.");
        return new MaterialState(factor, material.Texture is not null, sampler, blended, blendFactor);
    }

    private GraphicsPipelineStateDescription Pipeline(byte[] vertex, byte[] pixel, int variant, uint samples,
        bool inspection, bool decal = false)
    {
        var wireframe = (variant & 4) != 0;
        var blend = BlendDescription.Opaque;
        blend.RenderTarget[0].BlendEnable = decal;
        if (decal)
        {
            // The display-domain target preserves the authored equation and opaque capture alpha.
            // DX12 UNorm blending can round differently from the GS integer right shift at filtered edges.
            blend.RenderTarget[0].SourceBlend = Blend.SourceAlpha;
            blend.RenderTarget[0].DestinationBlend = Blend.InverseSourceAlpha;
            blend.RenderTarget[0].BlendOperation = BlendOperation.Add;
            blend.RenderTarget[0].SourceBlendAlpha = Blend.Zero;
            blend.RenderTarget[0].DestinationBlendAlpha = Blend.One;
            blend.RenderTarget[0].BlendOperationAlpha = BlendOperation.Add;
        }
        return new GraphicsPipelineStateDescription
        {
            RootSignature = _pipelines!.RootSignature,
            VertexShader = vertex,
            PixelShader = pixel,
            BlendState = blend,
            RasterizerState = new RasterizerDescription
            {
                FillMode = wireframe ? FillMode.Wireframe : FillMode.Solid,
                CullMode = wireframe || (variant & 2) != 0 ? CullMode.None : CullMode.Back,
                FrontCounterClockwise = (variant & 1) == 0,
                DepthClipEnable = true,
                MultisampleEnable = samples > 1,
                AntialiasedLineEnable = wireframe && samples == 1
            },
            DepthStencilState = new DepthStencilDescription
            {
                DepthEnable = true,
                DepthWriteMask = DepthWriteMask.All,
                DepthFunc = ComparisonFunction.LessEqual,
                StencilEnable = false
            },
            InputLayout = new InputLayoutDescription(InputElements),
            PrimitiveTopologyType = PrimitiveTopologyType.Triangle,
            RenderTargetFormats = [inspection ? Format.R32G32B32A32_UInt : Format.B8G8R8A8_UNorm],
            DepthStencilFormat = Format.D32_Float,
            SampleDescription = new SampleDescription(samples, 0),
            SampleMask = uint.MaxValue
        };
    }

    private void Record(in NativeSceneDrawContext context, bool inspection)
    {
        VerifyThread();
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (!_initialized || !ReferenceEquals(context.Pose.Document, Document))
        {
            throw new InvalidOperationException("The PS2 skin route requires its initialized exact source document.");
        }
        if (context.ColorDomain != NativeSceneColorDomain.DisplaySrgbOpaque ||
            context.ColorFormat != (inspection ? Format.R32G32B32A32_UInt : Format.B8G8R8A8_UNorm) ||
            context.DepthFormat != Format.D32_Float || context.SampleCount != (inspection ? 1 : _samples))
        {
            throw new InvalidOperationException("The PS2 skin route requires matching opaque display-domain and D32 targets.");
        }
        if (context.NormalStatus != SceneNormalStatus.Defined)
        {
            throw new NotSupportedException($"PS2 skin viewer lighting requires defined posed source normals: {context.NormalStatus}.");
        }
        var materialIndex = context.Primitive.MaterialIndex!.Value;
        var material = Document.Materials[materialIndex];
        var state = _materials[materialIndex];
        var variant = (context.WindingClockwise ? 1 : 0) | (material.DoubleSided ? 2 : 0) | (context.Wireframe ? 4 : 0);
        var commands = context.Commands;
        var group = inspection ? 1 : state.Blended ? 2 : 0;
        commands.SetPipelineState(_pipelines!.GetPipeline(variant + group * Variants));
        commands.SetGraphicsRootSignature(_pipelines.RootSignature);
        var m = context.ViewProjection;
        var factor = state.Factor;
        var light = context.LightDirection;
        var ambient = context.Ambient;
        ReadOnlySpan<float> constants =
        [
            m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44,
            factor.X, factor.Y, factor.Z, factor.W, light.X, light.Y, light.Z, light.W,
            ambient.X, ambient.Y, ambient.Z, ambient.W
        ];
        for (var index = 0; index < constants.Length; index++)
        {
            commands.SetGraphicsRoot32BitConstant(0, BitConverter.SingleToUInt32Bits(constants[index]), checked((uint)index));
        }
        commands.SetGraphicsRoot32BitConstant(0, checked((uint)context.InstanceIndex + 1), 28);
        commands.SetGraphicsRoot32BitConstant(0, (uint)context.InspectionFaces, 29);
        commands.SetGraphicsRoot32BitConstant(0, state.Sampler.MinFilter == SceneTextureFilter.Linear ? 1u : 0u, 30);
        commands.SetGraphicsRoot32BitConstant(0, state.HasTexture ? 1u : 0u, 31);
        commands.SetGraphicsRoot32BitConstant(0, state.Sampler.WrapU == SceneTextureWrap.Repeat ? 1u : 0u, 32);
        commands.SetGraphicsRoot32BitConstant(0, state.Sampler.WrapV == SceneTextureWrap.Repeat ? 1u : 0u, 33);
        commands.SetGraphicsRoot32BitConstant(0, state.BlendFactor, 34);
        commands.SetGraphicsRoot32BitConstant(0, 0, 35);
        // This view keeps decoded straight RGBA bytes, disables sRGB conversion and exposes only source level zero.
        context.BindBaseColorLevelZeroAndSampler(1, 2);
        commands.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.BindGeometry();
        commands.DrawIndexedInstanced(checked((uint)context.Primitive.Indices.Count), 1, 0, 0, 0);
    }

    private void VerifyThread()
    {
        if (_thread is { } thread && thread != Environment.CurrentManagedThreadId)
        {
            throw new InvalidOperationException("PS2 skin pipelines belong to their initializing graphics thread.");
        }
    }

    private readonly record struct MaterialState(Vector4 Factor, bool HasTexture, SceneSampler Sampler, bool Blended, uint BlendFactor);
}
#endif
