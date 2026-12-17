// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.Runtime.InteropServices;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.WinUI.Direct3D12;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Slfx77.Multitool.WinUI.Direct3D12.Shaders;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.DXGI;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Rendering;
using ModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Rendering;

/// <summary>Draws separately admitted static v6 surfaces or v3/v4 packets with matching color and picking cutout coverage.</summary>
/// <remarks>Shared owns geometry, poses, source lifetime, targets, inspection and submission. This adapter owns only
/// its shader pipelines. V6 color interpolation stays perspective-correct; v3 uses its original compatibility packet
/// arithmetic and screen-space packet interpolation. V4 uses screen-space interpolation for packet RGB and UV.
/// Original engine raster parity remains unverified.
/// The v6 profile additionally evaluates explicitly retained opaque color pulses on the existing surface clock.
/// A packet scene with semi-transparent groups draws into a display-space target with the four PS1 blend equations.
/// A v3 or v4 sprite primitive is the one exception to unchanged posed positions: its corners are expanded in the
/// vertex stage each frame, as the PS1 block path expands them, and the head-on bake in its positions is not drawn.
/// Shared's bounds, draw order, selection geometry and collision still read that bake; see
/// <see cref="PsxSpriteCornerDraw" />. A v3 sprite primitive keeps the v3 profile's perspective-correct UVs.
/// An animated packet scene's pulsed and wibbled primitives take their packet colour and texture coordinate from a
/// per-frame stream the CPU evaluates as the build's routines do (<see cref="PsxPacketSurfaceStreams" />).
/// A packet level's sky nodes draw through twins of the same pipelines that do not clip at the far plane, as the
/// engine has no far test for backgrounds, centred on the camera by Shared (<see cref="PsxSceneSky" />); without an
/// ordering they also draw without depth, first. With a level's ordering (<see cref="PsxOrderingDraw" />) every face
/// writes its ordering-table key as its depth and a strict test paints faces in the console's order, the sky included.
/// These static profiles do not implement dynamic lighting, skins or geometry animation.</remarks>
internal sealed class PsxV6StaticSceneRoute : IDirect3D12NativeSceneDrawRoute
{
    private const int VariantCount = 8;
    // Winding and sidedness; a wireframe view draws blended groups through the solid pipelines.
    private const int BlendVariantCount = 4;
    private const int BlendRateCount = 4;
    private const int ConstantWordCount = 20;
    private const uint SolidTexelsOnly = 4, MarkedTexelsOnly = 8, QuarterFront = 16, HalfAlpha = 32;
    // The original hardware's limits, read by the v3/v4 shader (warping by v4 alone) and ignored by v6.
    private const uint WarpedTexels = 64, ReducedColors = 128;

    private static readonly InputElementDescription[] InputElements =
    [
        new("POSITION", 0, Format.R32G32B32_Float, NativeSceneVertexLayout.PositionOffset, 0),
        new("COLOR", 0, Format.R32G32B32A32_Float, NativeSceneVertexLayout.ColorOffset, 0),
        new("TEXCOORD", 0, Format.R32G32_Float, NativeSceneVertexLayout.BaseColorTexCoordOffset, 0)
    ];
    private static readonly InputElementDescription[] PacketInputElements =
    [
        new("POSITION", 0, Format.R32G32B32_Float, NativeSceneVertexLayout.PositionOffset, 0),
        new("TEXCOORD", 0, Format.R32G32_Float, NativeSceneVertexLayout.BaseColorTexCoordOffset, 0),
        new("COLOR", 1, Format.R32G32B32A32_Float, 0, 1),
        new("TEXCOORD", 1, Format.R32G32B32_Float, 0, 2)
    ];
    private static readonly InputElementDescription[] PulseInputElements =
    [
        .. InputElements,
        new("COLOR", 2, Format.R8_UInt, 0, 1)
    ];
    private static readonly InputElementDescription[] SpritePacketInputElements =
    [
        .. PacketInputElements,
        .. PsxSpriteCornerDraw.CornerInputElements
    ];
    private readonly ushort _revision;
    private readonly bool _inspectionFill;
    // The sprite primitives of a v3 or v4 scene and their expansion scales; null when the scene has none.
    private readonly PsxSpriteCornerDraw? _sprites;
    // The pulsed and wibbled primitives of an animated packet scene; null when nothing moves.
    private readonly PsxPacketSurfaceStreams? _surfaces;
    private readonly byte[]? _pulseBytes;
    // Each material's PS1 blend equation or minus one; null when the scene has no semi-transparent group.
    private readonly int[]? _blendRates;
    // A packet level's sky nodes, drawn without depth before the world (PsxSceneSky); every family is then doubled.
    private readonly bool[] _skyNodes;
    private readonly bool _hasSky;
    // A level's ordering-table records, or null when depth decides what covers what.
    private readonly PsxOrderingDraw? _ordering;
    private readonly RetiredResourceDisposal _resources = new();
    private NativeBufferBlocks? _pulseBuffers;
    private NativeBufferBlocks? _surfaceBlocks;
    private NativeBufferBlock? _pulseBuffer;
    private ShaderPipelineResources? _pipelines;
    private int? _threadId;
    private uint _sampleCount;
    private uint _spriteConstantWord;
    private uint _orderConstantWord;
    private uint _orderRoot;
    private bool _initializationAttempted;
    private bool _initialized;
    private bool _stopping;
    // The surface flags of OriginalHardware, written by the UI thread and read at each draw.
    private volatile uint _originalHardwareFlags = FlagsOf(OriginalHardwareLook.Default);

