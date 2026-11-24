using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Gba;

internal static class GbaThps4ProGeometry
{
    internal static GbaThps4RiderModel.ModelInfo ReadModel(ReadOnlySpan<byte> rom, GbaThps4ProRoster.Pro pro)
    {
        var model = GbaThps4RiderModel.TryReadPlayableRider(rom, pro.ModelDirectoryOffset)
                    ?? throw new InvalidDataException($"The cartridge's model for {pro.Name} is unreadable.");
        if (pro.AlternatePart == -1) return model;

        // 0803177C installs header +0x48 in the selected rigid part's vertex pointer.
        // It leaves that part's frame/translation record in place.
        if ((uint)pro.AlternatePart >= (uint)model.Parts.Count)
            throw new InvalidDataException($"Invalid alternate part for {pro.Name}.");
        var parts = model.Parts.ToArray();
        var part = parts[pro.AlternatePart];
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(model.Data.AsSpan(0x48));
        var endOfStaticParts = parts.Where(p => p.IsStatic).Select(p => p.StaticOffset + p.VertexCount * 3)
            .DefaultIfEmpty(0).Max();
        if (!part.IsStatic || offset < endOfStaticParts || part.FaceCount == 0 || model.UnclaimedFaceCount != part.FaceCount)
            throw new InvalidDataException($"The alternate rigid mesh for {pro.Name} is incomplete.");
        // Only the referenced vertices belong to this mesh. Mindy's 28 alternate faces use
        // corners 0..17; copying the ordinary board's 24 vertices would enter the pose stream.
        var firstFace = model.FaceBankOffset + (model.PhysicalFaceCount - part.FaceCount) * GbaThps4RiderModel.FaceRecordSize;
        var vertexCount = 0;
        for (var i = 0; i < part.FaceCount; i++)
        {
            var at = firstFace + i * GbaThps4RiderModel.FaceRecordSize;
            vertexCount = Math.Max(vertexCount, 1 + Math.Max(model.Data[at], Math.Max(model.Data[at + 1], model.Data[at + 2])));
        }
        if (vertexCount > part.VertexCount || offset + 3L * vertexCount > model.PoseOffset)
            throw new InvalidDataException($"The alternate vertices for {pro.Name} are incomplete.");
        parts[pro.AlternatePart] = part with { StaticOffset = (int)offset, VertexCount = vertexCount };
        return model with { Parts = parts };
    }

    internal static List<GbaThps4RiderModel.Face> Faces(GbaThps4RiderModel.ModelInfo model, GbaThps4ProRoster.Pro pro)
    {
        var faces = GbaThps4RiderModel.ReadFaces(model);
        if (pro.AlternatePart >= 0)
        {
            // 0803113E selects the face slice immediately after all declared part slices.
            var part = model.Parts[pro.AlternatePart];
            var first = faces.FindIndex(f => f.Part == part.Index);
            var at = model.FaceBankOffset + faces.Count * GbaThps4RiderModel.FaceRecordSize;
            for (var i = 0; i < part.FaceCount; i++, at += GbaThps4RiderModel.FaceRecordSize)
            {
                var face = GbaThps4RiderModel.ReadFace(model.Data, at, part.Index);
                if (model.Data[at + 3] != 0 || face.V0 >= part.VertexCount ||
                    face.V1 >= part.VertexCount || face.V2 >= part.VertexCount)
                    throw new InvalidDataException($"An alternate face for {pro.Name} is invalid.");
                faces[first + i] = face;
            }
        }
        faces.RemoveAll(face => !pro.DrawsFace(face));
        return faces;
    }
}
