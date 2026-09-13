namespace NeversoftMultitool.Core;

/// <summary>
///     Preserves the application comparer API while delegating natural ordering to Shared Core.
/// </summary>
internal sealed class NaturalStringComparer : IComparer<string?>
{
    /// <summary>Creates the application facade for the shared immutable comparer.</summary>
    private NaturalStringComparer()
    {
    }

    /// <summary>Gets the application facade with the existing natural-ordering contract.</summary>
    public static NaturalStringComparer OrdinalIgnoreCase { get; } = new();

    /// <summary>Compares two display strings with the single shared implementation.</summary>
    /// <param name="left">The first display string, or null.</param>
    /// <param name="right">The second display string, or null.</param>
    /// <returns>The shared comparer result, unchanged.</returns>
    public int Compare(string? left, string? right) =>
        Slfx77.Multitool.Core.Presentation.NaturalStringComparer.OrdinalIgnoreCase.Compare(left, right);
}
