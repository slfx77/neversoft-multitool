// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.CLI;

/// <summary>Retains cartridge sources and their nested inputs until a named model export has retired.</summary>
internal static class NdsCartridgeInputs
{
    internal static T Run<T>(Func<List<IAsyncDisposable>, T> action)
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
            var pending = error.Data[MeshExportCliOptions.PendingRetirementDataKey] as IAsyncDisposable ??
                          error.Data[StreamingMediaProcess.RetirementDataKey] as IAsyncDisposable;
            if (pending is not null)
            {
                error.Data[MeshExportCliOptions.PendingRetirementDataKey] =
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
                    failure.Data[MeshExportCliOptions.PendingRetirementDataKey] = owner;
                    throw failure;
                }
            }
        }
    }
}
