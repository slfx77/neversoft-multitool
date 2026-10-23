// SPDX-License-Identifier: 0BSD

using System.Collections;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Supplies one protected source and a controlled mutation at the final publication check.</summary>
/// <param name="source">The protected source whose original bytes must survive.</param>
/// <param name="beforeFinalCheck">Runs after staging and before the source list's second enumeration yields its path.</param>
internal sealed class SourceSafeOutputTestSources(string source, Action beforeFinalCheck) : IReadOnlyList<string?>
{
    /// <summary>Gets actual source checks without intercepting stage creation or publication.</summary>
    internal int Enumerations { get; private set; }

    /// <summary>Gets the sole source entry count.</summary>
    public int Count => 1;

    /// <summary>Gets the original source path.</summary>
    /// <param name="index">Only zero identifies the source.</param>
    /// <exception cref="ArgumentOutOfRangeException">The index does not identify the sole source.</exception>
    public string? this[int index] => index == 0 ? source : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>Performs the controlled final-check mutation and yields the original source path.</summary>
    /// <returns>The original one-entry source list.</returns>
    public IEnumerator<string?> GetEnumerator()
    {
        Enumerations++;
        if (Enumerations == 2)
        {
            beforeFinalCheck();
        }
        yield return source;
    }

    /// <summary>Uses the same controlled source enumeration through the nongeneric interface.</summary>
    /// <returns>The one-entry source enumerator.</returns>
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
