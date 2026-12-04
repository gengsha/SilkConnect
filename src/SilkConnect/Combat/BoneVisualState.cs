using System;
using System.Globalization;
namespace SilkConnect.Combat;

internal readonly struct BoneVisualState : IEquatable<BoneVisualState>
{
    internal readonly string Clip;
    internal readonly uint Serial;
    internal readonly float Time, Fps;
    internal readonly int Wrap, Damage, Layer;
    internal readonly uint Colliders;
    internal readonly byte Flags;
    internal bool Playing => (Flags & 1) != 0;
    internal bool AnimationEnabled => (Flags & 2) != 0;
    internal bool ContactEnabled => (Flags & 4) != 0;
    internal bool Simulated => (Flags & 8) != 0;
    internal bool Visible => (Flags & 16) != 0;

    internal BoneVisualState(string clip, uint serial, float time, float fps, int wrap, int damage, int layer, uint colliders, byte flags)
    {
        Clip = clip; Serial = serial; Time = time; Fps = fps; Wrap = wrap;
        Damage = damage; Layer = layer; Colliders = colliders; Flags = flags;
    }

    // Compare playback identity and rate, while letting the local clock run
    // between transitions and periodic repairs.
    public bool Equals(BoneVisualState other) => Clip == other.Clip && Serial == other.Serial && Fps == other.Fps &&
        Wrap == other.Wrap && Damage == other.Damage && Layer == other.Layer && Colliders == other.Colliders && Flags == other.Flags;
    public override bool Equals(object? other) => other is BoneVisualState state && Equals(state);
    public override int GetHashCode() => HashCode.Combine(Clip, Serial, Fps, Wrap, Damage, Layer, Colliders, Flags);

    internal string Encode() => FormattableString.Invariant($"bone/1|{Clip}|{Serial}|{Time:R}|{Fps:R}|{Wrap}|{Damage}|{Layer}|{Colliders}|{Flags}");

    internal static bool TryDecode(string text, out BoneVisualState state)
    {
        state = default;
        if (text.Length > 256 || !text.StartsWith("bone/1|", StringComparison.Ordinal)) return false;
        var fields = text.Split('|');
        if (fields.Length != 10 || fields[1].Length > 96 ||
            !uint.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out uint serial) ||
            !TryFloat(fields[3], 1_000_000, out float time) || !TryFloat(fields[4], 240, out float fps) ||
            !TryUint(fields[5], 16, out uint wrap) || !TryUint(fields[6], 32, out uint damage) || !TryUint(fields[7], 31, out uint layer) ||
            !TryUint(fields[8], uint.MaxValue, out uint colliders) || !TryUint(fields[9], 31, out uint flags)) return false;
        state = new BoneVisualState(fields[1], serial, time, fps, (int)wrap, (int)damage, (int)layer, colliders, (byte)flags);
        return true;
    }

    private static bool TryFloat(string text, float max, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value >= 0 && value <= max;
    private static bool TryUint(string text, uint max, out uint value) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= max;
}
