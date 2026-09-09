using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ZodiacRiderAppearanceTests(TestPaths paths)
{
    [Fact]
    public void UnknownModelsAndInvalidSelectionsCannotUseNativeTables()
    {
        Assert.Null(ZodiacRiderAppearance.TryCreate(ZodiacCorpus.MinimalModel()));
        Assert.Throws<ArgumentOutOfRangeException>(() => ZodiacRiderAppearance.TryCreate([], -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ZodiacRiderAppearance.TryCreate([], 36));
        Assert.Throws<ArgumentOutOfRangeException>(() => ZodiacRiderAppearance.TryCreate([], board: 190));
    }

    [CorpusFact]
    public void All36OutfitsAnd190BoardsMatchIndependentTableFacesAndPagePixels()
    {
        using var golden = ReadGolden();
        var model = ZodiacModelBank.Parse(ZodiacCorpus.ReadMember(paths, "modldata.lvc"))[0].Model;
        var texture = ZodiacCorpus.ReadMember(paths, "textures.lvc");
        var outfits = 0;
        var boards = 0;
        foreach (var expected in golden.RootElement.GetProperty("groups")[0].GetProperty("records").EnumerateArray())
        {
            var index = expected.GetProperty("index").GetInt32();
            var appearance = ZodiacRiderAppearance.TryCreate(model.Data, index)!;
            var actual = appearance.SelectedOutfit;
            Assert.Equal(expected.GetProperty("offset").GetInt32(), actual.RecordOffset);
            Assert.Equal(expected.GetProperty("face_mask").GetByte(), actual.FaceMask);
            Assert.Equal(expected.GetProperty("alternate_part").ValueKind == JsonValueKind.Null
                ? null
                : expected.GetProperty("alternate_part").GetInt32(), actual.AlternatePart);
            Assert.Equal(expected.GetProperty("raw_words").EnumerateArray().Select(value => value.GetUInt32()),
                actual.RawWords);
            var parts = expected.GetProperty("base_parts").EnumerateArray().ToArray();
            Assert.Equal(parts.Length, actual.Parts.Length);
            for (var i = 0; i < parts.Length; i++)
            {
                ComparePart(parts[i], actual.Parts[i]);
            }

            var faces = appearance.ReadSelectedFaces(model);
            Assert.Equal(expected.GetProperty("visible_faces").GetInt32(), faces.Length);
            for (var part = 0; part < 4; part++)
            {
                Assert.Equal(
                    expected.GetProperty("visible_face_indices")[part].EnumerateArray()
                        .Select(value => value.GetInt32()),
                    faces.Where(face => face.Part == part).Select(face => face.PartFaceIndex));
            }

            foreach (var face in faces)
            {
                Assert.Equal(model.Data[face.SourceOffset + 11], face.Face.Flag);
                Assert.True((actual.FaceMask & (1 << face.Face.Flag)) != 0);
                Assert.Equal(face.Part == actual.AlternatePart, face.Alternate);
                Assert.Equal(model.Data[face.SourceOffset], face.Face.V0);
                Assert.Equal(model.Data[face.SourceOffset + 1], face.Face.V1);
                Assert.Equal(model.Data[face.SourceOffset + 2], face.Face.V2);
                if (face.Alternate)
                {
                    Assert.InRange(Math.Max(face.Face.V0, Math.Max(face.Face.V1, face.Face.V2)), 0, 19);
                }
            }

            Assert.Equal(expected.GetProperty("page_with_board0_rgba_sha256").GetString(),
                Sha(appearance.BuildPage(texture).ToRgba()));
            outfits++;
        }

        foreach (var expected in golden.RootElement.GetProperty("boards").EnumerateArray())
        {
            var owner = expected.GetProperty("owner_index").GetInt32();
            var local = expected.GetProperty("board_index").GetInt32();
            var appearance = ZodiacRiderAppearance.TryCreate(model.Data, board: owner * 10 + local)!;
            Assert.Equal((owner, local), (appearance.SelectedBoard.OwnerIndex, appearance.SelectedBoard.LocalIndex));
            ComparePart(expected, appearance.SelectedBoard.Part);
            Assert.Equal(expected.GetProperty("page_with_outfit0_rgba_sha256").GetString(),
                Sha(appearance.BuildPage(texture).ToRgba()));
            boards++;
        }

        Assert.Equal((36, 190), (outfits, boards));
        var defaultAppearance = ZodiacRiderAppearance.TryCreate(model.Data)!;
        Assert.Equal(212, defaultAppearance.ReadSelectedFaces(model).Length);
        texture[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => defaultAppearance.BuildPage(texture));
        model.Data[0xB80] ^= 1;
        Assert.Null(ZodiacRiderAppearance.TryCreate(model.Data));
        Assert.Throws<InvalidDataException>(() => defaultAppearance.ReadSelectedFaces(model));
    }

    [CorpusFact]
    public void AlternatePartAll5844FramesMatchNativeVertexPointerReference()
    {
        using var golden = ReadGolden();
        var expected = golden.RootElement.GetProperty("alternate_pose_reference");
        var model = ZodiacModelBank.Parse(ZodiacCorpus.ReadMember(paths, "modldata.lvc"))[0].Model;
        var pose = ZodiacModelPose.TryCreate(model.Data)!.WithAlternatePart(2);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var bytes = new byte[pose.VertexCount * 24];
        for (var frame = 0; frame < pose.FrameCount; frame++)
        {
            var points = pose.ReadFrameQ30(frame, TestContext.Current.CancellationToken);
            for (var i = 0; i < points.Length; i++)
            {
                BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(i * 24), points[i].X);
                BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(i * 24 + 8), points[i].Y);
                BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(i * 24 + 16), points[i].Z);
            }

            digest.AppendData(bytes);
        }

        Assert.Equal(expected.GetProperty("positions_q30_sha256").GetString(),
            Convert.ToHexStringLower(digest.GetHashAndReset()));
        Assert.Throws<ArgumentOutOfRangeException>(() => pose.WithAlternatePart(1));
    }

    private JsonDocument ReadGolden()
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "ZodiacRiderAppearance.json")));
    }

    private static string Sha(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static void ComparePart(JsonElement expected, ZodiacRiderAppearance.PartBinding actual)
    {
        Assert.Equal(expected.GetProperty("part").GetInt32(), actual.Part);
        Assert.Equal(expected.GetProperty("name").GetString(), actual.Name);
        Assert.Equal(expected.GetProperty("offset").GetInt32(), actual.RecordOffset);
        var art = expected.GetProperty("art");
        var palette = expected.GetProperty("palette");
        Assert.Equal(art.GetProperty("offset").GetInt32(), actual.ArtDescriptorOffset);
        Assert.Equal(art.GetProperty("label_index").GetInt32(), actual.ArtLabelIndex);
        Assert.Equal(art.GetProperty("raw_words")[1].GetInt32(), actual.StoredArtOffset);
        Assert.Equal(palette.GetProperty("offset").GetInt32(), actual.PaletteDescriptorOffset);
        Assert.Equal(palette.GetProperty("label_index").GetInt32(), actual.PaletteLabelIndex);
        Assert.Equal(palette.GetProperty("raw_words")[1].GetInt32(), actual.StoredPaletteOffset);
    }
}