    /// <summary>Validates the exact immutable admitted scene without acquiring source or graphics ownership.</summary>
    /// <param name="document">The owned snapshot returned by the static v6 adapter.</param>
    /// <param name="revision">Selects the original source revision and its raster and stream contracts.</param>
    /// <param name="inspectionFill">Applies a camera-facing fill to the displayed v4 color only.</param>
    /// <param name="ordering">A packet level's ordering-table records, or null to let depth decide.</param>
    /// <exception cref="InvalidDataException">Geometry is malformed or a retained domain exceeds this shader's admission.</exception>
    internal PsxV6StaticSceneRoute(ModelDocument document, ushort revision, bool inspectionFill = false,
        PsxSceneOrdering? ordering = null)
    {
        switch (revision)
        {
            case 3: PsxV6StaticSceneAdapter.ValidateV3Scene(document); break;
            case 4: PsxV6StaticSceneAdapter.ValidateV4Scene(document); break;
            case 6: PsxV6StaticSceneAdapter.ValidateScene(document); break;
            default: throw new ArgumentOutOfRangeException(nameof(revision));
        }
        if (inspectionFill && revision != 4)
            throw new ArgumentException("Inspection fill requires a PSX v4 packet scene.", nameof(inspectionFill));
        if (ordering is not null && revision == 6)
        {
            throw new ArgumentException("Ordering-table records require a PS1 packet scene.", nameof(ordering));
        }
        _ordering = ordering is null ? null : new PsxOrderingDraw(document, ordering);
        _revision = revision;
        _inspectionFill = inspectionFill;
        Document = document;
        _blendRates = revision == 6 ? null : PsxPacketBlend.ReadRates(document);
        _pulseBytes = PsxNativeColourPulse.ReadScene(document)?.CreateBuffer();
        _sprites = PsxSpriteCornerStreams.IsEstablishedRevision(revision) ? PsxSpriteCornerDraw.TryCreate(document) : null;
        _surfaces = revision == 6 ? null : PsxPacketSurfaceStreams.TryCreate(document);
        _skyNodes = revision == 6 ? new bool[document.Nodes.Count] : PsxSceneSky.SkyNodes(document);
        _hasSky = Array.IndexOf(_skyNodes, true) >= 0;
        var declarations = new List<NativeScenePrimitiveDrawRoute>();
        for (var mesh = 0; mesh < document.Meshes.Count; mesh++)
        {
            for (var primitive = 0; primitive < document.Meshes[mesh].Primitives.Count; primitive++)
            {
                declarations.Add(new NativeScenePrimitiveDrawRoute(mesh, primitive,
                    _sprites is not null && _sprites.Draws(mesh, primitive)
                    ? [new NativeSceneVertexAttributeBinding(0, 1), new NativeSceneVertexAttributeBinding(1, 2),
                        new NativeSceneVertexAttributeBinding(PsxSpriteCornerStreams.AnchorAttribute, PsxSpriteCornerDraw.AnchorSlot),
                        new NativeSceneVertexAttributeBinding(PsxSpriteCornerStreams.MateAttribute, PsxSpriteCornerDraw.MateSlot)]
                    : revision != 6
                    ? [new NativeSceneVertexAttributeBinding(0, 1), new NativeSceneVertexAttributeBinding(1, 2)]
                    : _pulseBytes is not null ? [new NativeSceneVertexAttributeBinding(1, 1)] : []));
            }
        }
        Primitives = declarations.AsReadOnly();
    }

