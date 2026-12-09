// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks the spline bosses' Bezier sampling against the game's integer weights.</summary>
public sealed class PsxSplineBezierTests
{
    private static readonly Vector3[] Controllers =
    [
        new(1.5f, -2f, 3f), new(10f, 4f, -7f), new(-3f, 22f, 5f), new(17.25f, 8f, 11f),
        new(30f, -6f, 2f), new(41f, 13f, -9f), new(55.5f, 3f, 6.75f)
    ];

    /// <summary>The weights are the game's fixed-point arithmetic at its own steps.</summary>
    [Fact]
    public void WeightsAreTheGamesIntegerArithmetic()
    {
        Assert.Equal((4096, 0, 0, 0), PsxSplineBezier.Weights(0));
        Assert.Equal((0, 0, 0, 4096), PsxSplineBezier.Weights(4096));
        // Doctor Octopus's first and last interior samples, t = 0x1C7 and 8 * 0x1C7.
        Assert.Equal((2876, 1078, 134, 5), PsxSplineBezier.Weights(455));
        Assert.Equal((5, 133, 1079, 2873), PsxSplineBezier.Weights(3640));
        // Scorpion's step is 4096 / 11 with the integer division.
        Assert.Equal(372, PsxSplineBezier.ScorpionStep);
        Assert.Equal((3077, 922, 92, 2), PsxSplineBezier.Weights(372));
        Assert.Equal((3, 92, 930, 3067), PsxSplineBezier.Weights(3720));
    }

    /// <summary>Doctor Octopus has 19 samples that pass exactly through the first, fourth and seventh controller.</summary>
    [Fact]
    public void OckSamplesPassThroughTheFirstFourthAndSeventhController()
    {
        var samples = PsxSplineBezier.OckSamples;

        Assert.Equal(19, samples.Count);
        Assert.Equal(Controllers[0], samples[0].Evaluate(Controllers));
        Assert.Equal(Controllers[3], samples[9].Evaluate(Controllers));
        Assert.Equal(Controllers[6], samples[18].Evaluate(Controllers));
        AssertInteriorWeights(samples, 9);
    }

    /// <summary>Scorpion has 23 samples, S0 to S22, through the same three controllers.</summary>
    [Fact]
    public void ScorpionSamplesPassThroughTheFirstFourthAndSeventhController()
    {
        var samples = PsxSplineBezier.ScorpionSamples;

        Assert.Equal(23, samples.Count);
        Assert.Equal(Controllers[0], samples[0].Evaluate(Controllers));
        Assert.Equal(Controllers[3], samples[11].Evaluate(Controllers));
        Assert.Equal(Controllers[6], samples[22].Evaluate(Controllers));
        AssertInteriorWeights(samples, 11);
    }

    /// <summary>A sample is the fixed blend of its window's four controllers, weights over 4096.</summary>
    [Fact]
    public void ASampleIsAFixedBlendOfItsWindow()
    {
        var sample = PsxSplineBezier.OckSamples[12];
        var expected = (Controllers[3] * sample.W0 + Controllers[4] * sample.W1 + Controllers[5] * sample.W2 +
                        Controllers[6] * sample.W3) / 4096f;

        Assert.Equal(3, sample.FirstController);
        var actual = sample.Evaluate(Controllers);
        Assert.InRange(Vector3.Distance(expected, actual), 0f, 1e-4f);
    }

    private static void AssertInteriorWeights(IReadOnlyList<PsxSplineBezier.Blend> samples, int join)
    {
        for (var index = 0; index < samples.Count; index++)
        {
            var sample = samples[index];
            Assert.Equal(index < join ? 0 : 3, sample.FirstController);
            if (index == 0 || index == join || index == samples.Count - 1)
            {
                Assert.Equal(4096, sample.WeightSum);
                continue;
            }

            // The game's rounding loses at most a few parts in 4096 and never gains.
            Assert.InRange(sample.WeightSum, 4088, 4096);
            Assert.All(new[] { sample.W0, sample.W1, sample.W2, sample.W3 }, static weight => Assert.True(weight >= 0));
        }
    }
}
