// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.CLI;

/// <summary>Retains cartridge sources and their nested inputs until the export has retired.</summary>
internal static class NdsCartridgeInputs
{
    internal static ArchiveEntry FindOccurrence(ArchiveAssetBackend container, string path, IStringCatalog catalog,
        CancellationToken token)
    {
        ArchiveEntry? match = null;
        foreach (var entry in container.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.FullName.Replace('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (match is not null)
            {
                throw new InvalidDataException(catalog.Format("CLI.Nds.EntryAmbiguous", path));
            }
            match = entry;
        }
        return match ?? throw new FileNotFoundException(catalog.Format("CLI.Nds.EntryMissing", path));
    }

    internal static T Run<T>(Func<List<IAsyncDisposable>, T> action,
        string pendingRetirementDataKey = MeshExportCliOptions.PendingRetirementDataKey)
    {
        var inputs = new List<IAsyncDisposable>();
        Exception? original = null;
        try
        {
            return action(inputs);
        }
        catch (Exception error)
        {
            original = error;
            var pending = error.Data[pendingRetirementDataKey] as IAsyncDisposable ??
                          error.Data[StreamingMediaProcess.RetirementDataKey] as IAsyncDisposable ??
                          AssetInputRetirement.GetRetirement(error, "NdsCartridgeInputs.AdmissionRetirement",
                              [["SeekableInputSnapshot.InputRetirement"]], []);
            if (pending is not null)
            {
                error.Data[pendingRetirementDataKey] =
                    new MediaInputOwner([pending, .. inputs.AsEnumerable().Reverse()]);
                inputs.Clear();
            }
            throw;
        }
        finally
        {
            if (inputs.Count > 0)
            {
                var owner = new MediaInputOwner(inputs.AsEnumerable().Reverse().ToArray());
                try
                {
                    AssetInputRetirement.RetireOwner(owner);
                }
                catch (Exception cleanup)
                {
                    var failure = original is null ? cleanup : new AggregateException(original, cleanup);
                    failure.Data[pendingRetirementDataKey] = owner;
                    throw failure;
                }
            }
        }
    }
}
