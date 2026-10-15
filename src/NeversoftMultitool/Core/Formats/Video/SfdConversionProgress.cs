// SPDX-License-Identifier: 0BSD

using System.Globalization;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Reads the existing FFmpeg timestamp progress from borrowed diagnostic chunks with fixed storage.</summary>
/// <remarks>One serialized process owns this parser. It retains only a sixteen-character rolling window and
/// the first timestamp match on the current line. CR, LF and CRLF have the same reporting boundaries as
/// StreamReader.ReadLine; a final unterminated line is reported only at actual diagnostic EOF.</remarks>
internal sealed class SfdConversionProgress
{
    private const int MatchLength = 16;
    private readonly char[] _window = new char[MatchLength];
    private readonly double _totalSeconds;
    private readonly IProgress<double>? _progress;
    private int _windowCount;
    private int _next;
    private bool _hasMatch;

    /// <summary>Retains the existing duration and inline observer without introducing another playback clock.</summary>
    /// <param name="totalSeconds">Original duration; nonpositive values disable reporting, as in the former reader.</param>
    /// <param name="progress">Borrowed progress observer; null disables reporting without disabling cancellation.</param>
    internal SfdConversionProgress(double totalSeconds, IProgress<double>? progress)
    {
        _totalSeconds = totalSeconds;
        _progress = progress;
    }

    /// <summary>Consumes a borrowed chunk without retaining its memory or allocating for individual characters.</summary>
    /// <param name="chunk">Diagnostic characters, valid only during this synchronous callback.</param>
    /// <param name="cancellationToken">Shared's callback token, checked before and throughout consumption.</param>
    /// <returns>Completed consumption, with any inline observer failure propagated to the process owner.</returns>
    /// <exception cref="OperationCanceledException">Consumption is canceled with the original callback token.</exception>
    /// <exception cref="FormatException">A regex-compatible Unicode digit pair cannot be parsed by the existing invariant numeric policy.</exception>
    /// <remarks>Observer exceptions propagate unchanged at the line delimiter. Only the first occurrence of
    /// time=(\d{2}):(\d{2}):(\d{2})\.(\d{2}) is retained, including matches followed by extra digits.</remarks>
    internal ValueTask ConsumeAsync(ReadOnlyMemory<char> chunk, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_progress is null || _totalSeconds <= 0)
        {
            return ValueTask.CompletedTask;
        }

        foreach (var character in chunk.Span)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (character is '\r' or '\n')
            {
                CompleteLine();
            }
            else if (!_hasMatch)
            {
                _window[_next] = character;
                _next = (_next + 1) % MatchLength;
                _windowCount = Math.Min(_windowCount + 1, MatchLength);
                _hasMatch = _windowCount == MatchLength && IsTimestamp();
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.CompletedTask;
    }

    /// <summary>Reports the current unterminated line only after Shared observes actual diagnostic EOF.</summary>
    /// <param name="cancellationToken">Shared's callback token, checked before final reporting.</param>
    /// <returns>Completed parser retirement; this callback owns no process, stream or input lifetime.</returns>
    /// <exception cref="OperationCanceledException">EOF completion is canceled with the original callback token.</exception>
    /// <exception cref="FormatException">A retained Unicode digit pair fails the original invariant numeric policy.</exception>
    /// <remarks>Observer failures propagate unchanged. Repeated completion does not repeat a delivered line.</remarks>
    internal ValueTask CompleteAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CompleteLine();
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.CompletedTask;
    }

    /// <summary>Checks the fixed window against the former case-sensitive timestamp pattern.</summary>
    /// <returns>Whether all literal separators and Unicode decimal digit positions match.</returns>
    private bool IsTimestamp()
        => At(0) == 't' && At(1) == 'i' && At(2) == 'm' && At(3) == 'e' && At(4) == '='
           && char.IsDigit(At(5)) && char.IsDigit(At(6)) && At(7) == ':'
           && char.IsDigit(At(8)) && char.IsDigit(At(9)) && At(10) == ':'
           && char.IsDigit(At(11)) && char.IsDigit(At(12)) && At(13) == '.'
           && char.IsDigit(At(14)) && char.IsDigit(At(15));

    /// <summary>Reads one character relative to the oldest character in the full circular window.</summary>
    /// <param name="index">The fixed pattern position, from zero through fifteen.</param>
    /// <returns>The diagnostic character at that position.</returns>
    private char At(int index) => _window[(_next + index) % MatchLength];

    /// <summary>Resets a consumed line and reports its first parsed timestamp using the existing arithmetic.</summary>
    /// <remarks>Parsing occurs only at a delimiter or EOF, preserving the former numeric-error boundary.
    /// The state resets before invoking the borrowed observer, so observer failure cannot repeat that line.</remarks>
    private void CompleteLine()
    {
        double? fraction = null;
        if (_hasMatch)
        {
            Span<char> match = stackalloc char[MatchLength];
            for (var index = 0; index < match.Length; index++)
            {
                match[index] = At(index);
            }
            var currentSeconds =
                double.Parse(match.Slice(5, 2), CultureInfo.InvariantCulture) * 3600 +
                double.Parse(match.Slice(8, 2), CultureInfo.InvariantCulture) * 60 +
                double.Parse(match.Slice(11, 2), CultureInfo.InvariantCulture) +
                double.Parse(match.Slice(14, 2), CultureInfo.InvariantCulture) / 100.0;
            fraction = Math.Min(currentSeconds / _totalSeconds, 1.0);
        }
        _windowCount = 0;
        _next = 0;
        _hasMatch = false;
        if (fraction.HasValue)
        {
            _progress!.Report(fraction.Value);
        }
    }
}
