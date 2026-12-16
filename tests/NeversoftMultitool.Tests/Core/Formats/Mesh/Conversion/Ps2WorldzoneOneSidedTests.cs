// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2WorldzoneOneSidedTests(TestPaths paths)
{
    [Theory]
    [InlineData(0x20u, 0u)]
    [InlineData(0u, 0x20u)]
    public void AddPs2StripPrimitive_FacesWhereTheConsoleDrawsIt(uint third, uint fourth)
    {
        Ps2Vertex[] corners = [At(0, 0, 0, 0x8000), At(0, 0, 10, 0x8000), At(10, 0, 0, third), At(10, 0, 10, fourth)];
        var mesh = new ModelMesh { Name = "road" };

        var road = Ps2SceneGeometryWriter.AddPs2StripPrimitive(mesh, "strip", 0, corners, false, null, false, false, showsOneSide: true);

        Assert.NotNull(road);
        Assert.Equal(6, road.Indices.Length);
        for (var last = 2; last < 4; last++)
        {
            var triangle = road.Indices.Skip((last - 2) * 3).Take(3).Select(index => road.Vertices[index].Position).ToArray();
            var front = Vector3.Normalize(Vector3.Cross(triangle[1] - triangle[0], triangle[2] - triangle[0]));
            var middle = (triangle[0] + triangle[1] + triangle[2]) / 3;

            Assert.False(IsHiddenFrom(middle + front * 50, last));
            Assert.True(IsHiddenFrom(middle - front * 50, last));
        }

        // What the view of a level does, which is measured on the console.
        bool IsHiddenFrom(Vector3 eye, int last)
        {
            var forward = eye.Y > 0 ? -Vector3.UnitY : Vector3.UnitY;
            var right = Vector3.UnitX;
            var up = Vector3.Cross(right, forward);
            Vector3 Seen(int corner)
            {
                var place = corners[corner].Position - eye;
                return new Vector3(Vector3.Dot(place, right), Vector3.Dot(place, up), Vector3.Dot(place, forward));
            }

            return ThawWorldzoneKickCulling.Reject(Seen(last - 2), Seen(last - 1), Seen(last), 1, corners[last].SourcePositionW);
        }
    }

    [Theory]
    [InlineData(0x3C, true, 0x20u, true)]
    [InlineData(0x3C, false, 0x20u, false)]
    [InlineData(0x3E, true, 0x20u, false)] // drawn by another program
    [InlineData(0x3C, true, 0x40u, false)] // a flag of unknown meaning
    public void ShowsOneSide_NeedsTheSwitchAndAKnownFlag(int program, bool isSwitched, uint flag, bool expected)
    {
        var surface = new Ps2GeomLeaf
        {
            Vertices = [At(0, 0, 0, 0x8000), At(0, 0, 10, 0x8000), At(10, 0, 0, flag)],
            SourceGsContext = new Ps2GeomGsContext { DrawDispatch = program, DrawSingleSided = isSwitched }
        };

        Assert.Equal(expected, Ps2GeomRenderSemantics.ShowsOneSide(surface));
    }

    [CorpusFact]
    public void PopulatePs2Worldzone_TurnsTheStreetsOfDowntownUp()
    {
        var path = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "z_dt.pak.ps2");
        Assert.SkipWhen(path is null, "American Wasteland for PS2 is not available");
        var document = new ModelDocument { Name = "z_dt" };
        Ps2WorldzoneGeometryWriter.PopulatePs2Worldzone(document, File.ReadAllBytes(path), "z_dt.pak.ps2", null, null, null, null, null,
            WorldzoneTimeOfDay.All, 1f);

        float up = 0, down = 0;
        var surfaces = 0;
        foreach (var mesh in document.Meshes)
        {
            foreach (var part in mesh.Primitives.Where(part => !document.Materials[part.MaterialIndex].DoubleSided))
            {
                surfaces++;
                for (var i = 0; i < part.Indices.Length; i += 3)
                {
                    var corner = part.Vertices[part.Indices[i]].Position;
                    var area = Vector3.Cross(part.Vertices[part.Indices[i + 1]].Position - corner, part.Vertices[part.Indices[i + 2]].Position - corner).Y;
                    (up, down) = (up + Math.Max(area, 0), down + Math.Max(-area, 0));
                }
            }
        }

        // The rest are the ceilings below the streets.
        Assert.InRange(surfaces, 700, 900);
        Assert.True(up > 3 * down, $"{up} up, {down} down");
    }

    private static Ps2Vertex At(float x, float y, float z, uint flags) =>
        new(new Vector3(x, y, z), Vector3.Zero, 128, 128, 128, 128, 0, 0, false, true, false, (flags & 0x8000) != 0) { SourcePositionW = flags };
}
