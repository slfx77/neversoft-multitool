using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.CLI;

public static partial class GbcTerrainCommand
{
    private static IReadOnlyList<Level> BuildThps2Profiles(byte[] rom, ExportPlan plan, int? selected,
        CancellationToken token)
    {
        var catalog = GbcThps2HeightProfiles.Load(rom, token);
        var result = new List<Level>();
        foreach (var level in catalog.Levels.Where(value => selected is null || value.GlobalLevel == selected))
        {
            token.ThrowIfCancellationRequested();
            var bindings = new List<Binding>
            {
                Bind("globalSelection", level.Selection), Bind("root", level.Root),
                Bind("followingRecordPointer", level.BoundaryPointer), Bind("followingCountedRecord", level.FollowingRecord),
                Bind("oppositeDirectionPointer", level.OppositeDirectionPointer),
                Bind("cameraScriptPointer", level.CameraScriptPointer), Bind("cameraScript", level.CameraScript),
                Bind("cameraCommand", level.CameraCommand), Bind("consumer", catalog.Consumer),
                Bind("wrapper", catalog.Wrapper), Bind("mapper", catalog.Mapper),
                Bind("boundaryConsumer", catalog.BoundaryConsumer), Bind("cameraConsumer", catalog.CameraConsumer),
                Bind("stageScriptSelector", catalog.StageScriptSelector), Bind("cameraCommandDispatch", catalog.CameraCommandDispatch)
            };
            var table = plan.Words(0, Source(level.Data), level.WordCount, 1,
                "index = canonical world X, 0..wordCount-1. Values are raw u16 words. The native doubled 16-bit input aliases bit 15; foreign following records are not height data. Camera limits do not define this table's extent.");
            result.Add(new Level(level.GlobalLevel, "heightProfile", null,
                "The original 2E71 helper takes world X directly. Its 2E64 wrapper adds object X and camera X modulo 65536. Only the independently bounded prefix is exported; no clamping, rendered-background alignment or collision response is inferred.",
                level.Selector, null, null, bindings.AsReadOnly(), [table]));
        }
        return result.AsReadOnly();

        SourceRecord Source(GbcThps2HeightProfiles.Source source) =>
            plan.Source(source.Bank, source.Address, source.Bytes, source.Sha256);
        Binding Bind(string role, GbcThps2HeightProfiles.Source source) => new(role, Source(source));
    }
}
