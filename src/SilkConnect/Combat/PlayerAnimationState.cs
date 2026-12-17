using System;
using System.Globalization;
namespace SilkConnect.Combat;

internal readonly struct PlayerAnimationState
{
    internal readonly string Clip;
    internal readonly uint Serial;
    internal readonly float Time, Fps;
    internal readonly int Wrap;
    internal readonly bool Playing, Enabled, PreferOverride;

    internal PlayerAnimationState(string clip, uint serial, float time, float fps, int wrap, bool playing, bool enabled, bool preferOverride = false)
    {
        Clip = clip; Serial = serial; Time = time; Fps = fps; Wrap = wrap; Playing = playing; Enabled = enabled; PreferOverride = preferOverride;
    }

    internal string Encode() => FormattableString.Invariant($"anim/1|{Serial}|{Time:R}|{Fps:R}|{Wrap}|{(Playing ? 1 : 0) | (Enabled ? 2 : 0) | (PreferOverride ? 4 : 0)}|{Clip}");

    internal static bool TryDecode(string text, out PlayerAnimationState state)
    {
        state = default;
        if (text.Length > 512 || !text.StartsWith("anim/1|", StringComparison.Ordinal)) return false;
        // Keep the clip last so the decoder preserves delimiter characters in its name.
        var payload = text.AsSpan(7);
        if (!ReadField(ref payload, out var serialField) || !ReadField(ref payload, out var timeField) ||
            !ReadField(ref payload, out var fpsField) || !ReadField(ref payload, out var wrapField) ||
            !ReadField(ref payload, out var flagsField) || payload.Length > 256 ||
            !uint.TryParse(serialField, NumberStyles.None, CultureInfo.InvariantCulture, out uint serial) ||
            !TryRate(timeField, 1_000_000, out float time) || !TryRate(fpsField, 240, out float fps) ||
            !uint.TryParse(wrapField, NumberStyles.None, CultureInfo.InvariantCulture, out uint wrap) || wrap > 16 ||
            !uint.TryParse(flagsField, NumberStyles.None, CultureInfo.InvariantCulture, out uint flags) || flags > 7) return false;
        state = new PlayerAnimationState(payload.ToString(), serial, time, fps, (int)wrap, (flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0);
        return true;
    }

    private static bool ReadField(ref ReadOnlySpan<char> payload, out ReadOnlySpan<char> field)
    {
        int delimiter = payload.IndexOf('|');
        if (delimiter < 0) { field = default; return false; }
        field = payload.Slice(0, delimiter);
        payload = payload.Slice(delimiter + 1);
        return true;
    }

    private static bool TryRate(ReadOnlySpan<char> text, float maximum, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value >= 0 && value <= maximum;
}
