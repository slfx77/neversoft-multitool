using System.Globalization;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ddm;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Trg;
using NeversoftMultitool.Core.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     THPS2X retains the PS1 TRG/layout ownership graph next to its replacement
///     Xbox DDM geometry. These tests pin the exact BackgroundCreate join that
///     keeps the sky camera-locked instead of exporting it at dead bank
///     coordinates.
/// </summary>
public sealed class DdmSkyCompositionTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 2X (2001-11-3, Xbox - Final)";

    [Fact]
    public void Classify_ExactRegistrationsCarryLayerOrderAnchorAndBackdrop()
    {
        var farName = "far_sky";
        var nearName = "near_sky";
        var farHash = QbKey.Hash(farName);
        var nearHash = QbKey.Hash(nearName);
        var bank = new DdmFile
        {
            Objects = [CreateTriangle(farName), CreateTriangle(nearName), CreateTriangle("ground")]
        };
        var trg = new TrgFile
        {
            Nodes =
            [
                new TrgNode
                {
                    Position = new TrgPosition
                    {
                        RawX = 4096,
                        RawY = 8192,
                        RawZ = -4096
                    },
                    Commands =
                    [
                        Background(farHash),
                        Background(nearHash),
                        new TrgCommand { Opcode = 0xCA, Args = [(ushort)0x12, (ushort)0x3456] }
                    ]
                }
            ]
        };

        var result = Assert.IsType<DdmSkyClassifier.Result>(DdmSkyClassifier.Classify(bank, trg));

        Assert.Equal([0, 1], result.ObjectIndices.Order());
        Assert.Equal(0, result.LayerOrder[0]);
        Assert.Equal(1, result.LayerOrder[1]);
        Assert.Equal(0x123456u, result.SkyColor);
        Assert.Equal(new Vector3(-4096f, -8192f, -4096f), result.AnchorTransform.Translation);
    }

    [Fact]
    public void Classify_AmbiguousDdmHashDeclinesTheWholeSky()
    {
        const string duplicateName = "same_sky";
        var bank = new DdmFile
        {
            Objects = [CreateTriangle(duplicateName), CreateTriangle(duplicateName)]
        };
        var trg = new TrgFile
        {
            Nodes =
            [
                new TrgNode
                {
                    Commands = [Background(QbKey.Hash(duplicateName))]
                }
            ]
        };

        Assert.Null(DdmSkyClassifier.Classify(bank, trg));
    }

    [Fact]
    public void PopulatePlacedLevel_RepeatedSkyPlacementEmitsOneTaggedCameraLockedNode()
    {
        const string skyName = "authored_sky";
        const string groundName = "ground";
        var skyHash = QbKey.Hash(skyName);
        var groundHash = QbKey.Hash(groundName);
        var bank = new DdmFile
        {
            Objects = [CreateTriangle(skyName), CreateTriangle(groundName)]
        };
        var layout = new PsxLayoutFile
        {
            MeshNameHashes = [skyHash, groundHash],
            Objects =
            [
                new PsxLayoutObject { MeshIndex = 0, RawX = 40_960 },
                new PsxLayoutObject { MeshIndex = 0, RawX = 81_920 },
                new PsxLayoutObject { MeshIndex = 1, RawX = 12_288 }
            ]
        };
        var trg = new TrgFile
        {
            Nodes =
            [
                new TrgNode
                {
                    Position = new TrgPosition { RawX = 4096, RawY = -8192, RawZ = 12_288 },
                    Commands = [Background(skyHash)]
                }
            ]
        };
        var sky = Assert.IsType<DdmSkyClassifier.Result>(DdmSkyClassifier.Classify(bank, trg));
        var document = new ModelDocument
        {
            Name = "ddm_sky",
            SourceKind = ModelSourceKind.DdmPlacedLevel
        };

        DdmGeometryWriter.PopulateDdmPlacedLevel(
            document,
            new DdmFile { Objects = [] },
            null,
            bank,
            layout,
            null,
            objectSky: sky);

        var skyNode = Assert.Single(document.Nodes, static node =>
            node.Name.StartsWith("sky__", StringComparison.Ordinal));
        Assert.Equal(new Vector3(-4096f, 8192f, 12_288f), skyNode.Transform.Translation);
        Assert.Single(document.Nodes, static node => node.Name.Contains(groundName));

        var skyMesh = document.Meshes[Assert.IsType<int>(skyNode.MeshIndex)];
        Assert.StartsWith("sky__", skyMesh.Name, StringComparison.Ordinal);
        var metadata = Assert.Single(skyMesh.Primitives
            .SelectMany(static primitive => primitive.NativeMetadata)
            .OfType<PsxSkyRenderMetadata>());
        Assert.Equal(0, metadata.LayerIndex);
    }

    [CorpusFact]
    public void CompleteThps2xLevelFamily_EveryBackgroundRegistrationResolvesExactly()
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "Sample/Builds is not available");
        var buildRoot = Path.Combine(paths.SampleBuildsDir!, Build);
        Assert.SkipWhen(!Directory.Exists(buildRoot), "THPS2X final build is not available");

        var allFiles = Directory.EnumerateFiles(buildRoot, "*", SearchOption.AllDirectories)
            .ToDictionary(Path.GetFullPath, StringComparer.OrdinalIgnoreCase);
        var ddmFiles = allFiles.Values
            .Where(static path => path.EndsWith(".ddm", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var levelCount = 0;
        var levelsWithSky = 0;
        var registrationCommands = 0;
        var uniqueSkyObjects = 0;

        foreach (var levelDdmPath in ddmFiles)
        {
            var directory = Path.GetDirectoryName(levelDdmPath)!;
            var stem = Path.GetFileNameWithoutExtension(levelDdmPath);
            if (!allFiles.TryGetValue(Path.GetFullPath(Path.Combine(directory, stem + "_t.trg")),
                    out var trgPath)
                || !allFiles.TryGetValue(Path.GetFullPath(Path.Combine(directory, stem + "_o.ddm")),
                    out var objectDdmPath))
            {
                continue;
            }

            levelCount++;
            var trg = TrgFile.Parse(trgPath);
            var registrations = PsxSkyDomeClassifier.CollectBackgroundRegistrations(
                trg, out _);
            registrationCommands += trg.Nodes.Sum(static node =>
                node.Commands?.Count(static command => command.Opcode == 0xAB) ?? 0);

            var bank = DdmFile.Parse(objectDdmPath);
            var sky = DdmSkyClassifier.Classify(bank, trg);
            if (registrations.Count == 0)
            {
                Assert.Null(sky);
                continue;
            }

            levelsWithSky++;
            var resolved = Assert.IsType<DdmSkyClassifier.Result>(sky);
            Assert.Equal(registrations.Count, resolved.ObjectIndices.Count);
            uniqueSkyObjects += resolved.ObjectIndices.Count;
            Assert.All(resolved.ObjectIndices, objectIndex =>
            {
                var name = bank.Objects[objectIndex].Name;
                Assert.True(
                    name.Contains("sky", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("background", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("bak", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("neb", StringComparison.OrdinalIgnoreCase),
                    $"TRG background resolved to unexpected object {stem}/{name}");
            });
        }

        Assert.Equal(24, levelCount);
        Assert.Equal(20, levelsWithSky);
        Assert.Equal(500, registrationCommands);
        Assert.Equal(25, uniqueSkyObjects);
    }

    [CorpusFact]
    public void Skhvn_EndToEndExportTagsAllSixOrderedSkyLayers()
    {
        var path = paths.FindSampleFile(Build, "skhvn.DDM");
        Assert.SkipWhen(path == null, "THPS2X skhvn.DDM is not available");

        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = Path.GetFileName(path),
            OutputStem = "skhvn",
            SourceKind = ModelSourceKind.Ddm,
            HasPlacedPsxCompanion = true
        });

        var skyMeshes = document.Meshes
            .Where(static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal))
            .ToArray();
        // One authored layer has two draw-order passes, so six registered
        // objects legitimately become seven render meshes/nodes.
        Assert.Equal(7, skyMeshes.Length);
        Assert.Equal(
            [0, 1, 2, 3, 4, 5],
            skyMeshes.SelectMany(static mesh => mesh.Primitives)
                .SelectMany(static primitive => primitive.NativeMetadata)
                .OfType<PsxSkyRenderMetadata>()
                .Select(static metadata => metadata.LayerIndex)
                .Distinct()
                .Order());
        Assert.Equal(7, document.Nodes.Count(static node =>
            node.Name.StartsWith("sky__", StringComparison.Ordinal)));
        Assert.Single(document.NativeMetadata.OfType<PsxSkyBackdropMetadata>());

        var trg = TrgFile.Parse(Path.Combine(Path.GetDirectoryName(path)!, "skhvn_t.trg"));
        var anchor = trg.Nodes.First(static node =>
            node.Commands?.Any(static command => command.Opcode == 0xAB) == true).Position!;
        var expectedAnchor = new Vector3(-anchor.RawX, -anchor.RawY, anchor.RawZ);
        Assert.All(document.Nodes.Where(static node =>
                node.Name.StartsWith("sky__", StringComparison.Ordinal)),
            node => Assert.Equal(expectedAnchor, node.Transform.Translation));
    }

    [Fact]
    public void ExplicitModelBank_ExcludesLibraryHomesAndRetainsInstancesRotationAndSky()
    {
        var bank = new DdmFile { Objects = [CreateTriangle("box"), CreateTriangle("unused"), CreateTriangle("sky")] };
        var layout = new PsxLayoutFile
        {
            MeshNameHashes = [QbKey.Hash("box"), QbKey.Hash("unused"), QbKey.Hash("sky")],
            Objects = [new PsxLayoutObject { MeshIndex = 0, RawX = -20_480_000 },
                new PsxLayoutObject { MeshIndex = 1, RawX = -24_576_000 },
                new PsxLayoutObject { MeshIndex = 2, RawX = -28_672_000 }]
        };
        var first = Platform(113, "box", 100, 200, 300, 1024);
        var second = Platform(114, "box", 400, 500, 600, 0);
        var trigger = ModelBankTrigger(first, second,
            new TrgNode { Index = 99, Position = new TrgPosition { RawX = 12 }, Commands = [Background(QbKey.Hash("sky"))] });
        var sky = Assert.IsType<DdmSkyClassifier.Result>(DdmSkyClassifier.Classify(bank, trigger));
        var document = new ModelDocument { Name = "placed", SourceKind = ModelSourceKind.DdmPlacedLevel };

        DdmGeometryWriter.PopulateDdmPlacedLevel(document, new DdmFile { Objects = [] }, null,
            bank, layout, null, objectSky: sky, objectTrigger: trigger, objectBankName: "sample_o");

        Assert.Equal(3, document.Nodes.Count);
        Assert.Equal(2, document.Meshes.Count);
        var firstNode = Assert.Single(document.Nodes, static node => node.Name == "objects_box_initial_trg_0113");
        var secondNode = Assert.Single(document.Nodes, static node => node.Name == "objects_box_initial_trg_0114");
        Assert.Equal(firstNode.MeshIndex, secondNode.MeshIndex);
        Assert.Equal(new Vector3(-100, -200, 300), firstNode.Transform.Translation);
        Assert.Equal(new Vector3(-400, -500, 600), secondNode.Transform.Translation);
        Assert.True(Vector3.Distance(-Vector3.UnitZ,
            Vector3.TransformNormal(-Vector3.UnitX, firstNode.Transform)) < 0.00001f);
        Assert.DoesNotContain(document.Nodes, static node => node.Name.Contains("unused", StringComparison.Ordinal));
        Assert.Single(document.Nodes, static node => node.Name.StartsWith("sky__", StringComparison.Ordinal));
    }

    [Fact]
    public void DefaultRestart_OnlyCreationPulsesReachModelsAndRetainStateIdentity()
    {
        var initial = Platform(10, "box", 1, 2, 3, 0);
        var reachable = Platform(11, "box", 4, 5, 6, 0);
        reachable.BaddyFlags = [0, 2];
        var killed = Platform(12, "absent", 7, 8, 9, 0);
        killed.BaddyFlags = [0, 2];
        var otherRestart = Platform(13, "absent", 10, 11, 12, 0);
        otherRestart.BaddyFlags = [0, 2];
        var unreachable = Platform(14, "absent", 13, 14, 15, 0);
        unreachable.BaddyFlags = [0, 2];
        var trigger = ModelBankTrigger(initial, reachable, killed, otherRestart, unreachable,
            new TrgNode { Index = 20, TypeId = 8, Name = "chosen", Links = [30, 31], Commands = [new TrgCommand { Opcode = 3 }] },
            new TrgNode { Index = 21, TypeId = 8, Name = "other", Links = [13], Commands = [new TrgCommand { Opcode = 3 }] },
            PulsePoint(30, 11, 32), PulsePoint(32, 30),
            new TrgNode { Index = 31, TypeId = 6, Links = [12], Commands = [new TrgCommand { Opcode = 12 }] });
        // Every one-player AUTOEXEC runs in order; the last SetRestart wins.
        trigger.Nodes[0].Commands!.Add(new TrgCommand { Opcode = 0x8C, Args = ["other"] });
        trigger.Nodes[0].Commands!.Add(new TrgCommand { Opcode = 0x8C, Args = ["chosen"] });
        trigger.Nodes[0].Commands!.Add(new TrgCommand { Opcode = 0xB2, Args = ["other"] });
        var document = new ModelDocument { Name = "placed", SourceKind = ModelSourceKind.DdmPlacedLevel };

        DdmGeometryWriter.PopulateDdmPlacedLevel(document, new DdmFile { Objects = [] }, null,
            new DdmFile { Objects = [CreateTriangle("box")] }, null, null,
            objectTrigger: trigger, objectBankName: "sample_o");

        Assert.Equal(2, document.Nodes.Count);
        Assert.Single(document.Nodes, static node => node.Name == "objects_box_initial_trg_0010");
        var created = Assert.Single(document.Nodes, static node => node.Name == "objects_box_restart_0020_chosen_trg_0011");
        Assert.Equal(new Vector3(-4, -5, 6), created.Transform.Translation);
        Assert.Single(document.Meshes);
    }

    [Theory]
    [InlineData("missing-model")]
    [InlineData("conditional")]
    [InlineData("pulse-count")]
    [InlineData("missing-link")]
    [InlineData("script-pulse")]
    [InlineData("missing-restart")]
    [InlineData("mixed-commands")]
    [InlineData("unknown-intermediate")]
    [InlineData("bank-switch")]
    [InlineData("bank-retirement")]
    [InlineData("bank-clear")]
    public void DefaultRestart_UnresolvedReachableCreationRefuses(string failure)
    {
        var target = Platform(11, failure == "missing-model" ? "absent" : "box", 1, 2, 3, 0);
        target.BaddyFlags = [0, 2];
        var point = PulsePoint(30, failure == "missing-link" ? 999 : 11);
        if (failure == "conditional")
        {
            point.Commands!.Insert(0, new TrgCommand { Opcode = 0x94, Args = [(ushort)1] });
        }
        else if (failure == "pulse-count")
        {
            point.Commands!.Insert(0, new TrgCommand { Opcode = 0x86, Args = [(ushort)2] });
        }
        else if (failure == "script-pulse")
        {
            target.Script!.Add(new TrgScriptOp { Opcode = "0x42B4" });
        }
        else if (failure == "mixed-commands")
        {
            point.Commands!.Add(new TrgCommand { Opcode = 12 });
        }
        else if (failure == "unknown-intermediate")
        {
            point = new TrgNode { Index = 30, TypeId = 1000, Links = [11] };
        }
        else if (failure is "bank-switch" or "bank-retirement" or "bank-clear")
        {
            point.Commands!.Insert(0, new TrgCommand
            {
                Opcode = failure switch { "bank-switch" => 0x8E, "bank-retirement" => 0x7F, _ => 0x6E },
                Args = ["other_o"]
            });
        }
        var trigger = ModelBankTrigger(target, point,
            new TrgNode { Index = 20, TypeId = 8, Name = "chosen", Links = [30], Commands = [new TrgCommand { Opcode = 3 }] });
        trigger.Nodes[0].Commands!.Add(new TrgCommand { Opcode = 0x8C, Args = [failure == "missing-restart" ? "absent" : "chosen"] });
        var document = new ModelDocument { Name = "placed", SourceKind = ModelSourceKind.DdmPlacedLevel };

        Assert.Throws<NotSupportedException>(() => DdmGeometryWriter.PopulateDdmPlacedLevel(document,
            new DdmFile { Objects = [] }, null, new DdmFile { Objects = [CreateTriangle("box")] }, null, null,
            objectTrigger: trigger, objectBankName: "sample_o"));
        Assert.Empty(document.Nodes);
    }

    [Theory]
    [InlineData("malformed")]
    [InlineData("missing-angles")]
    [InlineData("conditional")]
    [InlineData("missing-model")]
    [InlineData("manipob")]
    public void ExplicitModelBank_UninterpretedPlacementsRefusePrototypeFallback(string failure)
    {
        var bank = new DdmFile { Objects = [CreateTriangle("box")] };
        var node = Platform(12, "box", 1, 2, 3, 0);
        if (failure == "malformed")
        {
            node.RawHex = "0100";
        }
        else if (failure == "missing-angles")
        {
            node.Angles = null;
        }
        else if (failure == "conditional")
        {
            node.Script!.Insert(0, new TrgScriptOp { Opcode = "0x4117" });
        }
        else if (failure == "missing-model")
        {
            node.Script![0].Value = QbKey.Hash("missing");
        }
        else
        {
            node.SubType = 401;
            node.ModelChecksum = QbKey.Hash("box");
        }
        var document = new ModelDocument { Name = "placed", SourceKind = ModelSourceKind.DdmPlacedLevel };

        Assert.Throws<NotSupportedException>(() => DdmGeometryWriter.PopulateDdmPlacedLevel(document,
            new DdmFile { Objects = [] }, null, bank, null, null,
            objectTrigger: ModelBankTrigger(node), objectBankName: "sample_o"));
        Assert.Empty(document.Nodes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplicitNoBank_DoesNotInventLibraryGeometryOrDiscardRegisteredSky(bool hasSky)
    {
        var bank = new DdmFile { Objects = [CreateTriangle("sky")] };
        var trigger = new TrgFile
        {
            Nodes = [new TrgNode { TypeId = 4, Commands = [] }]
        };
        if (hasSky)
        {
            trigger.Nodes.Add(new TrgNode { Position = new TrgPosition(), Commands = [Background(QbKey.Hash("sky"))] });
        }
        var sky = DdmSkyClassifier.Classify(bank, trigger);
        var document = new ModelDocument { Name = "placed", SourceKind = ModelSourceKind.DdmPlacedLevel };
        void Populate() => DdmGeometryWriter.PopulateDdmPlacedLevel(document,
            new DdmFile { Objects = [] }, null, bank, null, null,
            objectSky: sky, objectTrigger: trigger, objectBankName: "sample_o");

        if (hasSky)
        {
            Assert.Throws<NotSupportedException>(Populate);
        }
        else
        {
            Populate();
        }
        Assert.Empty(document.Nodes);
    }

    [CorpusFact]
    public void Warehouse_OriginalModelBankPlacesThirtyPropsWithoutLibraryHomes()
    {
        var path = paths.FindSampleFile(Build, "skware.DDM");
        Assert.SkipWhen(path == null, "THPS2X Warehouse originals are not available");
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path), FileName = Path.GetFileName(path), OutputStem = "skware",
            SourceKind = ModelSourceKind.Ddm, HasPlacedPsxCompanion = true
        });

        var instances = document.Nodes.Where(static node => node.Name.StartsWith("objects_", StringComparison.Ordinal)).ToArray();
        Assert.Equal(30, instances.Length);
        Assert.Equal(6, instances.Count(static node => node.Name.StartsWith("objects_Obj_SkWare_Barrier01_", StringComparison.Ordinal)));
        Assert.Equal(24, instances.Count(static node => node.Name.StartsWith("objects_Obj_Box_", StringComparison.Ordinal)));
        Assert.All(instances, static node => Assert.Contains("_restart_0074_Re_Start_Skate_trg_", node.Name, StringComparison.Ordinal));
        Assert.Equal(2, instances.Select(static node => node.MeshIndex).Distinct().Count());
        Assert.All(instances, static node => Assert.InRange(node.Transform.Translation.X, -10_100, -2_100));
        var barrier = Assert.Single(instances, static node => node.Name.EndsWith("_trg_0113", StringComparison.Ordinal));
        Assert.Equal(new Vector3(-3138, 81, 10922), barrier.Transform.Translation);
        var authoredYaw = 3243d * (2d * Math.PI / 4096d);
        Assert.InRange(Math.Abs(barrier.Transform.M11 - Math.Cos(authoredYaw)), 0d, 0.000001d);
        Assert.InRange(Math.Abs(barrier.Transform.M13 - Math.Sin(authoredYaw)), 0d, 0.000001d);
        var original = Assert.IsType<DdmPlacedLevelNativeSource>(document.NativeSource);
        Assert.Equal(path, original.LevelDdmPath);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(path)!, "skware_o.ddm"), original.ObjectsDdmPath, ignoreCase: true);
    }

    [CorpusFact]
    public void Vans_OriginalLevelBuildingsAndExplicitSkyRemainPresent()
    {
        var path = paths.FindSampleFile(Build, "skvans.DDM");
        Assert.SkipWhen(path == null, "THPS2X Vans originals are not available");
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path), FileName = Path.GetFileName(path), OutputStem = "skvans",
            SourceKind = ModelSourceKind.Ddm, HasPlacedPsxCompanion = true
        });

        // Independent original DDM table / PSX layout records: the JOW prefix spans
        // more than the detached structures. Slots 0..8 are the nine buildings/tanks;
        // four later slots are distinct authored graffiti, not duplicate placements.
        (string Name, int Slot, Vector3 Translation)[] authored =
        [
            ("SkVans_JOW_Build01", 0, new Vector3(8137, 1020, 1219)),
            ("SkVans_JOW_Tank01", 1, new Vector3(-10190, 1020, 1071)),
            ("SkVans_JOW_Build02", 2, new Vector3(1, 1020, 7291)),
            ("SkVans_JOW_Tank03", 3, new Vector3(4346, 1020, 8327)),
            ("SkVans_JOW_Tank04", 4, new Vector3(-4289, 1020, 8327)),
            ("SkVans_JOW_Build03", 5, new Vector3(6691, 1020, -6267)),
            ("SkVans_JOW_Build04", 6, new Vector3(1629, 1020, -8123)),
            ("SkVans_JOW_Tank05", 7, new Vector3(-5890, 1020, -7352)),
            ("SkVans_JOW_Build05", 8, new Vector3(-8364, 1020, -2813)),
            ("SkVans_JOW_Graffiti02", 106, new Vector3(-5425, 605, 2255)),
            ("SkVans_JOW_Graffiti03", 107, new Vector3(5432, 611, 3176)),
            ("SkVans_JOW_Graffiti04", 108, new Vector3(-5431, 710, -3076)),
            ("SkVans_JOW_Graffiti01", 218, new Vector3(5430, 587, 497))
        ];
        Assert.Equal(authored.Select(static item => $"level_{item.Name}_{item.Slot:D4}").Order(),
            document.Nodes.Where(static node => node.Name.StartsWith("level_SkVans_JOW_", StringComparison.Ordinal))
                .Select(static node => node.Name).Order());
        foreach (var item in authored)
        {
            var node = Assert.Single(document.Nodes, node => node.Name == $"level_{item.Name}_{item.Slot:D4}");
            Assert.Equal(item.Name, document.Meshes[Assert.IsType<int>(node.MeshIndex)].Name);
            Assert.Equal(Matrix4x4.CreateTranslation(item.Translation), node.Transform);
        }
        var skyNode = Assert.Single(document.Nodes, static node => node.Name.StartsWith("sky__", StringComparison.Ordinal));
        var sky = document.Meshes[Assert.IsType<int>(skyNode.MeshIndex)];
        Assert.Equal(6, sky.Primitives.Count);
        Assert.All(sky.Primitives, static primitive => Assert.Single(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
    }

    private static TrgFile ModelBankTrigger(params TrgNode[] instances) => new()
    {
        Nodes = [new TrgNode { TypeId = 4, Commands = [new TrgCommand { Opcode = 0x8E, Args = ["sample_o"] }] }, .. instances]
    };

    private static TrgNode Platform(int index, string name, int x, int y, int z, short yaw) => new()
    {
        Index = index, TypeId = 1, SubType = 402, BaddyFlags = [1, 2],
        Position = new TrgPosition { RawX = x, RawY = y, RawZ = z },
        Angles = new TrgAngles { RawY = yaw },
        Script = [new TrgScriptOp { Opcode = "0x212F", Value = QbKey.Hash(name) }]
    };

    private static TrgNode PulsePoint(int index, params int[] links) => new()
    {
        Index = index, TypeId = 6, Links = [.. links],
        Commands = [new TrgCommand { Opcode = 0x86, Args = [(ushort)1] }, new TrgCommand { Opcode = 3 }]
    };

    private static TrgCommand Background(uint checksum)
    {
        return new TrgCommand
        {
            Opcode = 0xAB,
            Args = ["0x" + checksum.ToString("X8", CultureInfo.InvariantCulture)]
        };
    }

    private static DdmObject CreateTriangle(string name)
    {
        return new DdmObject
        {
            Name = name,
            Checksum = QbKey.Hash(name),
            Materials =
            [
                new DdmMaterial
                {
                    Name = "material",
                    TextureName = "No_Texture_Map",
                    DiffuseR = 255,
                    DiffuseG = 255,
                    DiffuseB = 255,
                    DiffuseA = 255
                }
            ],
            Vertices =
            [
                new DdmVertex(0, 0, 0, 0, 0, 1, 255, 255, 255, 255, 0, 0),
                new DdmVertex(1, 0, 0, 0, 0, 1, 255, 255, 255, 255, 1, 0),
                new DdmVertex(0, 1, 0, 0, 0, 1, 255, 255, 255, 255, 0, 1)
            ],
            Indices = [0, 1, 2],
            Splits = [new DdmSplit(0, 0, 3)]
        };
    }
}
