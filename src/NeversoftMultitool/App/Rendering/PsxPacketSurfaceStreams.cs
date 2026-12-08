// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Slfx77.Multitool.WinUI.Direct3D12.Shaders;
using Vortice.Direct3D12;
using Vortice.DXGI;
using ModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Rendering;

/// <summary>
///     Uploads an animated PS1 packet scene's per-frame corner stream and binds it in place of the stored packet colour
///     and texture coordinate of each animated primitive.
/// </summary>
/// <remarks>
///     <para>
///         The game rewrites these corners on the CPU every frame (M3d_PreprocessPulsingColours and
///         M3d_PreprocessWibblyTextures), so the route does too: <see cref="PsxPacketSurfaceFrame" /> evaluates the
///         stream at the last render setup before the pose's presentation time, and it is copied into an upload block
///         of the host's current frame slot, whose previous submission has completed. A slot is written again only
///         when that render setup changes, so every draw of a frame reads the same values. The route owns the blocks
///         (<see cref="CreateBlocks" />) and retires them with its other resources.
///     </para>
///     <para>
///         An animated primitive is drawn with <see cref="InputElements" />, which read the packet colour and the
///         texture coordinate from <see cref="InputSlot" /> rather than from the stored colour stream and the posed
///         vertex; positions, flags and triangles are the host's as before.
///     </para>
/// </remarks>
internal sealed class PsxPacketSurfaceStreams
{
    /// <summary>The vertex-input slot the per-frame stream is bound to.</summary>
    internal const int InputSlot = 5;

    /// <summary>The most frame slots the host is expected to cycle through.</summary>
    private const int MaximumFrameSlots = 8;

    /// <summary>The allocation granularity of a committed buffer.</summary>
    private const long BlockAlignment = 64 * 1024;

    /// <summary>The packet inputs of an animated primitive, with its colour and coordinate taken from the stream.</summary>
    internal static readonly InputElementDescription[] InputElements =
    [
        new("POSITION", 0, Format.R32G32B32_Float, NativeSceneVertexLayout.PositionOffset, 0),
        new("TEXCOORD", 0, Format.R32G32_Float, 16, InputSlot),
        new("COLOR", 1, Format.R32G32B32A32_Float, 0, InputSlot),
        new("TEXCOORD", 1, Format.R32G32B32_Float, 0, 2)
    ];

    private readonly PsxPacketSurfaceFrame _frame;
    private readonly long[] _written = Enumerable.Repeat(-1L, MaximumFrameSlots).ToArray();

    private PsxPacketSurfaceStreams(PsxPacketSurfaceFrame frame) => _frame = frame;

    /// <summary>Reads an admitted packet scene's surface table and streams.</summary>
    /// <param name="document">The validated scene.</param>
    /// <returns>The streams, or null when no primitive of the scene moves.</returns>
    internal static PsxPacketSurfaceStreams? TryCreate(ModelDocument document) =>
        PsxPacketSurfaceFrame.TryCreate(document) is { } frame ? new PsxPacketSurfaceStreams(frame) : null;

    /// <summary>Whether a primitive is drawn from the per-frame stream.</summary>
    /// <param name="mesh">The scene mesh.</param>
    /// <param name="primitive">The primitive within it.</param>
    /// <returns>Whether it is.</returns>
    internal bool Draws(int mesh, int primitive) => _frame.Draws(mesh, primitive);

    /// <summary>Creates the per-slot upload blocks, which the route owns and retires with its other resources.</summary>
    /// <param name="device">The preparation device.</param>
    /// <returns>The blocks, which allocate nothing until a slot is first drawn.</returns>
    internal NativeBufferBlocks CreateBlocks(ID3D12Device device)
    {
        var aligned = (_frame.Bytes.Length + BlockAlignment - 1) / BlockAlignment * BlockAlignment;
        return new NativeBufferBlocks(device, HeapType.Upload, checked(aligned * MaximumFrameSlots), MaximumFrameSlots);
    }

    /// <summary>Evaluates the current frame's stream into its slot when needed and binds one primitive's range.</summary>
    /// <param name="context">The active draw of an animated primitive, after the host's geometry is bound.</param>
    /// <param name="blocks">The blocks <see cref="CreateBlocks" /> made for this scene.</param>
    /// <exception cref="InvalidOperationException">The host uses more slots than expected.</exception>
    internal void Bind(in NativeSceneDrawContext context, NativeBufferBlocks blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        var slot = context.Frame.FrameSlotIndex;
        if ((uint)slot >= MaximumFrameSlots)
        {
            throw new InvalidOperationException("The host uses more frame slots than the PS1 surface streams hold.");
        }

        var block = blocks.EnsureBlock(slot, _frame.Bytes.Length);
        var setup = PsxVblankClock.RenderSetupAt(_frame.Clock.VblanksAt(context.Pose.PresentationTimeSeconds));
        if (_written[slot] != setup)
        {
            _frame.Evaluate(setup);
            Marshal.Copy(_frame.Bytes, 0, block.MappedPointer, _frame.Bytes.Length);
            _written[slot] = setup;
        }

        var instance = context.Instance;
        var (offset, length) = _frame.Range(instance.MeshIndex, instance.PrimitiveIndex);
        context.Commands.IASetVertexBuffers(InputSlot, new VertexBufferView(
            checked(block.Resource.GPUVirtualAddress + (ulong)offset), checked((uint)length),
            (uint)PsxPacketSurfaceFrame.Stride));
    }
}
#endif
