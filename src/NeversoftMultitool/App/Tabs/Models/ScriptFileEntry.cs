using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool;

/// <summary>Preserves the source and per-item export failure for either supported script presentation.</summary>
public abstract class ScriptFileEntry : BaseFileEntry
{
    private string _exportError = "";

    /// <summary>The original leaf name displayed in the script table.</summary>
    public required string FileName { get; init; }

    /// <summary>The original display path used by the collision-safe output planner.</summary>
    public required string FilePath { get; init; }

    /// <summary>The original file or archive occurrence retained by browsing and accepted exports.</summary>
    public required AssetSource Source { get; init; }

    /// <summary>The source-qualified original occurrence, independent of row ordering or duplicate names.</summary>
    public required AssetReference Reference { get; init; }

    /// <summary>The captured original byte extent, or null when the source did not supply one.</summary>
    public long? ByteLength { get; init; }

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
