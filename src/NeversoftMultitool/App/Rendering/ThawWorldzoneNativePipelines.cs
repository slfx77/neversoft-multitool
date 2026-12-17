// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.WinUI.Direct3D12;
using Slfx77.Multitool.WinUI.Direct3D12.Shaders;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.DXGI;
using Vortice.Mathematics;
using ShaderResourceViewDimension = Vortice.Direct3D12.ShaderResourceViewDimension;

namespace NeversoftMultitool.Rendering;

/// <summary>Owns the compute rasterizer and the opaque, one-to-one display pass.</summary>
internal sealed class ThawWorldzoneNativePipelines : IDisposable
{
    private const string RasterSource = "ThawWorldzoneRaster.hlsl";
    private const string PresentSource = "ThawWorldzonePresent.hlsl";
    private const Format TargetFormat = Format.B8G8R8A8_UNorm;
    private const uint ConstantsParameter = 0;
    private const uint BufferTableParameter = 1;
    private const int RasterSrvCount = 4;
    private const int RasterUavOffset = RasterSrvCount;
    private const int ScanoutOffset = RasterUavOffset + 1;

    private readonly RetiredResourceDisposal _resources = new();
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "The constructor registers this field with _resources before allocation; Dispose drains that retryable owner.")]
    private ShaderPipelineResources? _raster;
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "The constructor registers this field with _resources before allocation; Dispose drains that retryable owner.")]
    private ShaderPipelineResources? _present;
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "The constructor registers this field for retryable disposal after viewport retirement.")]
    private FrameViews? _views;
    private bool _initializationAttempted;
    private bool _ready;
    private bool _stopping;

    internal ThawWorldzoneNativePipelines()
    {
        _resources.Add(() => _views?.Dispose(), "WorldZone buffer views");
        _resources.Add(() => _present?.Dispose(), "WorldZone present pipeline");
        _resources.Add(() => _raster?.Dispose(), "WorldZone raster pipeline");
    }

    internal void Initialize(ID3D12Device device, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(device);
        ObjectDisposedException.ThrowIf(_stopping, this);
        token.ThrowIfCancellationRequested();
        if (_initializationAttempted)
        {
            throw new InvalidOperationException("WorldZone pipeline initialization is one-shot.");
        }

        _initializationAttempted = true;
        var source = new EmbeddedShaders();
        var compute = ShaderCompiler.Compile(source, RasterSource, "RasterizeWorldzone", "cs_5_1",
            cancellationToken: token);
        var vertex = ShaderCompiler.Compile(source, PresentSource, "WorldzonePresentVertex", "vs_5_1",
            cancellationToken: token);
        var pixel = ShaderCompiler.Compile(source, PresentSource, "WorldzonePresentPixel", "ps_5_1",
            cancellationToken: token);

        _raster = new ShaderPipelineResources(device, 1);
        _raster.Initialize(RasterSignature(), cancellationToken: token);
        _raster.CreateCompute(0, new ComputePipelineStateDescription
        {
            RootSignature = _raster.RootSignature,
            ComputeShader = compute
        }, token);

        _present = new ShaderPipelineResources(device, 1);
        _present.Initialize(PresentSignature(), cancellationToken: token);
        _present.CreateGraphics(0, new GraphicsPipelineStateDescription
        {
            RootSignature = _present.RootSignature,
            VertexShader = vertex,
            PixelShader = pixel,
            BlendState = OpaqueBlend(),
            RasterizerState = new RasterizerDescription
            {
                FillMode = FillMode.Solid,
                CullMode = CullMode.None,
                DepthClipEnable = true
            },
            DepthStencilState = DepthStencilDescription.None,
            InputLayout = new InputLayoutDescription(Array.Empty<InputElementDescription>()),
            PrimitiveTopologyType = PrimitiveTopologyType.Triangle,
            RenderTargetFormats = [TargetFormat],
            DepthStencilFormat = Format.Unknown,
            SampleDescription = new SampleDescription(1, 0),
            SampleMask = uint.MaxValue
        }, token);
        _ready = true;
    }

    /// <summary>Records source-ordered rasterization and presents the completed framebuffer.</summary>
    /// <remarks>
    ///     The caller retains the bound buffers and these pipelines until their GPU use has retired. With
    ///     <c>reducedColors</c> a 16-bit buffer is cut to five bits per channel after the GS dither, as the console draws
    ///     it; without, it keeps eight bits and is not dithered.
    /// </remarks>
    internal void Record(in Direct3D12FrameContext context, ThawWorldzoneGpuFrame frame, ID3D12Resource texture,
        ID3D12Resource triangles, ID3D12Resource draws, ID3D12Resource tiles, ID3D12Resource pixels, bool reducedColors)
    {
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (!_ready)
        {
            throw new InvalidOperationException("The WorldZone pipelines have not been initialized.");
        }

        var width = checked((uint)frame.Width);
        var height = checked((uint)frame.Height);
        if (context.ColorFormat != TargetFormat || context.PixelWidth != width || context.PixelHeight != height)
        {
            throw new InvalidOperationException("WorldZone display requires a same-size BGRA8 UNorm render target.");
        }

        var commands = context.CommandList;
        var target = context.ColorTarget;
        var rasterRoot = _raster!.RootSignature;
        var raster = _raster.GetPipeline(0);
        var presentRoot = _present!.RootSignature;
        var present = _present.GetPipeline(0);
        var columns = checked((uint)frame.Bins.Columns);
        var rows = checked((uint)frame.Bins.Rows);
        var skyTriangles = checked((uint)frame.SkyTriangles);
        _views ??= FrameViews.Create(context.Device, context.FrameSlotCount);
        var (rasterTable, scanoutTable) = _views.Write(in context, frame, texture, triangles, draws, tiles, pixels);

        commands.ResourceBarrierTransition(pixels, ResourceStates.PixelShaderResource, ResourceStates.UnorderedAccess);
        commands.SetDescriptorHeaps(_views.Heap);
        commands.SetComputeRootSignature(rasterRoot);
        commands.SetPipelineState(raster);
        commands.SetComputeRoot32BitConstant(ConstantsParameter, width, 0);
        commands.SetComputeRoot32BitConstant(ConstantsParameter, height, 1);
        commands.SetComputeRoot32BitConstant(ConstantsParameter, columns, 2);
        commands.SetComputeRoot32BitConstant(ConstantsParameter, skyTriangles, 3);
        commands.SetComputeRoot32BitConstant(ConstantsParameter, 0, 4);
        commands.SetComputeRoot32BitConstant(ConstantsParameter, 0, 5);
        commands.SetComputeRoot32BitConstant(ConstantsParameter, reducedColors ? 1u : 0u, 6);
        commands.SetComputeRootDescriptorTable(BufferTableParameter, rasterTable);
        commands.Dispatch(columns, rows, 1);
        commands.ResourceBarrierTransition(pixels, ResourceStates.UnorderedAccess, ResourceStates.PixelShaderResource);

        commands.SetGraphicsRootSignature(presentRoot);
        commands.SetPipelineState(present);
        commands.SetGraphicsRoot32BitConstant(ConstantsParameter, width, 0);
        commands.SetGraphicsRoot32BitConstant(ConstantsParameter, height, 1);
        commands.SetGraphicsRootDescriptorTable(BufferTableParameter, scanoutTable);
        commands.OMSetRenderTargets(target);
        commands.RSSetViewport(new Viewport(0, 0, width, height, 0, 1));
        commands.RSSetScissorRect(frame.Width, frame.Height);
        commands.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        commands.DrawInstanced(3, 1, 0, 0);
    }

    public void Dispose()
    {
        _stopping = true;
        _resources.Dispose();
        _views = null;
        _raster = null;
        _present = null;
    }

    private static DescriptorRange1 BufferRange(DescriptorRangeType type, uint count, uint offset,
        DescriptorRangeFlags access) =>
        new(type, count, 0, 0, offset, access | DescriptorRangeFlags.DescriptorsStaticKeepingBufferBoundsChecks);

    private static VersionedRootSignatureDescription RasterSignature() => new(
        new RootSignatureDescription1(RootSignatureFlags.None,
        [
            new RootParameter1(new RootConstants(0, 0, 7), ShaderVisibility.All),
            new RootParameter1(new RootDescriptorTable1(
                BufferRange(DescriptorRangeType.ShaderResourceView, RasterSrvCount, 0,
                    DescriptorRangeFlags.DataStaticWhileSetAtExecute),
                BufferRange(DescriptorRangeType.UnorderedAccessView, 1, RasterUavOffset,
                    DescriptorRangeFlags.DataVolatile)), ShaderVisibility.All)
        ], []));

    private static VersionedRootSignatureDescription PresentSignature() => new(
        new RootSignatureDescription1(RootSignatureFlags.None,
        [
            new RootParameter1(new RootConstants(0, 0, 2), ShaderVisibility.Pixel),
            new RootParameter1(new RootDescriptorTable1(
                BufferRange(DescriptorRangeType.ShaderResourceView, 1, 0,
                    DescriptorRangeFlags.DataStaticWhileSetAtExecute)), ShaderVisibility.Pixel)
        ], []));

    private static BlendDescription OpaqueBlend()
    {
        var blend = new BlendDescription();
        blend.RenderTarget[0] = new RenderTargetBlendDescription
        {
            BlendEnable = false,
            SourceBlend = Blend.One,
            DestinationBlend = Blend.Zero,
            BlendOperation = BlendOperation.Add,
            SourceBlendAlpha = Blend.One,
            DestinationBlendAlpha = Blend.Zero,
            BlendOperationAlpha = BlendOperation.Add,
            RenderTargetWriteMask = ColorWriteEnable.All
        };
        return blend;
    }

    /// <summary>Writes sized raw views only into the slot reserved by Shared for the current recording.</summary>
    private sealed class FrameViews(ID3D12Device device, int slotCount) : IDisposable
    {
        private const int ViewsPerSlot = ScanoutOffset + 1;
        private const int BytesPerPixel = 4 * sizeof(uint);
        private const uint DefaultComponentMapping = 5768;
        private readonly ShaderDescriptorHeap _heap = new(device,
            DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView, checked(slotCount * ViewsPerSlot));
        private ShaderDescriptorRange? _range;

        internal ID3D12DescriptorHeap Heap => _heap.Heap;

        internal static FrameViews Create(ID3D12Device device, int slotCount)
        {
            var owner = new FrameViews(device, slotCount);
            try
            {
                owner._heap.Initialize();
                owner._range = owner._heap.Allocate(owner._heap.Capacity);
                return owner;
            }
            catch
            {
                owner.Dispose();
                throw;
            }
        }

        internal (GpuDescriptorHandle Raster, GpuDescriptorHandle Scanout) Write(in Direct3D12FrameContext context,
            ThawWorldzoneGpuFrame frame, ID3D12Resource texture, ID3D12Resource triangles,
            ID3D12Resource draws, ID3D12Resource tiles, ID3D12Resource pixels)
        {
            var slot = context.FrameSlotIndex;
            if (!ReferenceEquals(device, context.Device) || context.FrameSlotCount != slotCount || (uint)slot >= (uint)slotCount)
            {
                throw new InvalidOperationException("The WorldZone descriptor slot belongs to a different recording domain.");
            }

            var range = _range!;
            var start = slot * ViewsPerSlot;
            var pixelBytes = (ulong)frame.Width * (ulong)frame.Height * BytesPerPixel;
            WriteReadView(texture, texture.Description.Width, range.Cpu(start));
            WriteReadView(triangles, (ulong)frame.Triangles.Length * (uint)Unsafe.SizeOf<ThawWorldzoneGpuTriangle>(),
                range.Cpu(start + 1));
            WriteReadView(draws, (ulong)frame.Draws.Length * (uint)Unsafe.SizeOf<ThawWorldzoneGpuDraw>(),
                range.Cpu(start + 2));
            WriteReadView(tiles, (ulong)frame.Bins.Words.Length * sizeof(uint), range.Cpu(start + 3));
            device.CreateUnorderedAccessView(pixels, null, new UnorderedAccessViewDescription
            {
                Format = Format.R32_Typeless,
                ViewDimension = UnorderedAccessViewDimension.Buffer,
                Buffer = new BufferUnorderedAccessView
                {
                    NumElements = WordCount(pixels, pixelBytes), Flags = BufferUnorderedAccessViewFlags.Raw
                }
            }, range.Cpu(start + RasterUavOffset));
            WriteReadView(pixels, pixelBytes, range.Cpu(start + ScanoutOffset));
            return (range.Gpu(start), range.Gpu(start + ScanoutOffset));
        }

        private void WriteReadView(ID3D12Resource buffer, ulong liveBytes, CpuDescriptorHandle at)
        {
            device.CreateShaderResourceView(buffer, new ShaderResourceViewDescription
            {
                Format = Format.R32_Typeless,
                ViewDimension = ShaderResourceViewDimension.Buffer,
                Shader4ComponentMapping = DefaultComponentMapping,
                Buffer = new BufferShaderResourceView
                {
                    NumElements = WordCount(buffer, liveBytes), Flags = BufferShaderResourceViewFlags.Raw
                }
            }, at);
        }

        private static uint WordCount(ID3D12Resource buffer, ulong liveBytes)
        {
            var bytes = Math.Max(liveBytes, sizeof(uint));
            if (bytes > buffer.Description.Width || bytes % sizeof(uint) != 0)
            {
                throw new InvalidDataException("The WorldZone buffer view exceeds its storage or contains a partial word.");
            }
            return checked((uint)(bytes / sizeof(uint)));
        }

        public void Dispose()
        {
            _range?.Dispose();
            _heap.Dispose();
        }
    }

    private sealed class EmbeddedShaders : IShaderSourceProvider
    {
        public ShaderSource Load(string name, string? includingSource)
        {
            if (name is not (RasterSource or PresentSource or "ThawWorldzoneCoverage.hlsl" or
                "ThawWorldzoneFragment.hlsl" or "ThawWorldzoneFramebuffer.hlsl" or "ThawWorldzoneTexture.hlsl"))
            {
                throw new FileNotFoundException("Unexpected WorldZone shader source.", name);
            }

            var resource = "NeversoftMultitool.Rendering." + name;
            using var stream = typeof(ThawWorldzoneNativePipelines).Assembly.GetManifestResourceStream(resource)
                               ?? throw new FileNotFoundException("Missing embedded WorldZone shader source.", resource);
            using var reader = new StreamReader(stream);
            return new ShaderSource(name, reader.ReadToEnd());
        }
    }
}
#endif
