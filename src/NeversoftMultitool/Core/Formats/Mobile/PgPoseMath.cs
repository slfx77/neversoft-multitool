namespace NeversoftMultitool.Core.Formats.Mobile;

internal static class PgPoseMath
{
    internal static int Divide(int first, int second)
    {
        if (second == 0)
        {
            throw new InvalidDataException("Undefined native integer division.");
        }

        return first == int.MinValue && second == -1 ? int.MinValue : first / second;
    }

    internal static int Truncate8(int value)
    {
        return value < 0 ? unchecked(-(-value >> 8)) : value >> 8;
    }

    internal static int Round(int value, int bits)
    {
        return unchecked(value + (1 << (bits - 1))) >> bits;
    }

    private static int Normalize(int angle)
    {
        angle %= 360;
        if (angle > 180)
        {
            angle -= 360;
        }

        if (angle < -180)
        {
            angle += 360;
        }

        return angle;
    }

    internal static int Sin(int angle)
    {
        angle = Normalize(angle);
        if (angle > 135)
        {
            return Sin(180 - angle);
        }

        if (angle > 45)
        {
            return Cos(angle - 90);
        }

        if (angle < -135)
        {
            return -Sin(angle + 180);
        }

        if (angle < -45)
        {
            return -Cos(angle + 90);
        }

        unchecked
        {
            var x = (angle * 143) >> 3;
            var t = Round(Divide(Round(x * x, 11) * x, 3), 10);
            var u = Round(Divide(Round(t * x, 12) * x, 5), 10);
            return x - t + u;
        }
    }

    internal static int Cos(int angle)
    {
        angle = Normalize(angle);
        if (angle > 135)
        {
            return -Cos(180 - angle);
        }

        if (angle > 45)
        {
            return Sin(90 - angle);
        }

        if (angle < -135)
        {
            return -Cos(angle + 180);
        }

        if (angle < -45)
        {
            return Sin(90 + angle);
        }

        unchecked
        {
            var x = (angle * 143) >> 3;
            var t = Round(x * x, 11);
            return 1024 - t + Round(Round(Divide(t * x, 3), 10) * x, 12);
        }
    }

    internal static int Root(int value)
    {
        var result = value;
        if (value > 0)
        {
            while (true)
            {
                var prior = result;
                result = unchecked(prior + Divide(value, prior)) >> 1;
                if (result >= prior || result <= 0)
                {
                    break;
                }
            }
        }

        return result;
    }

    internal static int Angle16(int dx, int dy)
    {
        if (Math.Abs((long)dx) > 4096 || Math.Abs((long)dy) > 4096)
        {
            throw new InvalidDataException("PG body direction exceeds its native arithmetic budget.");
        }

        if (dx == 0 && dy == 0)
        {
            return 0;
        }

        unchecked
        {
            var x = dx;
            var y = -dy;
            while (x is > -2048 and < 2048 && y is > -2048 and < 2048)
            {
                x <<= 1;
                y <<= 1;
            }

            while (x > 4096 || y > 4096 || x < -4096 || y < -4096)
            {
                x >>= 1;
                y >>= 1;
            }

            var vertical = Math.Abs(y) > Math.Abs(x);
            var result = vertical ? 0 : -1440;
            var t = Divide((vertical ? x : y) << 10, Root(x * x + y * y));
            if ((vertical ? y : x) > 0)
            {
                result += 2880;
            }
            else
            {
                t = -t;
            }

            var squared = t * t;
            var polynomial = 77 + ((squared * 46) >> 20);
            polynomial = 171 + ((squared * polynomial) >> 20);
            polynomial = 1024 + ((squared * polynomial) >> 20);
            polynomial = (((t * polynomial) >> 4) * 3667 + 131072) >> 18;
            result += (vertical ? -1 : 1) * polynomial;
            return result < 0 ? result + 5760 : result;
        }
    }
}
