namespace NeversoftMultitool.Tests.Helpers;

public sealed class TestDirectoryCleanupTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnexpectedParentOrName_LeavesTheDirectoryUntouched(bool wrongParent)
    {
        var parent = Path.GetTempPath();
        var root = Path.Combine(parent, "cleanup-guard-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var sentinel = Path.Combine(root, "keep.txt");
        File.WriteAllText(sentinel, "unchanged");
        try
        {
            var expectedParent = wrongParent ? Path.Combine(parent, "different-parent") : parent;
            var expectedPrefix = wrongParent ? "cleanup-guard-test-" : "different-prefix-";
            Assert.Throws<InvalidOperationException>(() =>
                TestDirectoryCleanup.Delete(root, expectedParent, expectedPrefix));
            Assert.Equal("unchanged", File.ReadAllText(sentinel));
        }
        finally
        {
            TestDirectoryCleanup.Delete(root, parent, "cleanup-guard-test-");
        }
    }

    [Fact]
    public void ExpectedDirectory_DeletesItsNestedContents()
    {
        var parent = Path.GetTempPath();
        var root = Path.Combine(parent, "cleanup-guard-test-" + Guid.NewGuid().ToString("N"));
        var child = Path.Combine(root, "child");
        Directory.CreateDirectory(child);
        File.WriteAllText(Path.Combine(child, "content.txt"), "temporary");

        TestDirectoryCleanup.Delete(root, parent, "cleanup-guard-test-");

        Assert.False(Directory.Exists(root));
    }
}
