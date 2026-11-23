// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.Text.Json;

namespace NeversoftMultitool.Tests.CLI;

[Collection(nameof(AudioBatchCommandTests))]
public sealed class PsxTexturedBankCommandTests(TestPaths paths)
{
    [CorpusFact]
    public async Task RetailItemsInfoCountsOriginalPointsAndReportsThePaletteForEachImage()
    {
        using var json = await InvokeJson(1, "mesh", "info", RetailItems(), "--json");
        var info = json.RootElement;
        MeshInfoCommandTests.AssertMaterialPreparation(info, "nmt.psx.indexed-texels");
        Assert.Equal(215, info.GetProperty("vertices").GetInt32());
        Assert.Equal(209, info.GetProperty("faces").GetInt32());

        // Image headers in the original select the name hash and CLUT independently of their file order.
        (string Name, int Width, int Height, int Palette)[] expected =
        [
            ("tex_1757D377", 128, 64, 5), ("tex_8B602E4D", 128, 64, 6),
            ("tex_F97A70BA", 64, 32, 2), ("tex_510F9C38", 64, 32, 3),
            ("tex_60C93969", 64, 32, 4), ("tex_E3DFDAE2", 12, 12, 1)
        ];
        var images = info.GetProperty("textures");
        Assert.Equal(expected.Length, images.GetArrayLength());
        for (var i = 0; i < expected.Length; i++)
        {
            var image = images[i];
            Assert.Equal(expected[i].Name, image.GetProperty("name").GetString());
            Assert.Equal(expected[i].Width, image.GetProperty("width").GetInt32());
            Assert.Equal(expected[i].Height, image.GetProperty("height").GetInt32());
            Assert.Equal(expected[i].Palette, image.GetProperty("paletteIndex").GetInt32());
            Assert.Equal("Indexed", image.GetProperty("channels").GetString());
            Assert.Equal(4d, image.GetProperty("bitsPerPixel").GetDouble());
        }
    }

    [CorpusFact]
    public async Task RetailItemsDumpBindsTheAuthoredImageAndPreservesEachQuadCornersTexel()
    {
        using var json = await InvokeJson(0, "mesh", "dump", RetailItems());
        var document = json.RootElement.GetProperty("document");
        var mesh = Assert.Single(document.GetProperty("meshes").EnumerateArray(),
            item => item.GetProperty("name").GetString() == "mesh_6F0F6B9F");
        var draw = mesh.GetProperty("primitives")[0];
        var material = document.GetProperty("materials")[draw.GetProperty("materialIndex").GetInt32()];
        var image = document.GetProperty("images")[material.GetProperty("texture").GetProperty("imageIndex").GetInt32()];
        Assert.Equal("tex_F97A70BA", image.GetProperty("name").GetString());

        // Original packet 0x1984 references texture-name slot 1 (physical image 2, 64 x 32).
        // Its four point slots have distinct texel coordinates, independent of the draw corner order.
        var texels = new Dictionary<int, (int U, int V)> { [3] = (5, 6), [2] = (18, 1), [0] = (31, 15), [1] = (31, 0) };
        var faces = draw.GetProperty("faces");
        Assert.Equal(4, faces.GetProperty("faceSizes")[0].GetInt32());
        var points = draw.GetProperty("pointIndices").GetProperty("values");
        foreach (var corner in faces.GetProperty("cornerIndices").EnumerateArray().Take(4))
        {
            var index = corner.GetInt32();
            Assert.True(texels.Remove(points[index].GetInt32(), out var texel));
            var uv = draw.GetProperty("vertices")[index].GetProperty("texCoord");
            Assert.Equal((texel.U + 0.5f) / 64, uv[0].GetSingle());
            Assert.Equal((texel.V + 0.5f) / 32, uv[1].GetSingle());
        }
        Assert.Empty(texels);
    }

    private string RetailItems()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "THPS1 originals are unavailable.");
        var file = Path.Combine(paths.SampleBuildsDir, "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "CD", "items.psx");
        Assert.SkipWhen(!File.Exists(file), "The original THPS1 CD/items.psx is unavailable.");
        return file;
    }

    private static async Task<JsonDocument> InvokeJson(int expectedExitCode, params string[] args)
    {
        var parsed = Program.BuildRootCommand().Parse(args);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        Assert.Equal(expectedExitCode, code);
        Assert.Empty(error.ToString());
        return JsonDocument.Parse(output.ToString());
    }
}
