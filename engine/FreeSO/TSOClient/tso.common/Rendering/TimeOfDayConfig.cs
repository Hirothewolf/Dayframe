using Microsoft.Xna.Framework;
using System;

namespace FSO.Common.Rendering
{
    public static class TimeOfDayConfig
    {
        public static float DarknessMultiplier = 0.8f;
        private static Color[] m_TimeColors = new Color[]
        {
            new Color(50, 70, 122)*1.25f,
            new Color(50, 70, 122)*1.25f,
            new Color(55, 75, 111)*1.25f,
            new Color(70, 70, 70)*1.25f,
            new Color(217, 109, 50), //sunrise
            new Color(255, 255, 255),
            new Color(255, 255, 255), //peak
            new Color(255, 255, 255), //peak
            new Color(255, 255, 255),
            new Color(255, 255, 255),
            new Color(217, 109, 50), //sunset
            new Color(70, 70, 70)*1.25f,
            new Color(55, 75, 111)*1.25f,
            new Color(50, 70, 122)*1.25f,
        };

        private static float[] m_SkyColors = new float[]
        {
            4/8f,
            4/8f,
            4/8f,
            5/8f,
            6/8f, //sunrise
            7/8f,
            8/8f, //peak
            0/8f, //peak
            0/8f,
            0/8f,
            1/8f, //sunset
            2/8f,
            3/8f,
            4/8f,
        };

        private static Color PowColor(Color col, float pow)
        {
            var vec = col.ToVector4();
            vec.X = (float)Math.Pow(vec.X, pow);
            vec.Y = (float)Math.Pow(vec.Y, pow);
            vec.Z = (float)Math.Pow(vec.Z, pow);

            return new Color(vec);
        }

        public static Color ColorFromTime(double time)
        {
            Color[] colors = FinaleUtils.SwapFinaleColors(m_TimeColors);

            Color col1 = colors[(int)Math.Floor(time * (colors.Length - 1))]; //first colour
            Color col2 = colors[(int)Math.Floor(time * (colors.Length - 1)) + 1]; //second colour

            float darkness = FinaleUtils.GetDarkness();

            if (darkness != 1.0)
            {
                col1 = Color.Lerp(Color.White, col1, darkness);
                col2 = Color.Lerp(Color.White, col2, darkness);
            }
            double Progress = (time * (colors.Length - 1)) % 1; //interpolation progress (mod 1)

            return PowColor(Color.Lerp(col1, col2, (float)Progress), 2.2f); //linearly interpolate between the two colours for this specific time.
        }

        /// <summary>
        /// Computes TS1 outside light colour from normalized time of day using SPEC-EDGE-01 Rule E3 phases
        /// (07:00-17:59 daylight, 06:00-06:59 dawn, 18:00-18:59 dusk, 19:00-05:59 night).
        /// </summary>
        public static Color ColorFromTimeTS1(double time)
        {
            double wrapped = time - Math.Floor(time);
            double hours = wrapped * 24.0;

            Color night = new Color(50, 70, 122) * 1.25f;
            Color twilight = new Color(230, 175, 130);
            Color day = Color.White;

            Color col;
            if (hours >= 7.0 && hours < 18.0)
            {
                col = day;
            }
            else if (hours >= 6.0 && hours < 7.0)
            {
                double t = hours - 6.0;
                col = (t < 0.5)
                    ? Color.Lerp(night, twilight, (float)(t * 2.0))
                    : Color.Lerp(twilight, day, (float)((t - 0.5) * 2.0));
            }
            else if (hours >= 18.0 && hours < 19.0)
            {
                double t = hours - 18.0;
                col = (t < 0.5)
                    ? Color.Lerp(day, twilight, (float)(t * 2.0))
                    : Color.Lerp(twilight, night, (float)((t - 0.5) * 2.0));
            }
            else
            {
                col = night;
            }

            float darkness = FinaleUtils.GetDarkness();
            if (darkness != 1.0f)
                col = Color.Lerp(Color.White, col, darkness);

            return PowColor(col, 2.2f);
        }
    }
}
