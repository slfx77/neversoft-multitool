using System.Runtime.InteropServices;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core;

public sealed class ExecutablePathLocatorTests
{
    [Fact]
    public void Find_PathDirectoryOrderWins()
    {
        using var scratch = new ScratchDirectory();
        var firstDirectory = scratch.CreateDirectory("first");
        var secondDirectory = scratch.CreateDirectory("second");
        var first = scratch.CreateTool(firstDirectory, "locator-tool.exe");
        var second = scratch.CreateTool(secondDirectory, "locator-tool.exe");

        Assert.Equal(first, Find("locator-tool.exe", JoinPath(firstDirectory, secondDirectory), scratch.Path));
        Assert.Equal(second, Find("locator-tool.exe", JoinPath(secondDirectory, firstDirectory), scratch.Path));
    }

    [Fact]
    public void Find_RelativePathUsesInjectedCurrentDirectory()
    {
        using var scratch = new ScratchDirectory();
        var current = scratch.CreateDirectory("injected current directory");
        var tools = scratch.CreateDirectory("injected current directory/relative tools");
        var expected = scratch.CreateTool(tools, "locator-tool.exe");

        Assert.Equal(expected, Find("locator-tool.exe", "relative tools", current));
        Assert.Equal(expected, Find("locator-tool.exe", Path.Combine(".", "relative tools"), current));
    }

    [Fact]
    public void Find_MissingAndInvalidPathEntriesDoNotHideLaterTool()
    {
        using var scratch = new ScratchDirectory();
        var validDirectory = scratch.CreateDirectory("valid");
        var expected = scratch.CreateTool(validDirectory, "locator-tool.exe");
        var missingDirectory = Path.Combine(scratch.Path, "missing");
        var search = JoinPath(missingDirectory, "invalid\0directory", validDirectory);

        Assert.Equal(expected, Find("locator-tool.exe", search, scratch.Path));
        Assert.Null(Find("absent-tool.exe", search, scratch.Path));
        Assert.False(Directory.Exists(missingDirectory));
    }

    [Fact]
    public void Find_EmptyPathEntryUsesInjectedCurrentDirectory()
    {
        using var scratch = new ScratchDirectory();
        var expected = scratch.CreateTool(scratch.Path, "locator-tool.exe");
        Assert.Equal(expected,
            Find("locator-tool.exe", JoinPath("", Path.Combine(scratch.Path, "missing")), scratch.Path));
        Assert.Equal(expected, Find("locator-tool.exe", null, scratch.Path));
    }

