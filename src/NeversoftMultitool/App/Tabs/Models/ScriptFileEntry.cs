using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool;

/// <summary>Preserves the source and per-item export failure for either supported script presentation.</summary>
public abstract class ScriptFileEntry : BaseFileEntry
{
    private string _exportError = "";

    /// <summary>The original leaf name displayed in the script table.</summary>
    public required string FileName { get; init; }

    /// <summary>The original display path used by the collision-safe output planner.</summary>
    public required string FilePath { get; init; }

    /// <summary>The file or buffered archive occurrence retained by an accepted export.</summary>
    public required AssetSource Source { get; init; }

    /// <summary>The last export failure, cleared when a new export begins.</summary>
    public string ExportError
    {
        get => _exportError;
        set
        {
            _exportError = value;
            OnPropertyChanged();
        }
    }

    /// <summary>The existing script processing label.</summary>
    protected override string ProcessingVerb => "Exporting...";
}
