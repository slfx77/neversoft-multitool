namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Owns only a bounded synthetic JAR test directory beneath the repository's TestOutput.</summary>
internal sealed class RetainedJarFixture : IDisposable
{
    private readonly string _outputRoot;

    /// <summary>Creates an isolated directory without consulting game files or original archives.</summary>
    internal RetainedJarFixture()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }
        if (repository is null)
        {
            throw new DirectoryNotFoundException("Cannot locate the NeversoftMultitool test checkout.");
        }
        _outputRoot = Path.Combine(repository.FullName, "TestOutput");
        Root = Path.Combine(_outputRoot, "nmt-retained-jar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    /// <summary>The exclusively owned directory containing this case's inputs and outputs.</summary>
    internal string Root { get; }

    /// <summary>Removes only this instance's verified directory after source and job retirement.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(Root, _outputRoot, "nmt-retained-jar-");
}