    /// <summary>Gets the exact source snapshot retained by the preparation owner.</summary>
    public ModelDocument Document { get; }
    /// <summary>Gets stable source ordinals without changing vertex or original triangle identities.</summary>
    public IReadOnlyList<NativeScenePrimitiveDrawRoute> Primitives { get; }
    /// <summary>Gets successful native cleanup completion, independently of retirement having started.</summary>
    internal bool IsDisposed { get; private set; }
    /// <summary>
    ///     Gets why the most recently recorded sprite primitive was left out of the picture, or null when it was
    ///     drawn or the scene has none. An orthographic view always leaves sprite primitives out.
    /// </summary>
    internal string? SpriteOmission => _sprites?.Omission;
    /// <summary>
    ///     Gets or sets the original hardware's limits this route copies. Each draw reads them, so a change shows in the
    ///     next frame without preparing the scene again.
    /// </summary>
    internal OriginalHardwareLook OriginalHardware
    {
        get
        {
            var flags = _originalHardwareFlags;
            return new OriginalHardwareLook((flags & WarpedTexels) != 0, (flags & ReducedColors) != 0);
        }
        set => _originalHardwareFlags = FlagsOf(value);
    }
    /// <summary>Gets the pipelines of one vertex stage: colour and inspection variants, then the blend variants.</summary>
    private int FamilySize => VariantCount * 2 + (_blendRates is null ? 0 : BlendRateCount * BlendVariantCount);
    /// <summary>Gets the first pipeline of the family behind the animated primitives' input layout.</summary>
    private int SurfaceFamily => FamilySize * (_sprites is null ? 1 : 2);
    /// <summary>Gets the distance from each pipeline to its depthless twin, which draws sky nodes.</summary>
    private int BackgroundOffset => SurfaceFamily + (_surfaces is null ? 0 : FamilySize);
    /// <summary>Gets the display-space UNORM target of a blending packet scene, or Shared's sRGB target.</summary>
    private Format ColorFormat => _blendRates is null ? Format.B8G8R8A8_UNorm_SRgb : Format.B8G8R8A8_UNorm;

