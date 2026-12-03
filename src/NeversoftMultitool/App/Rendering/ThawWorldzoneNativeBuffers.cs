// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.WinUI.Direct3D12;
using Vortice.Direct3D12;

namespace NeversoftMultitool.Rendering;

/// <summary>Owns immutable WorldZone textures and the buffers reused by each retired native frame slot.</summary>
/// <remarks>The caller must retire the viewport's final GPU use before disposal.</remarks>
internal sealed class ThawWorldzoneNativeBuffers : IDisposable, ISubmissionParticipant
{
    private const int PixelBytes = 16;
    private const ulong ShaderAddressSpaceBytes = 1UL << 32;
    private readonly ID3D12Device _device;
    private readonly bool _stageFrameInputs;
    private ReadOnlyMemory<byte> _textureBytes;
    private ID3D12Resource? _texture;
    private FrameSlot?[]? _slots;
    private bool _textureCopiedInRecording;
    private bool _textureSubmitted;
    private bool _recording;
    private bool _submissionUncertain;
    private bool _disposed;

    internal ThawWorldzoneNativeBuffers(ID3D12Device device, ReadOnlyMemory<byte> textureBytes)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (textureBytes.Length % sizeof(uint) != 0)
        {
            throw new ArgumentException("The WorldZone texture record must contain complete words.",
                nameof(textureBytes));
        }

