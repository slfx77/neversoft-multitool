using System.Globalization;
using System.Text;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>Retains the existing TRG detail syntax independently of display language.</summary>
internal static class ScriptDocumentFormatting
{
    /// <summary>Formats a command name and its optional quoted string and scalar arguments.</summary>
    /// <param name="command">The parsed command.</param>
    /// <returns>The existing one-line command syntax.</returns>
    internal static string Command(TrgCommand command)
    {
        if (command.Args is not { Count: > 0 })
        {
            return command.Name;
        }

        var arguments = string.Join(", ", command.Args.Select(argument =>
            argument is string text ? $"\"{text}\"" : Scalar(argument)));
        return $"{command.Name}({arguments})";
    }

    /// <summary>Formats an operation and optional scalar or tuple-like array value.</summary>
    /// <param name="operation">The parsed bytecode operation.</param>
    /// <returns>The existing opcode, name and value layout.</returns>
    internal static string Operation(TrgScriptOp operation)
    {
        if (operation.Value is null)
        {
            return $"{operation.Opcode}  {operation.Name}";
        }

        var value = operation.Value is object[] values
            ? string.Join(", ", values.Select(Scalar))
            : Scalar(operation.Value);
        return $"{operation.Opcode}  {operation.Name}  {value}";
    }

    /// <summary>Wraps raw hex at the existing sixteen-byte display width without dropping a trailing fragment.</summary>
    /// <param name="hex">The parser's original raw hex string.</param>
    /// <param name="cancellationToken">Cancels between display rows.</param>
    /// <returns>The original characters with platform line endings between 32-character rows.</returns>
    internal static string Hex(string hex, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        for (var index = 0; index < hex.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (index > 0)
            {
                text.AppendLine();
            }

            var count = Math.Min(32, hex.Length - index);
            text.Append(hex.AsSpan(index, count));
            index += count;
        }

        return text.ToString();
    }

    /// <summary>Formats numeric parser values without changing strings or introducing display-language syntax.</summary>
    /// <param name="value">The optional parsed argument.</param>
    /// <returns>Invariant scalar text, with empty text for a null argument.</returns>
    private static string Scalar(object? value) => value is IFormattable scalar
        ? scalar.ToString(null, CultureInfo.InvariantCulture)
        : value?.ToString() ?? string.Empty;
}
