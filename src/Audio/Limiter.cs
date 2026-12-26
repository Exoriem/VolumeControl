namespace VolumeControl.Audio;

/// Limits are expressed on the same scale as the Windows volume slider: "20%" means
/// "never louder than a full-scale sound would be with the system volume at 20%".
public static class Loudness
{
    const double Taper = 1.7; // measured: Windows' slider-to-amplitude curve is close to x^1.7

    public static float ToAmplitude(float level) => level <= 0 ? 0 : (float)Math.Pow(Math.Min(level, 1), Taper);
    public static float FromAmplitude(float amp) => amp <= 0 ? 0 : (float)Math.Pow(Math.Min(amp, 1), 1 / Taper);
    public static float FromDecibels(float db) => (float)Math.Pow(10, db / 20);
}

public enum ReleaseSpeed { Instant, Fast, Normal, Slow }

/// Decides how much one app has to be turned down. Attack is instant; after a loud sound the gain is held,
/// then ramps back up, so a burst of gunfire is ducked once instead of pumping on every shot.
public sealed class GainEnvelope
{
    public float Gain { get; private set; } = 1;
    double _holdUntil;

    public static (double hold, double dbPerSecond) Profile(ReleaseSpeed s) => s switch
    {
        ReleaseSpeed.Instant => (0.04, 10_000), // the short hold keeps bass from being chopped up between its own waves
        ReleaseSpeed.Fast => (0.10, 60),
        ReleaseSpeed.Slow => (0.90, 12),
        _ => (0.30, 30),
    };

    /// <param name="level">amplitude the app would have at the user's chosen volume</param>
    /// <param name="cap">highest allowed amplitude</param>
    public float Update(float level, float cap, double now, double dt, ReleaseSpeed speed)
    {
        var (hold, rate) = Profile(speed);
        float target = level <= cap || level <= 0 ? 1 : cap / level;
        if (target < Gain)
        {
            Gain = target;
            _holdUntil = now + hold;
        }
        else if (target < 1 && target < Gain * 1.12f)
            _holdUntil = now + hold; // still about as loud: keep holding
        else if (now >= _holdUntil && Gain < 1)
            Gain = Math.Min(target, (float)(Math.Max(Gain, 0.001) * Math.Pow(10, rate * dt / 20)));
        return Gain;
    }

    public void Reset() { Gain = 1; _holdUntil = 0; }

    /// Highest per-app level so that everything together stays at or below <paramref name="total"/>.
    /// Only the loud apps get pushed down; quiet ones are left alone.
    public static float SharedCap(ReadOnlySpan<float> levels, float total)
    {
        float sum = 0;
        foreach (var l in levels) sum += l;
        if (sum <= total) return float.PositiveInfinity;
        Span<float> sorted = stackalloc float[Math.Min(levels.Length, 128)];
        levels[..sorted.Length].CopyTo(sorted);
        sorted.Sort();
        float left = total;
        for (int i = 0; i < sorted.Length; i++)
        {
            float share = left / (sorted.Length - i);
            if (sorted[i] >= share) return share;
            left -= sorted[i];
        }
        return float.PositiveInfinity;
    }
}
