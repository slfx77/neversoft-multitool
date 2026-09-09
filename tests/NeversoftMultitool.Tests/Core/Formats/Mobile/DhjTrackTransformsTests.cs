using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class DhjTrackTransformsTests(TestPaths paths)
{
    [Fact]
    public void NativeQuadrantsWrapAndCellOriginIsExplicit()
    {
        Assert.Equal(0, DhjTrackTransforms.Sine(0));
        Assert.Equal(4096, DhjTrackTransforms.Sine(1024));
        Assert.Equal(0, DhjTrackTransforms.Sine(2048));
        Assert.Equal(-4096, DhjTrackTransforms.Sine(3072));
        Assert.Equal(-4096, DhjTrackTransforms.Sine(-1024));
        Assert.Equal(4096, DhjTrackTransforms.Sine(5120));
        var placement = new DhjTrackFile.Placement(0, 0, 0, new DhjTrackFile.Vector(1, 2, 3),
            new DhjTrackFile.Vector(0, 1024, 0), null);
        var matrix = DhjTrackTransforms.Build(new DhjTrackFile.Pair(3, 4), placement, new DhjTrackFile.Pair(2, 2));
        Assert.Equal(new Vector3(4097, 2, 8195), matrix.Translation);
        Assert.Equal(new Vector3(0, 0, -1), Vector3.TransformNormal(Vector3.UnitX, matrix));
    }

    [Fact]
    public void EveryStoredWorldMatrixMatchesIndependentFixedPointReference()
    {
        using var golden =
            JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "DhjTrackTransforms.json")));
        var count = 0;
        foreach (var track in golden.RootElement.GetProperty("tracks").EnumerateArray())
        {
            foreach (var cell in track.GetProperty("cells").EnumerateArray())
            {
                foreach (var item in cell.GetProperty("models").EnumerateArray())
                {
                    var xy = cell.GetProperty("xy");
                    var placement = new DhjTrackFile.Placement(item.GetProperty("offset").GetInt32(), 0, 0,
                        V(item.GetProperty("translation")), V(item.GetProperty("rotationRaw")), null);
                    var matrix = DhjTrackTransforms.Build(new DhjTrackFile.Pair(xy[0].GetInt32(), xy[1].GetInt32()), placement);
                    var basis = item.GetProperty("basisFixed12");
                    var p = item.GetProperty("worldTranslation");
                    Assert.Equal(new Matrix4x4(
                        F(0, 0), F(1, 0), F(2, 0), 0, F(0, 1), F(1, 1), F(2, 1), 0,
                        F(0, 2), F(1, 2), F(2, 2), 0, p[0].GetInt32(), p[1].GetInt32(), p[2].GetInt32(), 1), matrix);
                    count++;

                    float F(int row, int col)
                    {
                        return basis[row][col].GetInt32() / 4096f;
                    }
                }
            }
        }

        Assert.Equal(1118, count);
        Assert.Equal(159, golden.RootElement.GetProperty("distinctRotations").GetArrayLength());
    }

    private static DhjTrackFile.Vector V(JsonElement value)
    {
        return new DhjTrackFile.Vector(value[0].GetInt32(), value[1].GetInt32(), value[2].GetInt32());
    }
}