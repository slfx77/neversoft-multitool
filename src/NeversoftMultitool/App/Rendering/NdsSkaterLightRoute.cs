// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.WinUI.Direct3D12;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Slfx77.Multitool.WinUI.Direct3D12.Shaders;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.DXGI;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Rendering;

/// <summary>Uses the active GX sample's RGB555 colors with the shared renderer's posed positions and original textures.</summary>
internal sealed class NdsSkaterLightRoute : IDirect3D12NativeSceneDrawRoute
{
    private const int Variants = 8;
    private readonly NdsSkaterSelectionClip _clip;
    private readonly int[] _offsets;
    private readonly int _colorCount;
    private readonly RetiredResourceDisposal _resources = new();
    private ShaderPipelineResources? _pipelines;
    private NativeBufferBlock? _buffer;

    public SharedDocument Document { get; }
    public IReadOnlyList<NativeScenePrimitiveDrawRoute> Primitives { get; }

    internal NdsSkaterLightRoute(SharedDocument scene, NdsSkaterSelectionClip clip)
    {
        Document = scene;
        _clip = clip;
        _offsets = new int[scene.Meshes.Count];
        var routes = new List<NativeScenePrimitiveDrawRoute>();
        for (var mesh = 0; mesh < scene.Meshes.Count; mesh++)
        {
            var primitive = scene.Meshes[mesh].Primitives.Single();
            var values = clip.Colors[mesh];
            var first = values.AsSpan(0, primitive.Vertices.Count);
            var varying = false;
            for (var offset = first.Length; offset < values.Length && !varying; offset += first.Length)
                varying = !first.SequenceEqual(values.AsSpan(offset, first.Length));
            if (!varying && !clip.UsesFragmentToon(mesh)) continue;
            var material = scene.Materials[primitive.MaterialIndex!.Value];
            if (!material.Unlit || material.AlphaMode is not (SceneAlphaMode.Opaque or SceneAlphaMode.Mask) ||
                material.BaseColor != System.Numerics.Vector4.One)
                throw new InvalidDataException("The DS player body needs an unsupported draw material.");
            routes.Add(new NativeScenePrimitiveDrawRoute(mesh, 0, []));
            _offsets[mesh] = _colorCount;
            _colorCount = checked(_colorCount + values.Length);
        }
        Primitives = routes.AsReadOnly();
    }

    public void Initialize(in Direct3D12PreparationContext context, uint sampleCount)
    {
        if (_colorCount == 0) return;
        var count = checked((_colorCount * 2 + 3) & ~3);
        _pipelines = new ShaderPipelineResources(context.Device, Variants * 2);
        _resources.Add(_pipelines, "DS skater lighting pipelines");
        var allocation = context.Device.GetResourceAllocationInfo(0, ResourceDescription.Buffer((ulong)count));
        var buffers = new NativeBufferBlocks(context.Device, HeapType.Upload, checked((long)allocation.SizeInBytes), 1);
        _resources.Add(buffers, "DS skater light samples");
        _buffer = buffers.EnsureBlock(0, count);
        foreach (var route in Primitives)
        {
            var colors = _clip.Colors[route.MeshIndex];
            Marshal.Copy(colors, 0, _buffer.MappedPointer + checked(_offsets[route.MeshIndex] * 2), colors.Length);
        }
        RootParameter1[] roots =
        [
            new(new RootConstants(0, 0, 21), ShaderVisibility.All),
            new(new RootDescriptorTable1(new DescriptorRange1(DescriptorRangeType.ShaderResourceView, 1, 0)), ShaderVisibility.Pixel),
            new(new RootDescriptorTable1(new DescriptorRange1(DescriptorRangeType.Sampler, 1, 0)), ShaderVisibility.Pixel),
            new(RootParameterType.ShaderResourceView, new RootDescriptor1(1, 0, RootDescriptorFlags.DataStatic), ShaderVisibility.Vertex)
        ];
        _pipelines.Initialize(new VersionedRootSignatureDescription(new RootSignatureDescription1(
            RootSignatureFlags.AllowInputAssemblerInputLayout, roots, [])));
        var source = new ShaderSource("nmt-ds-skater-colors.hlsl", Shader);
        var vertex = ShaderCompiler.CompileSource(source, "VSMain", "vs_5_1");
        var pixel = ShaderCompiler.CompileSource(source, "PSColor", "ps_5_1");
        var inspect = ShaderCompiler.CompileSource(source, "PSInspection", "ps_5_1");
        for (var i = 0; i < Variants; i++)
        {
            _pipelines.CreateGraphics(i, Pipeline(vertex, pixel, i, sampleCount, false));
            _pipelines.CreateGraphics(i + Variants, Pipeline(vertex, inspect, i, 1, true));
        }
    }