        _device = device;
        var architecture = new FeatureDataArchitecture1 { NodeIndex = 0 };
        _stageFrameInputs = device.CheckFeatureSupport(Feature.Architecture1, ref architecture) && !architecture.Uma;
        _textureBytes = textureBytes;
        _texture = CreateBuffer(device, (ulong)UploadSize(textureBytes.Span), HeapProperties.DefaultHeapProperties,
            ResourceStates.CopyDest);
    }

    internal ID3D12Resource Texture
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _texture!;
        }
    }

    /// <summary>Writes the active recording's retired slot and borrows its resources for this recording.</summary>
    /// <remarks>The caller must return Pixels to PixelShaderResource state before the recording ends.</remarks>
    internal ThawWorldzoneNativeFrameBuffers Write(in Direct3D12FrameContext context, ThawWorldzoneGpuFrame frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(frame);
        if (!ReferenceEquals(context.Device, _device))
        {
            throw new ArgumentException("The WorldZone buffers belong to a different native device.", nameof(context));
        }

        if (_recording || _submissionUncertain)
        {
            throw new InvalidOperationException("The WorldZone buffers still belong to a recording with an unresolved outcome.");
        }

        if (frame.Width <= 0 || frame.Height <= 0 ||
            (uint)frame.Width != context.PixelWidth || (uint)frame.Height != context.PixelHeight)
        {
            throw new ArgumentException("The WorldZone frame and native viewport dimensions differ.", nameof(frame));
        }

        var pixelCount = (ulong)frame.Width * (ulong)frame.Height;
        if (pixelCount > ShaderAddressSpaceBytes / PixelBytes)
        {
            throw new InvalidDataException("The WorldZone output exceeds the shader's byte-address range.");
        }

        // AsBytes checks the element count times the element size before creating each byte span.
        var triangles = MemoryMarshal.AsBytes(frame.Triangles);
        var draws = MemoryMarshal.AsBytes(frame.Draws);
        var tiles = MemoryMarshal.AsBytes(frame.Bins.Words.Span);
        var slotCount = context.FrameSlotCount;
        var index = context.FrameSlotIndex;
        _slots ??= new FrameSlot?[slotCount];
        if (_slots.Length != slotCount || (uint)index >= (uint)slotCount)
        {
            throw new InvalidOperationException("The native recorder returned an invalid WorldZone frame slot.");
        }

        // Shared has waited for this slot's prior submission. Other slots may still be in flight.
        var slot = _slots[index] ??= new FrameSlot(_stageFrameInputs);
        context.Enlist(this);
        _recording = true;
        if (!_textureSubmitted)
        {
            RecordInitialTextureUpload(in context);
        }
        return slot.Write(in context, triangles, draws, tiles, pixelCount * PixelBytes);
    }

    void ISubmissionParticipant.OnSubmissionOutcome(SubmissionOutcome outcome)
    {
        // Later submissions on Shared's same queue may read the default buffer after this copy.
        // The upload allocation itself remains with Shared until the copy retires.
        if (_textureCopiedInRecording && outcome == SubmissionOutcome.Submitted)
        {
            _textureSubmitted = true;
            _textureBytes = default;
        }
        _textureCopiedInRecording = false;
        _submissionUncertain = outcome == SubmissionOutcome.SubmissionUncertain;
        _recording = false;
    }

    public void Dispose()
    {
        if (_recording)
        {
            throw new InvalidOperationException("The WorldZone buffers still belong to an open recording.");
        }

        _disposed = true;
        if (_slots is not null)
        {
            foreach (var slot in _slots)
            {
                slot?.Release();
            }

            _slots = null;
        }

        Release(ref _texture);
        _textureBytes = default;
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "RetireAfterFrame transfers the upload to the recording's fence owner; failed transfer disposes it locally.")]
    private void RecordInitialTextureUpload(in Direct3D12FrameContext context)
    {
        var data = _textureBytes.Span;
        var size = (ulong)UploadSize(data);
        var upload = CreateBuffer(_device, size, HeapProperties.UploadHeapProperties, ResourceStates.GenericRead);
        try
        {
            CopyUpload(upload, data);
            context.RetireAfterFrame(upload, "WorldZone texture staging");
        }
        catch
        {
            upload.Dispose();
            throw;
        }

        var commands = context.CommandList;
        commands.CopyBufferRegion(_texture!, 0, upload, 0, size);
        commands.ResourceBarrierTransition(_texture!, ResourceStates.CopyDest, ResourceStates.NonPixelShaderResource);
        _textureCopiedInRecording = true;
    }

    private static int UploadSize(ReadOnlySpan<byte> bytes) => Math.Max(bytes.Length, sizeof(uint));

    private static ID3D12Resource CreateBuffer(ID3D12Device device, ulong size, HeapProperties heap,
        ResourceStates state, ResourceFlags flags = ResourceFlags.None)
    {
        var description = ResourceDescription.Buffer(size, flags);
        if (device.GetResourceAllocationInfo(0, description).SizeInBytes is 0 or ulong.MaxValue)
        {
            throw new InvalidOperationException("The device rejected the WorldZone buffer allocation.");
        }

        return device.CreateCommittedResource<ID3D12Resource>(heap, HeapFlags.None, description, state);
    }

    private static void CopyUpload(ID3D12Resource resource, ReadOnlySpan<byte> bytes)
    {
        var destination = resource.Map<byte>(0, UploadSize(bytes));
        try
        {
            if (bytes.IsEmpty)
            {
                destination.Clear();
            }

            bytes.CopyTo(destination);
        }
        finally
        {
            resource.Unmap(0);
        }
    }

    private static void Release(ref ID3D12Resource? resource)
    {
        resource?.Dispose();
        resource = null;
    }

    private static ID3D12Resource EnsureCapacity(ID3D12Device device, ref ID3D12Resource? resource,
        ulong size, HeapProperties heap, ResourceStates state, ResourceFlags flags = ResourceFlags.None)
    {
        if (resource is not null && resource.Description.Width >= size)
        {
            return resource;
        }

        Release(ref resource);
        resource = CreateBuffer(device, size, heap, state, flags);
        return resource;
    }

    private sealed class FrameSlot(bool stageInputs)
    {
        private FrameInput _triangles;
        private FrameInput _draws;
        private FrameInput _tiles;
        private ID3D12Resource? _pixels;

        internal ThawWorldzoneNativeFrameBuffers Write(in Direct3D12FrameContext context, ReadOnlySpan<byte> triangles,
            ReadOnlySpan<byte> draws, ReadOnlySpan<byte> tiles, ulong pixelBytes)
        {
            var pixels = EnsureCapacity(context.Device, ref _pixels, pixelBytes, HeapProperties.DefaultHeapProperties,
                ResourceStates.PixelShaderResource, ResourceFlags.AllowUnorderedAccess);
            return new ThawWorldzoneNativeFrameBuffers(_triangles.Write(in context, triangles, stageInputs),
                _draws.Write(in context, draws, stageInputs), _tiles.Write(in context, tiles, stageInputs), pixels);
        }

        internal void Release()
        {
            _triangles.Release();
            _draws.Release();
            _tiles.Release();
            ThawWorldzoneNativeBuffers.Release(ref _pixels);
        }
    }

    // Every slot keeps its own copy source and shader buffer alive until Shared retires the slot.
    private struct FrameInput
    {
        private ID3D12Resource? _upload;
        private ID3D12Resource? _shaderBuffer;

        internal ID3D12Resource Write(in Direct3D12FrameContext context, ReadOnlySpan<byte> bytes, bool stage)
        {
            var size = (ulong)UploadSize(bytes);
            var upload = EnsureCapacity(context.Device, ref _upload, size, HeapProperties.UploadHeapProperties,
                ResourceStates.GenericRead);
            CopyUpload(upload, bytes);
            if (!stage)
            {
                return upload;
            }

            // Discrete GPUs revisit the same records in many tiles. Copy them once before dispatch.
            var shaderBuffer = EnsureCapacity(context.Device, ref _shaderBuffer, size, HeapProperties.DefaultHeapProperties,
                ResourceStates.Common);
            var commands = context.CommandList;
            // The retired buffer has decayed to Common. The copy promotes it to CopyDest.
            commands.CopyBufferRegion(shaderBuffer, 0, upload, 0, size);
            commands.ResourceBarrierTransition(shaderBuffer, ResourceStates.CopyDest, ResourceStates.NonPixelShaderResource);
            return shaderBuffer;
        }

        internal void Release()
        {
            ThawWorldzoneNativeBuffers.Release(ref _upload);
            ThawWorldzoneNativeBuffers.Release(ref _shaderBuffer);
        }
    }
}

internal readonly record struct ThawWorldzoneNativeFrameBuffers(
    ID3D12Resource Triangles, ID3D12Resource Draws, ID3D12Resource Tiles, ID3D12Resource Pixels);
#endif
