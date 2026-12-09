// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Slfx77.Multitool.WinUI.Direct3D12.Shaders;
using Vortice.Direct3D12;
using ModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Rendering;

/// <summary>Feeds a PS1 level's ordering-table records to the packet route's pixel stage.</summary>
/// <remarks>
///     With <see cref="ShaderDefine" /> the pixel stage reads its triangle's record by primitive id and writes the
///     face's key as the pixel's depth (<see cref="PsxSceneOrdering" />), so a strict depth test paints faces in the
///     console's order: entries far to near, the later submission first within an entry. Blended texels test the keys
///     without writing them; how blended faces of different placements stack is the order the host draws them in.
/// </remarks>
internal sealed class PsxOrderingDraw
{
    /// <summary>The root constants the pixel stage reads: eye and scale, forward, then the first record and flags.</summary>
    internal const int ConstantWordCount = 12;

    /// <summary>The define that turns the pixel stage's ordering on.</summary>
    internal const string ShaderDefine = "#define PSX_ORDERING\n";

    private readonly PsxSceneOrdering _ordering;
    private NativeBufferBlock? _records;

    /// <summary>Checks that every placed primitive of the admitted scene has its records.</summary>
    /// <param name="document">The admitted packet scene, whose nodes and meshes keep the parsed level's indices.</param>
    /// <param name="ordering">The level's ordering.</param>
    /// <exception cref="InvalidDataException">A placed primitive has no records, or too few.</exception>
    internal PsxOrderingDraw(ModelDocument document, PsxSceneOrdering ordering)
    {
        ArgumentNullException.ThrowIfNull(ordering);
        for (var node = 0; node < document.Nodes.Count; node++)
        {
            if (document.Nodes[node].MeshIndex is not { } mesh)
            {
                continue;
            }
            var primitives = document.Meshes[mesh].Primitives;
            for (var primitive = 0; primitive < primitives.Count; primitive++)
            {
                var triangles = primitives[primitive].Indices.Count / 3;
                if (triangles != 0 && (ordering.FirstRecord(node, mesh, primitive) is not { } first ||
                        first + triangles > ordering.TriangleCount))
                {
                    throw new InvalidDataException("A placed PS1 primitive has no ordering-table records.");
                }
            }
        }
        _ordering = ordering;
    }

    /// <summary>The root parameter of the record table, a pixel-stage shader resource view at t2.</summary>
    internal static RootParameter1 RootParameter => new(RootParameterType.ShaderResourceView,
        new RootDescriptor1(2, 0, RootDescriptorFlags.DataStatic), ShaderVisibility.Pixel);

    /// <summary>Uploads the records once, into an upload-heap buffer the route's resources retire.</summary>
    /// <param name="device">The preparation device.</param>
    /// <param name="resources">The route's retirement list, which takes the buffer before it is filled.</param>
    internal void Initialize(ID3D12Device device, RetiredResourceDisposal resources)
    {
        var bytes = Math.Max((long)_ordering.Records.Length * sizeof(uint), 16);
        // The block is placed whole, so the budget is the buffer's allocation size, not its byte count.
        var allocation = device.GetResourceAllocationInfo(0, ResourceDescription.Buffer((ulong)bytes));
        var blocks = new NativeBufferBlocks(device, HeapType.Upload, checked((long)allocation.SizeInBytes), 1);
        resources.Add(blocks, "PSX ordering-table records");
        _records = blocks.EnsureBlock(0, bytes);
        var words = MemoryMarshal.AsBytes(_ordering.Records.AsSpan()).ToArray();
        Marshal.Copy(words, 0, _records.MappedPointer, words.Length);
    }

    /// <summary>Binds the records and writes one draw's ordering constants.</summary>
    /// <param name="context">The draw: its placement and camera.</param>
    /// <param name="rootIndex">The record table's root parameter.</param>
    /// <param name="word">The first root constant of the ordering block.</param>
    /// <exception cref="InvalidOperationException">The table was not uploaded, or the placement has no records.</exception>
    internal void Bind(in NativeSceneDrawContext context, uint rootIndex, uint word)
    {
        var records = _records ?? throw new InvalidOperationException("The ordering-table records were not uploaded.");
        var instance = context.Instance;
        var first = _ordering.FirstRecord(instance.NodeIndex, instance.MeshIndex, instance.PrimitiveIndex) ??
            throw new InvalidOperationException("A drawn PS1 primitive has no ordering-table records.");
        var commands = context.Commands;
        var eye = context.UncorrectedEye;
        var forward = context.UncorrectedForward;
        ReadOnlySpan<uint> values =
        [
            BitConverter.SingleToUInt32Bits(eye.X), BitConverter.SingleToUInt32Bits(eye.Y),
            BitConverter.SingleToUInt32Bits(eye.Z), BitConverter.SingleToUInt32Bits(_ordering.DepthScale),
            BitConverter.SingleToUInt32Bits(forward.X), BitConverter.SingleToUInt32Bits(forward.Y),
            BitConverter.SingleToUInt32Bits(forward.Z), 0,
            checked((uint)first), _ordering.ClampsNegativeDepth ? 1u : 0u, 0, 0
        ];
        for (var index = 0; index < values.Length; index++)
        {
            commands.SetGraphicsRoot32BitConstant(0, values[index], word + (uint)index);
        }
        commands.SetGraphicsRootShaderResourceView(rootIndex, records.Resource.GPUVirtualAddress);
    }
}
#endif