    private GraphicsPipelineStateDescription Pipeline(byte[] vertex, byte[] pixel, int variant, uint samples, bool inspection)
    {
        var blend = BlendDescription.Opaque;
        blend.RenderTarget[0].BlendEnable = false;
        var wireframe = (variant & 4) != 0;
        return new GraphicsPipelineStateDescription
        {
            RootSignature = _pipelines!.RootSignature, VertexShader = vertex, PixelShader = pixel, BlendState = blend,
            RasterizerState = new RasterizerDescription
            {
                FillMode = wireframe ? FillMode.Wireframe : FillMode.Solid,
                CullMode = wireframe || (variant & 2) != 0 ? CullMode.None : CullMode.Back,
                FrontCounterClockwise = (variant & 1) == 0, DepthClipEnable = true, MultisampleEnable = samples > 1,
                AntialiasedLineEnable = wireframe && samples == 1
            },
            DepthStencilState = new DepthStencilDescription
            {
                DepthEnable = true, DepthWriteMask = DepthWriteMask.All, DepthFunc = ComparisonFunction.LessEqual
            },
            InputLayout = new InputLayoutDescription([
                new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, NativeSceneVertexLayout.PositionOffset, 0),
                new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, NativeSceneVertexLayout.BaseColorTexCoordOffset, 0)
            ]),
            PrimitiveTopologyType = PrimitiveTopologyType.Triangle,
            RenderTargetFormats = [inspection ? Format.R32G32B32A32_UInt : Format.B8G8R8A8_UNorm_SRgb],
            DepthStencilFormat = Format.D32_Float, SampleDescription = new SampleDescription(samples, 0), SampleMask = uint.MaxValue
        };
    }

    public void RecordColor(in NativeSceneDrawContext context) => Record(in context, false);
    public void RecordInspection(in NativeSceneDrawContext context) => Record(in context, true);

    private void Record(in NativeSceneDrawContext context, bool inspection)
    {
        var commands = context.Commands;
        var material = Document.Materials[context.Primitive.MaterialIndex!.Value];
        var variant = (context.WindingClockwise ? 1 : 0) | (material.DoubleSided ? 2 : 0) | (context.Wireframe ? 4 : 0);
        commands.SetPipelineState(_pipelines!.GetPipeline(inspection ? variant + Variants : variant));
        commands.SetGraphicsRootSignature(_pipelines.RootSignature);
        var matrix = context.ViewProjection;
        var words = MemoryMarshal.Cast<System.Numerics.Matrix4x4, uint>(MemoryMarshal.CreateReadOnlySpan(ref matrix, 1));
        for (var i = 0; i < words.Length; i++) commands.SetGraphicsRoot32BitConstant(0, words[i], (uint)i);
        var index = checked(_offsets[context.Instance.MeshIndex] + _clip.FrameAt(context.Pose) * context.Primitive.Vertices.Count);
        commands.SetGraphicsRoot32BitConstant(0, (uint)index, 16);
        commands.SetGraphicsRoot32BitConstant(0, material.AlphaMode == SceneAlphaMode.Mask ? BitConverter.SingleToUInt32Bits(material.AlphaCutoff) : 0, 17);
        commands.SetGraphicsRoot32BitConstant(0, checked((uint)context.InstanceIndex + 1), 18);
        commands.SetGraphicsRoot32BitConstant(0, (uint)context.InspectionFaces, 19);
        commands.SetGraphicsRoot32BitConstant(0, _clip.UsesFragmentToon(context.Instance.MeshIndex) ? 1u : 0u, 20);
        commands.SetGraphicsRootShaderResourceView(3, _buffer!.Resource.GPUVirtualAddress);
        context.BindTextureAndSampler(1, 2, material.Texture);
        commands.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.BindGeometry();
        commands.DrawIndexedInstanced(checked((uint)context.Primitive.Indices.Count), 1, 0, 0, 0);
    }

    public void Dispose() => _resources.Dispose();

    private const string Shader = """
        cbuffer Constants : register(b0) {
            row_major float4x4 ViewProjection;
            uint ColorOffset; float Cutoff; uint InstanceWord; uint Faces; uint ToonRamp;
        };
        Texture2D<float4> Source : register(t0);
        SamplerState PointSampler : register(s0);
        ByteAddressBuffer LightColors : register(t1);
        struct Varyings { float4 Position : SV_Position; float3 Color : COLOR0; float2 Uv : TEXCOORD0; };
        Varyings VSMain(float3 position : POSITION, float2 uv : TEXCOORD0, uint vertex : SV_VertexID) {
            Varyings o;
            o.Position = mul(float4(position, 1), ViewProjection);
            uint index = ColorOffset + vertex;
            uint rgb = LightColors.Load((index >> 1) * 4) >> ((index & 1u) * 16);
            uint red = rgb & 31u;
            o.Color = float3(red, (rgb >> 5) & 31u, (rgb >> 10) & 31u) / 31.0f;
            // Toon lookup uses the interpolated red intensity, with the GX expansion from five to six bits.
            if (ToonRamp != 0u) o.Color.r = red * 2u + uint(red != 0u);
            o.Uv = uv;
            return o;
        }
        float4 ReadSurface(Varyings i) {
            float4 texel = Source.Sample(PointSampler, i.Uv);
            clip(texel.a - Cutoff);
            float3 light = i.Color;
            if (ToonRamp != 0u) {
                uint index = uint(i.Color.r) >> 1u;
                float shade = (index < 16u ? 8.0f : (index < 28u ? 31.0f : 16.0f)) / 31.0f;
                light = float3(shade, shade, shade);
            }
            return float4(texel.rgb * light, 1.0f);
        }
        float4 PSColor(Varyings i) : SV_Target { return ReadSurface(i); }
        uint4 PSInspection(Varyings i, uint primitive : SV_PrimitiveID, bool front : SV_IsFrontFace) : SV_Target {
            ReadSurface(i);
            if ((Faces == 1 && !front) || (Faces == 2 && front)) discard;
            return uint4(InstanceWord, primitive+1u, asuint(i.Position.z), asuint(i.Position.z));
        }
        """;
}
#endif
