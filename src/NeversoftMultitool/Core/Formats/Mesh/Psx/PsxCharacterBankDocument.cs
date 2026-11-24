// SPDX-License-Identifier: 0BSD
using System.Numerics;
using System.Text.Json;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>The v4 SUPER uses part order for mesh and joint binding, independently of the object table's mesh indices.</summary>
internal sealed class PsxCharacterBankDocument
{
    internal SceneNode[] Nodes { get; }
    internal SceneSkin Skin { get; }
    internal int[] Roots { get; }
    internal SceneNativeState AnimationBank { get; }

    internal PsxCharacterBankDocument(PsxMeshFile file, PsxCharacterBankLayout layout, byte[] bytes,
        AssetReference reference, CancellationToken token)
    {
        if (!file.IsSuperModel || !file.HasHierarchy || file.Meshes.Any(mesh => mesh.StitchFailureCount != 0))
            throw new InvalidDataException("The PSX character requires a resolved hierarchy and a target for every stitch reference.");
        var count = file.Objects.Count;
        var offsets = file.Objects.Select(obj => PsxMeshSemantics.GetObjectOffset(file, obj)).ToArray();
        var children = Enumerable.Range(0, count).Select(_ => new List<int>()).ToArray();
        var root = file.Objects.FindIndex(obj => obj.ParentIndex == -1);
        for (var slot = 0; slot < count; slot++)
            if (file.Objects[slot].ParentIndex is >= 0 and var parent) children[parent].Add(slot);
        Nodes = new SceneNode[count * 2];
        for (var slot = 0; slot < count; slot++)
        {
            token.ThrowIfCancellationRequested();
            var obj = file.Objects[slot];
            var local = obj.ParentIndex < 0 ? offsets[slot] : offsets[slot] - offsets[obj.ParentIndex];
            var meta = FormattableString.Invariant(
                $$"""{"ordinal":{{slot}},"objectFlags":{{obj.Flags}},"rawPosition":[{{obj.RawX}},{{obj.RawY}},{{obj.RawZ}}],"objectMeshIndex":{{obj.MeshIndex}},"nameHash":{{file.MeshNameHashes[slot]}}}""");
            var name = $"part_{file.MeshNameHashes[slot]:X8}";
            Nodes[slot] = new SceneNode(name, Matrix4x4.CreateTranslation(local), children[slot], extrasJson: meta)
                { Role = SceneNodeRole.Joint };
            // The positions of stitched corners are model-space rest points owned by a different joint.
            Nodes[count + slot] = new SceneNode(name + "_mesh", Matrix4x4.Identity, meshIndex: slot, skinIndex: 0);
        }
        Roots = [root, .. Enumerable.Range(count, count)];
        Skin = new SceneSkin("HIER", Enumerable.Range(0, count), offsets.Select(p => Matrix4x4.CreateTranslation(-p)), root);

        var slots = layout.ReadSlots(bytes, count).Entries;
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("tag", PsxMeshFile.HierChunkV2Tag);
            json.WriteStartArray("slots");
            foreach (var slot in slots)
            {
                token.ThrowIfCancellationRequested();
                json.WriteStartObject();
                json.WriteNumber("offset", slot.PoolOffset);
                json.WriteNumber("frameCount", slot.FrameCount);
                json.WriteNumber("tweenFlag", slot.TweenFlag);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        // Full native detail already stores the original file. Reference its compressed payload once by range.
        AnimationBank = new SceneNativeState(new SceneElementRef(SceneElementKind.Document), "nmt.psx.animation-bank", 1,
            System.Text.Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length),
            new SceneSourceLocation(reference.ToString(), "0x2C", layout.AnimationOffset, layout.AnimationSize, reference));
    }
}
