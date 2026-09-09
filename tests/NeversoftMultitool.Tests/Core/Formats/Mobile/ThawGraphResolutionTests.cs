using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThawGraphResolutionTests
{
    [Fact]
    public void ExternalRoots_PrecedeLocalSlotsAndRetainNullRootPositions()
    {
        var dependency = Parse(ThawGraphFixture.Graph(3, 2, stream =>
        {
            ThawGraphFixture.Node(stream, 13);
            ThawGraphFixture.I32(stream, 101);
            ThawGraphFixture.Compact(stream, 1);
            ThawGraphFixture.Node(stream, 13);
            ThawGraphFixture.I32(stream, 102);
        }), 7, []);
        var graph = Parse(ThawGraphFixture.Graph(5, 1, stream =>
        {
            foreach (var tag in new short[] { 2, 3, 4 })
            {
                ThawGraphFixture.Compact(stream, tag);
            }

            ThawGraphFixture.Node(stream, 13);
            ThawGraphFixture.I32(stream, 202);
            ThawGraphFixture.Compact(stream, 5); // Three external roots, then local node 0.
        }, [0]), 12, [new ThawGraphExternalTable(7, dependency.RootObjects)]);
        Assert.True(graph.Complete);
        Assert.Equal([0, null, 1, 0, 0], graph.Roots);
        Assert.Equal([7, null, 7, null, null], graph.RootMemberIndices);
        Assert.Equal(["external", "external", "external", "new", "local"],
            graph.References.Select(item => item.Scope));
        Assert.Equal([7, 7, 7, null, null], graph.References.Select(item => item.MemberIndex));
        Assert.Equal(202, Assert.Single(graph.Nodes).ScalarValue);
        var table = Assert.Single(graph.ExternalTables);
        Assert.Equal(7, table.MemberIndex);
        Assert.Equal(0, table.FlatRootStart);
        Assert.Equal([new(7, 0), null, new(7, 1)], table.Roots);
        Assert.Equal([101, null, 102, 202, 202], graph.RootObjects.Select(root => root.Node?.ScalarValue));
    }

    [Fact]
    public void CrossMemberPaletteVariants_PreserveSourceSnapshotsAndExactTemplateOwner()
    {
        var dependency = Parse(ThawGraphFixture.Images(), 19, []);
        var sourcePng = dependency.Nodes[0].Png!.ToArray();
        var graph = Parse(ThawGraphFixture.Graph(1, 2, stream =>
        {
            ThawGraphFixture.Node(stream, 7);
            ThawGraphFixture.Compact(stream, 2);
            ThawGraphFixture.Compact(stream, 0);
            ThawGraphFixture.Compact(stream, 2);
            stream.Write(dependency.Nodes[1].Bytes!);
        }, [0]), 25, [new ThawGraphExternalTable(19, dependency.RootObjects)]);
        var node = graph.Nodes[0];
        Assert.Equal(19, node.TemplateMemberIndex);
        Assert.Equal(0, node.TemplateNode);
        Assert.Null(node.PaletteMemberIndex);
        Assert.Equal(1, node.PaletteNode);
        Assert.Equal(dependency.Nodes[0].Pixels, node.Pixels);
        Assert.Equal(sourcePng, dependency.Nodes[0].Png);
        Assert.Null(node.RetainedTemplate); // Native variants do not themselves retain a template.
    }

    [Fact]
    public void NativeObjectFields_PreserveExternalMemberAndLocalAllocationSlot()
    {
        var dependency = Parse(ThawGraphFixture.Graph(1, 1, stream =>
        {
            ThawGraphFixture.Node(stream, 11);
            ThawGraphFixture.Compact(stream, 1);
            for (short index = 0; index < 8; index++)
            {
                ThawGraphFixture.Compact(stream, index);
            }
        }), 3, []);
        var graph = Parse(ThawGraphFixture.Graph(1, 1, stream =>
        {
            ThawGraphFixture.Node(stream, 10);
            ThawGraphFixture.Compact(stream, 2);
            ThawGraphFixture.Compact(stream, 1);
        }, [0]), 4, [new ThawGraphExternalTable(3, dependency.RootObjects)]);
        var field = graph.Nodes[0].NativeFields[0];
        Assert.Equal("s.m", field.Name);
        Assert.Equal(3, field.MemberIndex);
        Assert.Equal(0, field.NodeIndex);
        Assert.Null(graph.Nodes[0].NativeFields[1].MemberIndex);
    }

    [Theory]
    [InlineData("table-count")]
    [InlineData("forward-local")]
    [InlineData("past-end")]
    public void InconsistentTableOrReferenceBoundaries_AreRejected(string error)
    {
        var dependency = Parse(ThawGraphFixture.Graph(1, 1, stream =>
        {
            ThawGraphFixture.Node(stream, 13);
            ThawGraphFixture.I32(stream, 1);
        }), 3, []);
        var raw = ThawGraphFixture.Graph(1, 0, stream =>
            ThawGraphFixture.Compact(stream, error == "past-end" ? (short)300 : (short)3), [0]);
        ThawGraphExternalTable[] tables =
            error == "table-count" ? [] : [new ThawGraphExternalTable(3, dependency.RootObjects)];
        Assert.Throws<InvalidDataException>(() => Parse(raw, 4, tables));
    }

    [Fact]
    public void UnknownLoaderClass_DoesNotGuessAResourceMap()
    {
        Assert.Throws<NotSupportedException>(() =>
            ThawGraphBundleFile.Parse(ThawGraphFixture.Bundle(ThawGraphFixture.Images()), [0, 1, 2], token: TestContext.Current.CancellationToken));
    }

    private static ThawGraphFile Parse(byte[] bytes, int member, IReadOnlyList<ThawGraphExternalTable> tables)
    {
        return ThawGraphFile.ParseResolved(bytes, member, tables, 1_000_000, 1_000_000, 1_000_000);
    }
}