// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>A custom skater that cannot be assembled faithfully from the files given.</summary>
internal sealed class ThpsCreateAssemblyException : Exception
{
    public ThpsCreateAssemblyException()
    {
    }

    public ThpsCreateAssemblyException(string message) : base(message)
    {
    }

    public ThpsCreateAssemblyException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
