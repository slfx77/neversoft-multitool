// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.Numerics;
using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.WinUI.Direct3D12;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Slfx77.Multitool.WinUI.Direct3D12.Shaders;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.DXGI;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Rendering;

/// <summary>Draws the admitted opaque Project 8 PS3 terrain with source ambient and shadow inputs.</summary>
internal sealed class P8Ps3TerrainLightRoute : IDirect3D12NativeSceneDrawRoute
{
    private const int Variants = 8;
    private const int ConstantWords = 22;
    private static readonly InputElementDescription[] InputElements =
    [
        new("POSITION", 0, Format.R32G32B32_Float, NativeSceneVertexLayout.PositionOffset, 0),
        new("COLOR", 0, Format.R32G32B32A32_Float, NativeSceneVertexLayout.ColorOffset, 0),
        new("TEXCOORD", 0, Format.R32G32_Float, NativeSceneVertexLayout.BaseColorTexCoordOffset, 0),
        new("TEXCOORD", 5, Format.R32G32_Float, 0, 1),
        new("TEXCOORD", 6, Format.R32G32_Float, 0, 2)
    ];

    private readonly Dictionary<(int Mesh, int Primitive), P8Ps3TerrainDraw> _draws;
    private ShaderPipelineResources? _pipelines;

    internal P8Ps3TerrainLightRoute(SharedDocument document, IReadOnlyList<P8Ps3TerrainDraw> draws)
    {
        Document = document;
        _draws = draws.ToDictionary(static draw => (draw.MeshIndex, draw.PrimitiveIndex));
        var routes = new NativeScenePrimitiveDrawRoute[draws.Count];
        for (var index = 0; index < routes.Length; index++)
        {
            var draw = draws[index];
            var primitive = document.Meshes[draw.MeshIndex].Primitives[draw.PrimitiveIndex];
            if (primitive.MaterialIndex is not { } material ||
                document.Materials[material] is not { AlphaMode: SceneAlphaMode.Opaque, Texture: not null })
            {
                throw new InvalidDataException("Project 8 terrain lighting requires the original opaque diffuse draw.");
            }

            routes[index] = new NativeScenePrimitiveDrawRoute(draw.MeshIndex, draw.PrimitiveIndex,
                [new(draw.AmbientAttribute, 1), new(draw.ShadowAttribute, 2)]);
        }

        Primitives = Array.AsReadOnly(routes);
    }

    public SharedDocument Document { get; }

    public IReadOnlyList<NativeScenePrimitiveDrawRoute> Primitives { get; }

    internal static NativeSceneTextureDeclarations? CreateTextures(SharedDocument document,
        IReadOnlyList<P8Ps3TerrainDraw> draws)
    {
        if (draws.Count == 0)
        {
            return null;
        }

        var entries = new List<NativeSceneTextureDeclaration>(checked(draws.Count * 2));
        foreach (var draw in draws)
        {
            entries.Add(new NativeSceneTextureDeclaration(draw.MeshIndex, draw.PrimitiveIndex, draw.Ambient, linear: true));
            if (draw.Ambient != draw.Shadow)
            {
                entries.Add(new NativeSceneTextureDeclaration(draw.MeshIndex, draw.PrimitiveIndex, draw.Shadow, linear: true));
            }
        }

        return new NativeSceneTextureDeclarations(document, document.DefaultSceneIndex, entries);
    }

    public void Initialize(in Direct3D12PreparationContext context, uint sampleCount)
    {
        var vertex = NmtShaderPack.GetBytecode("p8-ps3-terrain", "VSMain");
        var color = NmtShaderPack.GetBytecode("p8-ps3-terrain", "PSColor");
        var inspection = NmtShaderPack.GetBytecode("p8-ps3-terrain", "PSInspection");
        _pipelines = new ShaderPipelineResources(context.Device, Variants * 2);
        _pipelines.Initialize(new VersionedRootSignatureDescription(new RootSignatureDescription1(
            RootSignatureFlags.AllowInputAssemblerInputLayout,
            [
                new RootParameter1(new RootConstants(0, 0, ConstantWords), ShaderVisibility.All),
                Table(DescriptorRangeType.ShaderResourceView, 0), Table(DescriptorRangeType.Sampler, 0),
                Table(DescriptorRangeType.ShaderResourceView, 1), Table(DescriptorRangeType.Sampler, 1),
                Table(DescriptorRangeType.ShaderResourceView, 2), Table(DescriptorRangeType.Sampler, 2)
            ], [])));

        for (var variant = 0; variant < Variants; variant++)
        {
            _pipelines.CreateGraphics(variant, Pipeline(vertex, color, variant, sampleCount, inspection: false));
            _pipelines.CreateGraphics(variant + Variants, Pipeline(vertex, inspection, variant, 1, inspection: true));
        }
    }

    public void RecordColor(in NativeSceneDrawContext context) => Record(in context, inspection: false);

    public void RecordInspection(in NativeSceneDrawContext context) => Record(in context, inspection: true);

    public void Dispose() => _pipelines?.Dispose();

    private static RootParameter1 Table(DescriptorRangeType type, uint register) =>
        new(new RootDescriptorTable1(new DescriptorRange1(type, 1, register)), ShaderVisibility.Pixel);

    private GraphicsPipelineStateDescription Pipeline(ReadOnlyMemory<byte> vertex, ReadOnlyMemory<byte> pixel, int variant, uint samples, bool inspection)
    {
        var wireframe = (variant & 4) != 0;
        var blend = BlendDescription.Opaque;
        // Inspection stores integer IDs and depth bits in a nonblending target.
        blend.RenderTarget[0].BlendEnable = false;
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
                DepthFunc = ComparisonFunction.LessEqual
            },
            InputLayout = new InputLayoutDescription(InputElements),
            PrimitiveTopologyType = PrimitiveTopologyType.Triangle,
            RenderTargetFormats = [inspection ? Format.R32G32B32A32_UInt : Format.B8G8R8A8_UNorm_SRgb],
            DepthStencilFormat = Format.D32_Float,
            SampleDescription = new SampleDescription(samples, 0),
            SampleMask = uint.MaxValue
        };
    }

    private void Record(in NativeSceneDrawContext context, bool inspection)
    {
        var commands = context.Commands;
        var instance = context.Instance;
        var draw = _draws[(instance.MeshIndex, instance.PrimitiveIndex)];
        var material = Document.Materials[context.Primitive.MaterialIndex!.Value];
        var variant = (context.WindingClockwise ? 1 : 0) | (material.DoubleSided ? 2 : 0) |
                      (context.Wireframe ? 4 : 0);
        commands.SetPipelineState(_pipelines!.GetPipeline(inspection ? variant + Variants : variant));
        commands.SetGraphicsRootSignature(_pipelines.RootSignature);
        var constants = new TerrainConstants(context.ViewProjection, context.BaseColor,
            checked((uint)context.InstanceIndex + 1u), (uint)context.InspectionFaces);
        commands.SetGraphicsRoot32BitConstants(0, ref constants);

        if (!inspection)
        {
            // Diffuse follows the existing preview convention. Light maps supply raw RSX channel factors.
            context.BindTextureAndSampler(1, 2, material.Texture);
            context.BindTextureAndSampler(3, 4, draw.Ambient, linear: true);
            context.BindTextureAndSampler(5, 6, draw.Shadow, linear: true);
        }

        commands.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.BindGeometry();
        commands.DrawIndexedInstanced(checked((uint)context.Primitive.Indices.Count), 1, 0, 0, 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct TerrainConstants(Matrix4x4 ViewProjection, Vector4 BaseColor, uint Instance, uint Faces);
}
#endif
