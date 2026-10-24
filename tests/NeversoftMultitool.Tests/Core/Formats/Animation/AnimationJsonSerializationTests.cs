using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

/// <summary>Independent wire contracts for the animation inspection serializers used by the trimmed CLI.</summary>
public sealed class AnimationJsonSerializationTests
{
    /// <summary>Zero-valued nullable fields, omitted nulls, escaping and raw unknown payloads retain their exact output.</summary>
    [Fact]
    public void CustomKeysRetainLiteralPropertyOrderFormattingAndNullPolicy()
    {
        var animation = new SkaAnimation
        {
            Version = 0x28,
            Flags = 0,
            Duration = 2,
            BoneTracks = [],
            CustomKeys =
            [
                new SkaCustomKey
                {
                    Timestamp = 30, Type = 1, Size = 16, Payload = [0, 0, 0, 0], Fov = 0
                },
                new SkaCustomKey
                {
                    Timestamp = 90, Type = 99, Size = 16, Payload = [0, 255, 16, 128]
                }
            ]
        };
        const string expected = """
            {
              "schema": "neversoft.ska.customKeys",
              "schemaVersion": 1,
              "source": "camera-\u00E9.ska",
              "durationSeconds": 2,
              "keys": [
                {
                  "timestamp": 30,
                  "type": 1,
                  "name": "changeFocalLength",
                  "size": 16,
                  "fov": 0
                },
                {
                  "timestamp": 90,
                  "type": 99,
                  "name": "unknown",
                  "size": 16,
                  "payloadHex": "00FF1080"
                }
              ]
            }
            """;

        Assert.Equal(expected.ReplaceLineEndings(Environment.NewLine),
            SkaCustomKeyJsonExporter.Serialize("folder/camera-é.ska", animation));
    }

    /// <summary>The complete nested schema preserves raw frames, both quaternion conventions and absent parent names.</summary>
    [Fact]
    public void IntermediateRetainsLiteralNestedArraysAndRawFrames()
    {
        var animation = CreateIntermediate(2);
        const string expected = """
            {
              "schema": "neversoft.ska.intermediate",
              "schemaVersion": 1,
              "source": "authoring.ska",
              "fileVersion": 3,
              "flags": "0x40000000",
              "durationSeconds": 2,
              "timebaseHz": 60,
              "skeletonChecksum": "0x10203040",
              "boneCount": 1,
              "rotationKeyCount": 1,
              "translationKeyCount": 1,
              "customKeyCount": 0,
              "bones": [
                {
                  "index": 0,
                  "nameChecksum": "0xBDF7F843",
                  "name": "CreateFromStructure",
                  "parentChecksum": "0x00000000",
                  "flipChecksum": "0x00000000",
                  "rotationKeys": [
                    {
                      "frame": 45,
                      "timeSeconds": 0.75,
                      "sourceQuaternionXyzw": [
                        0,
                        0.5,
                        0,
                        1
                      ],
                      "engineQuaternionXyzw": [
                        0,
                        -0.5,
                        0,
                        1
                      ]
                    }
                  ],
                  "translationKeys": [
                    {
                      "frame": 90,
                      "timeSeconds": 1.5,
                      "translation": [
                        -1.25,
                        0,
                        3.5
                      ]
                    }
                  ]
                }
              ]
            }
            """;

        Assert.Equal(expected.ReplaceLineEndings(Environment.NewLine),
            SkaIntermediateJsonExporter.Serialize("folder/authoring.ska", animation));
    }