    [Fact]
    public void Find_ExplicitExtensionIsNotExtendedAgain()
    {
        using var scratch = new ScratchDirectory();
        var directory = scratch.CreateDirectory("tools");
        var expected = scratch.CreateTool(directory, "locator-tool.exe");
        scratch.CreateTool(directory, "locator-tool.exe.CMD");

        Assert.Equal(expected, ExecutablePathLocator.Find(
            "locator-tool.exe", directory, ".CMD;.EXE", scratch.Path, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Find_WindowsQuotedAndSpacedPathEntryIsResolved()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows PATH quoting semantics");
        using var scratch = new ScratchDirectory();
        var directory = scratch.CreateDirectory("directory with spaces");
        var expected = scratch.CreateTool(directory, "locator-tool.EXE");

        Assert.Equal(expected, ExecutablePathLocator.Find(
            "locator-tool", "  \"" + directory + "\"  ", ".EXE", scratch.Path, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(".CMD;.EXE", ".CMD")]
    [InlineData(".EXE;.CMD", ".EXE")]
    public void Find_WindowsUsesPathextOrderWithinDirectory(string extensions, string chosen)
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows PATHEXT semantics");
        using var scratch = new ScratchDirectory();
        var directory = scratch.CreateDirectory("tools");
        scratch.CreateTool(directory, "locator-tool.CMD");
        scratch.CreateTool(directory, "locator-tool.EXE");

        Assert.Equal(Path.Combine(directory, "locator-tool" + chosen),
            ExecutablePathLocator.Find("locator-tool", directory, extensions, scratch.Path, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Find_WindowsCurrentDirectoryPrecedesPathEvenForLaterExtension()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows current-directory search precedence");
        using var scratch = new ScratchDirectory();
        var current = scratch.CreateDirectory("current");
        var pathDirectory = scratch.CreateDirectory("path tools");
        var expected = scratch.CreateTool(current, "locator-tool.CMD");
        scratch.CreateTool(pathDirectory, "locator-tool.EXE");

        Assert.Equal(expected, ExecutablePathLocator.Find(
            "locator-tool", pathDirectory, ".EXE;.CMD", current, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Find_WindowsPathDirectoryPrecedesExtensionPreferenceInLaterDirectory()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows PATHEXT search precedence");
        using var scratch = new ScratchDirectory();
        var first = scratch.CreateDirectory("first");
        var second = scratch.CreateDirectory("second");
        var expected = scratch.CreateTool(first, "locator-tool.CMD");
        scratch.CreateTool(second, "locator-tool.EXE");

        Assert.Equal(expected, ExecutablePathLocator.Find(
            "locator-tool", JoinPath(first, second), ".EXE;.CMD", scratch.Path, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void Find_WindowsMissingPathextUsesDefaultOrder(string? extensions)
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows PATHEXT defaults");
        using var scratch = new ScratchDirectory();
        var directory = scratch.CreateDirectory("tools");
        var expected = scratch.CreateTool(directory, "locator-tool.COM");
        scratch.CreateTool(directory, "locator-tool.EXE");

        Assert.Equal(expected, ExecutablePathLocator.Find("locator-tool", directory, extensions, scratch.Path, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Find_UnixSkipsNonExecutableAndDoesNotImplicitlySearchCurrentDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix executable-bit and PATH semantics");
            return;
        }

        using var scratch = new ScratchDirectory();
        var first = scratch.CreateDirectory("first");
        var second = scratch.CreateDirectory("second");
        var nonExecutable = scratch.CreateTool(first, "locator-tool");
        File.SetUnixFileMode(nonExecutable, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var expected = scratch.CreateTool(second, "locator-tool");
        File.SetUnixFileMode(expected, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        scratch.CreateTool(scratch.Path, "locator-tool");

        Assert.Equal(expected, Find("locator-tool", JoinPath(first, second), scratch.Path));
        Assert.Null(Find("locator-tool", first, scratch.Path));
    }

    [Fact]
    public void Find_UnixOwnerWithoutExecuteCannotBorrowOtherUsersExecuteBits()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix caller-credential permission semantics");
            return;
        }

        Assert.SkipWhen(GetRealUserId() == 0, "Root can execute when any execute bit is present");
        using var scratch = new ScratchDirectory();
        var first = scratch.CreateDirectory("owner cannot execute");
        var second = scratch.CreateDirectory("owner can execute");
        var denied = scratch.CreateTool(first, "locator-tool");
        File.SetUnixFileMode(denied, UnixFileMode.UserRead | UnixFileMode.UserWrite
                                                           | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        var expected = scratch.CreateTool(second, "locator-tool");

        Assert.Equal(expected, Find("locator-tool", JoinPath(first, second), scratch.Path));
        Assert.Null(Find("locator-tool", first, scratch.Path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("directory/tool")]
    [InlineData("directory\\tool")]
    [InlineData("../tool")]
    [InlineData("C:\\tool.exe")]
    [InlineData("tool\0name")]
    public void Find_RejectsInvalidExecutableNames(string? name)
    {
        using var scratch = new ScratchDirectory();
        Assert.ThrowsAny<ArgumentException>(() => Find(name!, scratch.Path, scratch.Path));
        Assert.Empty(Directory.GetFileSystemEntries(scratch.Path));
    }

    [Fact]
    public void Find_PreCanceledTokenWinsBeforeInvalidArgumentsOrFilesystemLookup()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var token = cancellation.Token;
        Assert.ThrowsAny<OperationCanceledException>(() => ExecutablePathLocator.Find(null!, null, null, null!, token));
        Assert.ThrowsAny<OperationCanceledException>(() => ExecutablePathLocator.Find("locator-tool", token));
    }

    [Fact]
    public void SfdExecutableLookups_PreCancellationDoesNotDependOnCacheState()
    {
        // Never warm or reset these process-wide caches: cancellation must win
        // whether an unrelated test has already populated them or not.
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => SfdConverter.FindFfmpeg(cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => SfdConverter.FindFfprobe(cancellation.Token));
    }

    private static string? Find(string name, string? searchPath, string currentDirectory)
    {
        return ExecutablePathLocator.Find(name, searchPath, ".EXE;.CMD", currentDirectory);
    }

    private static string JoinPath(params string[] directories)
    {
        return string.Join(Path.PathSeparator, directories);
    }

    [DllImport("libc", EntryPoint = "getuid")]
    private static extern uint GetRealUserId();

    private sealed class ScratchDirectory : IDisposable
    {
        private readonly string _outputRoot;

        public ScratchDirectory()
        {
            for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
                 directory != null;
                 directory = directory.Parent)
            {
                if (!File.Exists(System.IO.Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
                {
                    continue;
                }

                _outputRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(directory.FullName, "TestOutput"));
                Path = System.IO.Path.Combine(_outputRoot, "executable-locator-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path);
                return;
            }

            throw new DirectoryNotFoundException("Could not locate repository TestOutput.");
        }

        public string Path { get; }

        public void Dispose()
        {
            var target = System.IO.Path.GetFullPath(Path);
            Assert.Equal(_outputRoot, System.IO.Path.GetDirectoryName(target));
            Assert.StartsWith("executable-locator-", System.IO.Path.GetFileName(target));
            if (Directory.Exists(target))
            {
                Directory.Delete(target, true);
            }
        }

        public string CreateDirectory(string relative)
        {
            var directory = System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, relative));
            Assert.StartsWith(Path + System.IO.Path.DirectorySeparatorChar, directory);
            Directory.CreateDirectory(directory);
            return directory;
        }

        public string CreateTool(string directory, string name)
        {
            var file = System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, name));
            Assert.StartsWith(Path + System.IO.Path.DirectorySeparatorChar, file);
            // Locator-only fixture, deliberately not a program. Nothing launches it.
            File.WriteAllBytes(file, "synthetic executable locator fixture"u8.ToArray());
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            return file;
        }
    }
}