namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     The SPU ADSR envelope stepped at the output rate, from the two ADSR
///     register words. Field decode per the established SPU documentation:
///     ADSR1 = attack mode(15) | attack shift(14-10) | attack step(9-8) |
///     decay shift(7-4) | sustain level(3-0); ADSR2 = sustain mode(15) |
///     sustain direction(14) | sustain shift(12-8) | sustain step(7-6) |
///     release mode(5) | release shift(4-0).
/// </summary>
internal struct SpuEnvelope(ushort adsr1, ushort adsr2)
{
    private enum Phase
    {
        Attack,
        Decay,
        Sustain,
        Release,
        Done
    }

    private Phase _phase = Phase.Attack;
    private float _level;

    public readonly bool Finished => _phase == Phase.Done;

    public void Release()
    {
        if (_phase != Phase.Done)
        {
            _phase = Phase.Release;
        }
    }

    /// <summary>Advance one output sample; returns the level in 0..1.</summary>
    public float Advance()
    {
        switch (_phase)
        {
            case Phase.Attack:
                {
                    var shift = (adsr1 >> 10) & 0x1F;
                    var stepValue = 7 - ((adsr1 >> 8) & 3);
                    var rate = RatePerSample(shift, stepValue);
                    if ((adsr1 & 0x8000) != 0 && _level > 0x6000 / 32768f)
                    {
                        rate *= 0.25f; // Exponential attack knee above 0x6000.
                    }

                    _level += rate;
                    if (_level >= 1f)
                    {
                        _level = 1f;
                        _phase = Phase.Decay;
                    }

                    break;
                }

            case Phase.Decay:
                {
                    var shift = (adsr1 >> 4) & 0x0F;
                    var sustain = ((adsr1 & 0x0F) + 1) * 0x800 / 32768f;
                    _level -= RatePerSample(shift, 8) * MathF.Max(_level, 0.001f);
                    if (_level <= sustain)
                    {
                        _level = sustain;
                        _phase = Phase.Sustain;
                    }

                    break;
                }

            case Phase.Sustain:
                {
                    var shift = (adsr2 >> 8) & 0x1F;
                    var stepValue = 7 - ((adsr2 >> 6) & 3);
                    var rate = RatePerSample(shift, stepValue);
                    if ((adsr2 & 0x4000) != 0)
                    {
                        // Decreasing sustain; exponential mode scales by level.
                        if ((adsr2 & 0x8000) != 0)
                        {
                            rate *= MathF.Max(_level, 0.001f);
                        }

                        _level -= rate;
                        if (_level <= 0f)
                        {
                            _level = 0f;
                            _phase = Phase.Done;
                        }
                    }
                    else
                    {
                        _level = MathF.Min(1f, _level + rate);
                    }

                    break;
                }

            case Phase.Release:
                {
                    var shift = adsr2 & 0x1F;
                    var rate = RatePerSample(shift, 8);
                    if ((adsr2 & 0x20) != 0)
                    {
                        rate *= MathF.Max(_level, 0.001f); // Exponential release.
                    }

                    _level -= rate;
                    if (_level <= 0f)
                    {
                        _level = 0f;
                        _phase = Phase.Done;
                    }

                    break;
                }
        }

        return _level;
    }

    /// <summary>
    ///     Envelope change per 44100 Hz sample for a shift/step pair: the SPU
    ///     applies <c>step &lt;&lt; max(0, 11 − shift)</c> every
    ///     <c>1 &lt;&lt; max(0, shift − 11)</c> ticks out of 0x8000.
    /// </summary>
    private static float RatePerSample(int shift, int stepValue)
    {
        var step = stepValue << Math.Max(0, 11 - shift);
        var interval = 1 << Math.Max(0, shift - 11);
        return step / (float)interval / 32768f;
    }
}
