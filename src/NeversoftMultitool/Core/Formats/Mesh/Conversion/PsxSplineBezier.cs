// SPDX-License-Identifier: 0BSD

using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The cubic Bezier sampler Spider-Man's spline bosses run over a chain of seven controllers every tick (final:
///     Doctor Octopus 0x80104D40, Monster Ock 0x80114894, Scorpion 0x80126D90, at the overlay bases of the reading in
///     staging-splines/findings.txt section 3).
/// </summary>
/// <remarks>
///     <para>
///         The chain is read as two windows, controllers one to four and four to seven, so the curve passes through the
///         first, fourth and seventh controller and the other four are handles. A window of n samples takes t = 0, step,
///         2 step and so on in 1.12 fixed point; its first and last sample are exactly the window's end controllers, and
///         the second window's first sample overwrites the first window's last, which is the same point.
///     </para>
///     <para>
///         Each weight is the game's integer arithmetic: with u = 4096 - t, B0 = ((u u &gt;&gt; 12) u) &gt;&gt; 12,
///         B1 = ((u u &gt;&gt; 12) 3 t) &gt;&gt; 12, B2 = ((u 3 t &gt;&gt; 12) t) &gt;&gt; 12 and
///         B3 = ((t t &gt;&gt; 12) t) &gt;&gt; 12, and the GTE sums B0 P0 + B1 P1 + B2 P2 + B3 P3 without a shift. A
///         sample is therefore a fixed blend of at most four controller origins, the weights divided by 4096 as the game
///         reads its result. An interior sample's weights sum to 4090 to 4094 of 4096; the remainder falls on the
///         document origin. Doctor Octopus measures his controllers from his object position, which is that origin;
///         Scorpion measures them from the world origin, which equals it while he stands there.
///     </para>
/// </remarks>
internal static class PsxSplineBezier
{
    /// <summary>Doctor Octopus's samples per window (both Ock overlays).</summary>
    internal const int OckSamplesPerWindow = 10;

    /// <summary>Doctor Octopus's step in t, the immediate 0x1C7 stored at obj+0x3D0 by 0x80103374.</summary>
    internal const int OckStep = 0x1C7;

    /// <summary>Scorpion's samples per window.</summary>
    internal const int ScorpionSamplesPerWindow = 12;

    /// <summary>Scorpion's step in t, 0x1000 / (n - 1) with the integer division of 0x80126D90.</summary>
    internal const int ScorpionStep = 0x1000 / (ScorpionSamplesPerWindow - 1);

    /// <summary>The fixed-point one of t and of every weight.</summary>
    internal const int One = 0x1000;

    /// <summary>The 19 samples of a Doctor Octopus tentacle.</summary>
    internal static IReadOnlyList<Blend> OckSamples { get; } = Samples(OckSamplesPerWindow, OckStep);

    /// <summary>The 23 samples S0 to S22 of Scorpion's tail.</summary>
    internal static IReadOnlyList<Blend> ScorpionSamples { get; } = Samples(ScorpionSamplesPerWindow, ScorpionStep);

    /// <summary>The game's four weights at one t.</summary>
    /// <param name="t">The curve parameter in 1.12 fixed point, 0 to 4096.</param>
    /// <returns>B0 to B3 in 1.12 fixed point.</returns>
    internal static (int B0, int B1, int B2, int B3) Weights(int t)
    {
        var u = One - t;
        return (
            ((u * u >> 12) * u) >> 12,
            ((u * u >> 12) * 3 * t) >> 12,
            ((u * 3 * t >> 12) * t) >> 12,
            ((t * t >> 12) * t) >> 12);
    }

    /// <summary>Builds the samples of both windows of a seven-controller chain.</summary>
    /// <param name="perWindow">The samples per window, n.</param>
    /// <param name="step">The step in t between interior samples.</param>
    /// <returns>2n - 1 samples, the shared one counted once.</returns>
    internal static Blend[] Samples(int perWindow, int step)
    {
        var samples = new Blend[2 * perWindow - 1];
        for (var window = 0; window < 2; window++)
        {
            var first = 3 * window;
            for (var i = 0; i < perWindow; i++)
            {
                // The window's ends are stored outright, the interior at the accumulated step.
                var t = i * step;
                if (i == 0)
                {
                    t = 0;
                }
                else if (i == perWindow - 1)
                {
                    t = One;
                }

                var (b0, b1, b2, b3) = Weights(t);
                samples[window * (perWindow - 1) + i] = new Blend(first, b0, b1, b2, b3);
            }
        }

        return samples;
    }

    /// <summary>One sample: the first controller of its window and the four weights in 1.12 fixed point.</summary>
    /// <param name="FirstController">The chain index of the window's first controller, 0 or 3.</param>
    /// <param name="W0">The weight of the window's first controller.</param>
    /// <param name="W1">The weight of the window's second controller.</param>
    /// <param name="W2">The weight of the window's third controller.</param>
    /// <param name="W3">The weight of the window's fourth controller.</param>
    internal readonly record struct Blend(int FirstController, int W0, int W1, int W2, int W3)
    {
        /// <summary>The sum of the four weights, 4096 at a window's end.</summary>
        internal int WeightSum => W0 + W1 + W2 + W3;

        /// <summary>The sample over the given controller origins; a window's end is its controller exactly.</summary>
        /// <param name="controllers">The seven controller origins of the chain.</param>
        /// <returns>The blended point.</returns>
        internal Vector3 Evaluate(IReadOnlyList<Vector3> controllers)
        {
            return controllers[FirstController] * (W0 / (float)One)
                   + controllers[FirstController + 1] * (W1 / (float)One)
                   + controllers[FirstController + 2] * (W2 / (float)One)
                   + controllers[FirstController + 3] * (W3 / (float)One);
        }
    }
}