    /// <summary>Registers a bounded pipeline owner before its fallible native initialization.</summary>
    /// <param name="context">Borrowed preparation device access, valid only for this callback.</param>
    /// <param name="sampleCount">The host's actual color sample count; inspection uses one sample.</param>
    public void Initialize(in Direct3D12PreparationContext context, uint sampleCount)
    {
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (_initializationAttempted)
        {
            throw new InvalidOperationException("The PSX shader route initializes once.");
        }
        ArgumentOutOfRangeException.ThrowIfZero(sampleCount);
        _initializationAttempted = true;
        _threadId = Environment.CurrentManagedThreadId;
        _sampleCount = sampleCount;
        // A scene with sprite primitives keeps a second family of the same pipelines behind the sprite vertex stage, and
        // an animated scene one more behind the input layout of its per-frame stream; a scene with sky nodes keeps a
        // depthless twin of every pipeline.
        _pipelines = new ShaderPipelineResources(context.Device, BackgroundOffset * (_hasSky ? 2 : 1));
        _resources.Add(_pipelines, "PSX shader pipelines");
        if (_surfaces is not null)
        {
            _surfaceBlocks = _surfaces.CreateBlocks(context.Device);
            _resources.Add(_surfaceBlocks, "PSX surface streams");
        }
        var extraConstants = _inspectionFill ? 4 : _pulseBytes is null ? 0 : 1;
        // The sprite vertex stage reads its constants after every other variant's.
        _spriteConstantWord = checked((uint)(ConstantWordCount + extraConstants));
        var spriteConstants = _sprites is null ? 0 : PsxSpriteCornerDraw.ConstantWordCount;
        // The ordering block follows every other.
        _orderConstantWord = checked(_spriteConstantWord + (uint)spriteConstants);
        var orderConstants = _ordering is null ? 0 : PsxOrderingDraw.ConstantWordCount;
        var roots = new List<RootParameter1>
        {
            new(new RootConstants(0, 0,
                checked((uint)(ConstantWordCount + extraConstants + spriteConstants + orderConstants))), ShaderVisibility.All),
            new(new RootDescriptorTable1(new DescriptorRange1(DescriptorRangeType.ShaderResourceView, 1, 0)), ShaderVisibility.Pixel),
            new(new RootDescriptorTable1(new DescriptorRange1(DescriptorRangeType.Sampler, 1, 0)), ShaderVisibility.Pixel)
        };
        if (_pulseBytes is not null)
        {
            roots.Add(new RootParameter1(RootParameterType.ShaderResourceView,
                new RootDescriptor1(1, 0, RootDescriptorFlags.DataStatic), ShaderVisibility.Vertex));
            _pulseBuffers = new NativeBufferBlocks(context.Device, HeapType.Upload, PsxNativeColourPulse.MaximumBufferBytes, 1);
            _resources.Add(_pulseBuffers, "PSX immutable pulse table");
            _pulseBuffer = _pulseBuffers.EnsureBlock(0, _pulseBytes.Length);
            Marshal.Copy(_pulseBytes, 0, _pulseBuffer.MappedPointer, _pulseBytes.Length);
        }
        if (_ordering is not null)
        {
            _orderRoot = checked((uint)roots.Count);
            roots.Add(PsxOrderingDraw.RootParameter);
            _ordering.Initialize(context.Device, _resources);
        }
        _pipelines.Initialize(new VersionedRootSignatureDescription(new RootSignatureDescription1(
            RootSignatureFlags.AllowInputAssemblerInputLayout, roots.ToArray(), [])));
        var displayTarget = (_blendRates is null ? string.Empty : "#define PSX_DISPLAY_TARGET\n") +
            (_ordering is null ? string.Empty : PsxOrderingDraw.ShaderDefine);
        var source = _revision switch
        {
            3 => new ShaderSource("nmt-psx-v3-static.hlsl", displayTarget + PsxV3StaticShader.Source),
            4 => new ShaderSource("nmt-psx-v4-static.hlsl", "#define PSX_AFFINE_UV\n" + displayTarget +
                (_inspectionFill ? "#define PSX_INSPECTION_FILL\n" : string.Empty) + PsxV3StaticShader.Source),
            _ => new ShaderSource("nmt-psx-v6-static.hlsl", _pulseBytes is null ? PsxV6StaticShader.Source
                : "#define PSX_COLOUR_PULSE\n" + PsxNativeColourPulseShader.Source + "\n" + PsxV6StaticShader.Source)
        };
        var vertex = ShaderCompiler.CompileSource(source, "VSMain", "vs_5_1");
        var color = ShaderCompiler.CompileSource(source, "PSColor", "ps_5_1");
        var inspection = ShaderCompiler.CompileSource(source, "PSInspection", "ps_5_1");
        CreateFamily(0, vertex, color, inspection, false);
        if (_sprites is not null)
        {
            // The same pixel programs behind the vertex stage that expands sprite corners.
            var spriteVertex = ShaderCompiler.CompileSource(new ShaderSource($"nmt-psx-v{_revision}-sprite.hlsl",
                PsxSpriteCornerDraw.ShaderDefine + source.Text), "VSMain", "vs_5_1");
            CreateFamily(FamilySize, spriteVertex, color, inspection, true);
        }
        if (_surfaces is not null)
        {
            // The same programs; only the input layout reads colour and coordinate from the per-frame stream.
            CreateFamily(SurfaceFamily, vertex, color, inspection, false, true);
        }
        _initialized = true;
    }

    /// <summary>Creates the colour, inspection and blend pipelines of one vertex stage.</summary>
    /// <param name="first">The family's first pipeline slot.</param>
    /// <param name="vertex">The family's vertex shader.</param>
    /// <param name="color">The colour pixel shader.</param>
    /// <param name="inspection">The integer-identity pixel shader.</param>
    /// <param name="sprite">Whether the vertex stage reads the sprite anchor and mate inputs.</param>
    /// <param name="surfaces">Whether the input layout reads colour and coordinate from the per-frame stream.</param>
    private void CreateFamily(int first, byte[] vertex, byte[] color, byte[] inspection, bool sprite, bool surfaces = false)
    {
        for (var layer = 0; layer < (_hasSky ? 2 : 1); layer++)
        {
            var background = layer != 0;
            var start = first + (background ? BackgroundOffset : 0);
            for (var variant = 0; variant < VariantCount; variant++)
            {
                _pipelines!.CreateGraphics(start + variant,
                    Pipeline(vertex, color, variant, _sampleCount, false, null, sprite, surfaces, background));
                _pipelines.CreateGraphics(start + variant + VariantCount,
                    Pipeline(vertex, inspection, variant, 1, true, null, sprite, surfaces, background));
            }
            for (var rate = 0; _blendRates is not null && rate < BlendRateCount; rate++)
            {
                if (Array.IndexOf(_blendRates, rate) < 0)
                {
                    continue;
                }
                for (var variant = 0; variant < BlendVariantCount; variant++)
                {
                    _pipelines!.CreateGraphics(start + BlendSlot(rate, variant),
                        Pipeline(vertex, color, variant, _sampleCount, false, rate, sprite, surfaces, background));
                }
            }
        }
    }

