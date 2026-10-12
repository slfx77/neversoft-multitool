namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Visits the original CUT placement identifier pattern without retaining the complete plaintext payload.</summary>
internal static class CutPlaintextNameScanner
{
    /// <summary>Matches ASCII identifiers greedily in lengths three through 64 across arbitrary input-read boundaries.</summary>
    /// <param name="input">The borrowed exact plaintext member, positioned at its beginning and left open.</param>
    /// <param name="visit">Receives each original regex-equivalent match in input order.</param>
    /// <exception cref="ArgumentNullException">The input or match callback is null.</exception>
    /// <exception cref="IOException">The original plaintext source cannot supply its admitted bytes.</exception>
    /// <remarks>
    /// A 64-character match starts a new search immediately, including within a longer identifier run. Digits may
    /// continue a match but cannot begin one. Non-ASCII bytes act as ASCII replacement delimiters, as before.
    /// Workspace consists of one 64 KiB read buffer and 64 characters; only emitted candidate strings are allocated.
    /// </remarks>
    internal static void Visit(Stream input, Action<string> visit)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(visit);
        var bytes = new byte[64 * 1024];
        Span<char> candidate = stackalloc char[64];
        var length = 0;
        int count;
        while ((count = input.Read(bytes)) > 0)
        {
            foreach (var value in bytes.AsSpan(0, count))
            {
                if (length == 0)
                {
                    if (IsInitial(value))
                    {
                        candidate[length++] = (char)value;
                    }
                }
                else if (IsInitial(value) || value is >= (byte)'0' and <= (byte)'9')
                {
                    candidate[length++] = (char)value;
                    if (length == candidate.Length)
                    {
                        visit(new string(candidate));
                        length = 0;
                    }
                }
                else
                {
                    if (length >= 3)
                    {
                        visit(new string(candidate[..length]));
                    }
                    length = 0;
                }
            }
        }
        if (length >= 3)
        {
            visit(new string(candidate[..length]));
        }
    }

    /// <summary>Recognizes the unchanged letter-or-underscore start of an ASCII placement identifier.</summary>
    /// <param name="value">One encoded plaintext byte.</param>
    /// <returns>Whether a new regex match may begin at this byte.</returns>
    private static bool IsInitial(byte value) => value is >= (byte)'A' and <= (byte)'Z'
        or >= (byte)'a' and <= (byte)'z' or (byte)'_';
}