    /// <summary>Recursive children and unsigned source fields remain present with the exact declared inspection order.</summary>
    [Fact]
    public void FrontendRetainsLiteralRecursiveNodesAndUnsignedValues()
    {
        var animation = new Thps2XFrontendAnim
        {
            Version = 1, Duration = 1.25f, SerializedSize = 256, NodeCount = 2, KeyCount = 1,
            Roots =
            [
                new Thps2XFrontendAnimNode
                {
                    SerializedOffset = 16, SerializedSize = 240, Name = "screen", ClosingName = "screen",
                    BaseValues = [1, -2.5f, 0], RawUnknown32 = uint.MaxValue,
                    Keys =
                    [
                        new Thps2XFrontendAnimKey
                        {
                            SerializedOffset = 80, Values = [0, 1.25f, -3.5f],
                            RawUnknown16 = ushort.MaxValue, TrailingValue = 0.5f
                        }
                    ],
                    Children =
                    [
                        new Thps2XFrontendAnimNode
                        {
                            SerializedOffset = 160, SerializedSize = 96, Name = "label", ClosingName = "label",
                            BaseValues = [], RawUnknown32 = 0, Keys = [], Children = []
                        }
                    ]
                }
            ]
        };
        const string expected = """
            {
              "schema": "neversoft.thps2x.frontendAnim",
              "schemaVersion": 1,
              "source": "menu.ANIM",
              "formatVersion": 1,
              "duration": 1.25,
              "serializedSize": 256,
              "rootCount": 1,
              "nodeCount": 2,
              "keyCount": 1,
              "roots": [
                {
                  "serializedOffset": 16,
                  "serializedSize": 240,
                  "name": "screen",
                  "baseValues": [
                    1,
                    -2.5,
                    0
                  ],
                  "rawUnknown32": 4294967295,
                  "keys": [
                    {
                      "serializedOffset": 80,
                      "values": [
                        0,
                        1.25,
                        -3.5
                      ],
                      "rawUnknown16": 65535,
                      "trailingValue": 0.5
                    }
                  ],
                  "children": [
                    {
                      "serializedOffset": 160,
                      "serializedSize": 96,
                      "name": "label",
                      "baseValues": [],
                      "rawUnknown32": 0,
                      "keys": [],
                      "children": [],
                      "closingName": "label"
                    }
                  ],
                  "closingName": "screen"
                }
              ]
            }
            """;

        Assert.Equal(expected.ReplaceLineEndings(Environment.NewLine),
            Thps2XFrontendAnimJsonExporter.Serialize("folder/menu.ANIM", animation));
    }

    /// <summary>Generated metadata does not admit non-finite JSON numbers rejected by the original serializers.</summary>
    /// <param name="format">The inspection serializer to exercise.</param>
    [Theory]
    [InlineData("custom")]
    [InlineData("intermediate")]
    [InlineData("frontend")]
    public void NonFiniteDurationRetainsArgumentFailure(string format)
    {
        Assert.Throws<ArgumentException>(() =>
        {
            _ = format switch
            {
                "custom" => SkaCustomKeyJsonExporter.Serialize("bad.ska", new SkaAnimation
                {
                    Version = 0x28, Flags = 0, Duration = float.NaN, BoneTracks = []
                }),
                "intermediate" => SkaIntermediateJsonExporter.Serialize("bad.ska", CreateIntermediate(float.NaN)),
                "frontend" => Thps2XFrontendAnimJsonExporter.Serialize("bad.ANIM", new Thps2XFrontendAnim
                {
                    Version = 1, Duration = float.NaN, SerializedSize = 16, NodeCount = 0, KeyCount = 0, Roots = []
                }),
                _ => throw new InvalidOperationException("Unknown fixture format.")
            };
        });
    }

    /// <summary>Supplies one literal shaped authoring track without relying on exporter-generated expected data.</summary>
    /// <param name="duration">The exact duration passed to JSON serialization.</param>
    /// <returns>A complete one-bone intermediate animation and its independent raw-frame metadata.</returns>
    private static SkaAnimation CreateIntermediate(float duration)
    {
        return new SkaAnimation
        {
            Version = 3, Flags = 1u << 30, Duration = duration,
            BoneTracks =
            [
                new SkaBoneTrack
                {
                    BoneIndex = 0,
                    RotationKeys = [new SkaRotationKey(0.75f, new Quaternion(0, -0.5f, 0, 1))],
                    TranslationKeys = [new SkaTranslationKey(1.5f, new Vector3(-1.25f, 0, 3.5f))]
                }
            ],
            IntermediateMetadata = new SkaIntermediateMetadata
            {
                SkeletonChecksum = 0x10203040,
                BoneNameChecksums = [0xBDF7F843], ParentNameChecksums = [0], FlipNameChecksums = [0],
                RotationFrames = [[45]], TranslationFrames = [[90]],
                SourceRotations = [[new Vector4(0, 0.5f, 0, 1)]]
            }
        };
    }
}