    /// <summary>Records display-domain color using unchanged posed positions and host targets.</summary>
    /// <param name="context">The active original primitive and camera sample.</param>
    public void RecordColor(in NativeSceneDrawContext context)
    {
        if (context.Pass != NativeSceneDrawPass.Color)
        {
            throw new ArgumentException("A color callback requires the color pass.", nameof(context));
        }
        Record(in context, false);
    }

    /// <summary>Records original instance/triangle identities with the host's exact visible depth coverage.</summary>
    /// <param name="context">The active integer inspection pass, including raster-facing compensation.</param>
    public void RecordInspection(in NativeSceneDrawContext context)
    {
        if (context.Pass != NativeSceneDrawPass.Inspection)
        {
            throw new ArgumentException("An inspection callback requires the inspection pass.", nameof(context));
        }
        Record(in context, true);
    }

    /// <summary>Releases owned pipelines and immutable data after the enclosing renderer retires their GPU users.</summary>
    /// <remarks>Independent releases are attempted; each failed native owner remains reachable for retry.</remarks>
    public void Dispose()
    {
        VerifyThread();
        _stopping = true;
        _resources.Dispose();
        IsDisposed = true;
    }

    /// <summary>Creates one opaque or cutout variant preserving host culling, wireframe and depth policies.</summary>
    /// <param name="vertex">Compiled display-interpolation vertex shader.</param>
    /// <param name="pixel">Color or integer-identity shader bytecode.</param>
    /// <param name="variant">Winding, sidedness and wireframe bits.</param>
    /// <param name="samples">The actual target sample count.</param>
    /// <param name="inspection">Whether the target stores integer inspection identities.</param>
    /// <param name="blendRate">The PS1 blend equation of a semi-transparent group's STP texels, or null for solid color.</param>
    /// <param name="sprite">Whether the vertex shader reads the sprite anchor and mate inputs.</param>
    /// <param name="surfaces">Whether colour and coordinate come from the per-frame surface stream.</param>
    /// <param name="background">Whether it draws a sky node: no far clip, and without an ordering no depth test and no
    ///     depth write, as the engine draws a background layer before the world.</param>
    /// <returns>A complete state description without creating or submitting a pipeline.</returns>
    private GraphicsPipelineStateDescription Pipeline(byte[] vertex, byte[] pixel, int variant, uint samples,
        bool inspection, int? blendRate = null, bool sprite = false, bool surfaces = false, bool background = false)
    {
        var wireframe = (variant & 4) != 0;
        var blend = BlendDescription.Opaque;
        // Vortice's opaque preset enables One/Zero blending, which integer inspection targets forbid.
        blend.RenderTarget[0].BlendEnable = blendRate is not null;
        if (blendRate is { } rate)
        {
            // 0: B/2 + F/2 through the shader's half alpha. 1: B + F. 2: B - F. 3: B + F/4, scaled in the shader.
            blend.RenderTarget[0].SourceBlend = rate == 0 ? Blend.SourceAlpha : Blend.One;
            blend.RenderTarget[0].DestinationBlend = rate == 0 ? Blend.InverseSourceAlpha : Blend.One;
            blend.RenderTarget[0].BlendOperation = rate == 2 ? BlendOperation.RevSubtract : BlendOperation.Add;
            // The capture stays opaque.
            blend.RenderTarget[0].SourceBlendAlpha = Blend.Zero;
            blend.RenderTarget[0].DestinationBlendAlpha = Blend.One;
            blend.RenderTarget[0].BlendOperationAlpha = BlendOperation.Add;
        }
        return new GraphicsPipelineStateDescription
        {
            RootSignature = _pipelines!.RootSignature,
            VertexShader = vertex, PixelShader = pixel,
            BlendState = blend,
            RasterizerState = new RasterizerDescription
            {
                FillMode = wireframe ? FillMode.Wireframe : FillMode.Solid,
                CullMode = wireframe || (variant & 2) != 0 ? CullMode.None : CullMode.Back,
                // A sky node keeps the near plane through the vertex stage's clip distance.
                FrontCounterClockwise = (variant & 1) == 0, DepthClipEnable = !background,
                MultisampleEnable = samples > 1, AntialiasedLineEnable = wireframe && samples == 1
            },
            DepthStencilState = new DepthStencilDescription
            {
                // Blended texels are tested against the solid scene and leave its depth for the layers behind them.
                // Ordering keys differ per face, and the face with the smaller key is painted later.
                DepthEnable = _ordering is not null || !background,
                DepthWriteMask = blendRate is null && (_ordering is not null || !background)
                    ? DepthWriteMask.All : DepthWriteMask.Zero,
                DepthFunc = _ordering is null ? ComparisonFunction.LessEqual : ComparisonFunction.Less,
                StencilEnable = false
            },
            InputLayout = new InputLayoutDescription((sprite, surfaces, _revision) switch
            {
                (true, _, _) => SpritePacketInputElements,
                (_, true, _) => PsxPacketSurfaceStreams.InputElements,
                (_, _, not 6) => PacketInputElements,
                _ => _pulseBytes is not null ? PulseInputElements : InputElements
            }),
            PrimitiveTopologyType = PrimitiveTopologyType.Triangle,
            RenderTargetFormats = [inspection ? Format.R32G32B32A32_UInt : ColorFormat],
            DepthStencilFormat = Format.D32_Float,
            SampleDescription = new SampleDescription(samples, 0), SampleMask = uint.MaxValue
        };
    }

    /// <summary>Binds the exact source instance and complete application state without replacing host targets.</summary>
    /// <param name="context">The callback-scoped prepared source primitive and view state.</param>
    /// <param name="inspection">Whether integer identities are required.</param>
    private void Record(in NativeSceneDrawContext context, bool inspection)
    {
        VerifyThread();
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (!_initialized)
        {
            throw new InvalidOperationException("The PSX shader route has not initialized.");
        }
        if (!ReferenceEquals(context.Pose.Document, Document))
        {
            throw new ArgumentException("The shader callback must retain the exact admitted document.", nameof(context));
        }
        if (context.ColorFormat != (inspection ? Format.R32G32B32A32_UInt : ColorFormat)
            || context.DepthFormat != Format.D32_Float || context.SampleCount != (inspection ? 1 : _sampleCount))
        {
            throw new ArgumentException("The target differs from the prepared PSX pipelines.", nameof(context));
        }
        // A sprite primitive is drawn expanded or not at all: its posed positions are the head-on bake.
        var instance = context.Instance;
        var sprite = _sprites is not null && _sprites.Draws(instance.MeshIndex, instance.PrimitiveIndex);
        if (sprite && !_sprites!.Admits(in context))
        {
            return;
        }
        // Admission keeps surface effects off sprite primitives, so a primitive is at most one of the two.
        var surfaces = !sprite && _surfaces is not null && _surfaces.Draws(instance.MeshIndex, instance.PrimitiveIndex);
        var family = (sprite ? FamilySize : 0) + (surfaces ? SurfaceFamily : 0) +
            (_skyNodes[instance.NodeIndex] ? BackgroundOffset : 0);
        var materialIndex = context.Primitive.MaterialIndex!.Value;
        var material = Document.Materials[materialIndex];
        var variant = (context.WindingClockwise ? 1 : 0) | (material.DoubleSided ? 2 : 0) | (context.Wireframe ? 4 : 0);
        // Picking and wireframe cover a semi-transparent group once, like a solid one.
        var blendRate = inspection || context.Wireframe || _blendRates is null ? -1 : _blendRates[materialIndex];
        var commands = context.Commands;
        commands.SetGraphicsRootSignature(_pipelines!.RootSignature);
        var matrix = context.ViewProjection;
        ReadOnlySpan<float> values = stackalloc float[]
        {
            matrix.M11, matrix.M12, matrix.M13, matrix.M14, matrix.M21, matrix.M22, matrix.M23, matrix.M24,
            matrix.M31, matrix.M32, matrix.M33, matrix.M34, matrix.M41, matrix.M42, matrix.M43, matrix.M44
        };
        for (var index = 0; index < values.Length; index++)
        {
            commands.SetGraphicsRoot32BitConstant(0, BitConverter.SingleToUInt32Bits(values[index]), checked((uint)index));
        }
        commands.SetGraphicsRoot32BitConstant(0, checked((uint)context.InstanceIndex + 1), 16);
        commands.SetGraphicsRoot32BitConstant(0, (uint)context.InspectionFaces, 17);
        var surfaceFlags = (material.Texture is null ? 0u : 1u) | (material.AlphaMode == SceneAlphaMode.Mask ? 2u : 0u) |
            _originalHardwareFlags;
        commands.SetGraphicsRoot32BitConstant(0, surfaceFlags, 18);
        commands.SetGraphicsRoot32BitConstant(0, BitConverter.SingleToUInt32Bits(material.AlphaCutoff), 19);
        if (_inspectionFill)
        {
            var view = context.ViewDirection;
            commands.SetGraphicsRoot32BitConstant(0, BitConverter.SingleToUInt32Bits(view.X), 20);
            commands.SetGraphicsRoot32BitConstant(0, BitConverter.SingleToUInt32Bits(view.Y), 21);
            commands.SetGraphicsRoot32BitConstant(0, BitConverter.SingleToUInt32Bits(view.Z), 22);
            commands.SetGraphicsRoot32BitConstant(0, BitConverter.SingleToUInt32Bits(view.W), 23);
        }
        if (_pulseBuffer is not null)
        {
            commands.SetGraphicsRoot32BitConstant(0, PsxNativeColourPulse.FrameAtTime(context.Pose.PresentationTimeSeconds), 20);
            commands.SetGraphicsRootShaderResourceView(3, _pulseBuffer.Resource.GPUVirtualAddress);
        }
        if (sprite)
        {
            _sprites!.WriteConstants(in context, _spriteConstantWord);
        }
        _ordering?.Bind(in context, _orderRoot, _orderConstantWord);
        context.BindBaseColorLevelZeroAndSampler(1, 2);
        commands.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.BindGeometry();
        if (surfaces)
        {
            _surfaces!.Bind(in context, _surfaceBlocks!);
        }
        var indexCount = checked((uint)context.Primitive.Indices.Count);
        if (blendRate < 0)
        {
            commands.SetPipelineState(_pipelines.GetPipeline(family + variant + (inspection ? VariantCount : 0)));
            commands.DrawIndexedInstanced(indexCount, 1, 0, 0, 0);
            return;
        }
        if (material.Texture is not null)
        {
            // The PS1 GPU blends only texels whose STP bit is set; the others are drawn solid.
            commands.SetGraphicsRoot32BitConstant(0, surfaceFlags | SolidTexelsOnly, 18);
            commands.SetPipelineState(_pipelines.GetPipeline(family + variant));
            commands.DrawIndexedInstanced(indexCount, 1, 0, 0, 0);
        }
        var blendFlags = (material.Texture is null ? 0u : MarkedTexelsOnly) | (blendRate == 0 ? HalfAlpha : 0u) |
            (blendRate == 3 ? QuarterFront : 0u);
        commands.SetGraphicsRoot32BitConstant(0, surfaceFlags | blendFlags, 18);
        commands.SetPipelineState(_pipelines.GetPipeline(family + BlendSlot(blendRate, variant)));
        commands.DrawIndexedInstanced(indexCount, 1, 0, 0, 0);
    }

    /// <summary>Locates one blend pipeline after the color and inspection families.</summary>
    /// <param name="rate">The PS1 blend equation from zero to three.</param>
    /// <param name="variant">Winding and sidedness bits of a filled draw.</param>
    /// <returns>The pipeline slot.</returns>
    private static int BlendSlot(int rate, int variant) => VariantCount * 2 + rate * BlendVariantCount + variant;

    /// <summary>Gives the surface flags that ask the shader for the original hardware's limits.</summary>
    private static uint FlagsOf(OriginalHardwareLook look) =>
        (look.WarpedTextures ? WarpedTexels : 0u) | (look.ReducedColors ? ReducedColors : 0u);

    /// <summary>Rejects callback or release access from a thread other than the initializing graphics owner.</summary>
    private void VerifyThread()
    {
        if (_threadId is { } thread && thread != Environment.CurrentManagedThreadId)
        {
            throw new InvalidOperationException("PSX shader pipelines belong to their initializing graphics thread.");
        }
    }
}
#endif
