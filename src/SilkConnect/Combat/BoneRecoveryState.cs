using System;
using System.Globalization;
namespace SilkConnect.Combat;

// A self-contained recovery state for an audited Bone_03 Control FSM.
// Restart a known entry point on promotion. Private action timers and callbacks
// are recreated by that entry point on the new authority.
internal readonly struct BoneRecoveryState : IEquatable<BoneRecoveryState>
{
    internal readonly string Entry;
    internal readonly bool NoTurn;
    internal readonly int Layer, BodyType, Damage;

    internal BoneRecoveryState(string entry, bool noTurn, int layer, int bodyType, int damage)
    {
        Entry = entry; NoTurn = noTurn; Layer = layer; BodyType = bodyType; Damage = damage;
    }

    public bool Equals(BoneRecoveryState other) => Entry == other.Entry && NoTurn == other.NoTurn &&
        Layer == other.Layer && BodyType == other.BodyType && Damage == other.Damage;
    public override bool Equals(object? obj) => obj is BoneRecoveryState other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Entry, NoTurn, Layer, BodyType, Damage);
    private const string Prefix = "bone/1:";

    internal static string? GoombaEntry(string? state) => state switch
    {
        "Init" => "Init",
        "Hiding" or "Start Sing Hiding" => "Hiding",
        "BG Hiding" or "Emerge Pause" or "BG Emerge Antic" or "Bg Emerge SetActive" => "BG Hiding",
        "Emerge" or "Emerge Antic" or "Start Sing Walking" or "Sing" => "Emerge",
        "Charge Antic" or "Range Check" or "Charge" => "Charge Antic",
        "Walking" or "Walk Start" or "Start Walker" or "Skid" or "Turn" or "Flip Scale" or "Wall Hit" or "No Turn" => "Start Walker",
        _ => null
    };

    internal static string? CirclerEntry(string? state) => state switch
    {
        "Start Pause" or "Init" or "Idle" or "Return" => "Idle",
        "Startle" or "Chase Start" or "Chase" or "Pursue" or "Chase End" or "Go Up" or "Dmg Check" => "Chase Start",
        "Sing" or "Sing End" or "Chase Target" or "Roar" => "Idle",
        _ => null
    };

    internal string Encode() => FormattableString.Invariant($"{Prefix}{Entry}|{(NoTurn ? 1 : 0)}|{Layer}|{BodyType}|{Damage}");

    internal static bool TryDecode(string text, bool circler, out BoneRecoveryState state)
    {
        state = default;
        if (text.Length > 64 || !text.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        var fields = text.Substring(Prefix.Length).Split('|');
        if (fields.Length != 5 || (circler ? CirclerEntry(fields[0]) : GoombaEntry(fields[0])) != fields[0] ||
            fields[1] is not ("0" or "1") ||
            !TryNumber(fields[2], 31, out int layer) || !TryNumber(fields[3], 2, out int bodyType) ||
            !TryNumber(fields[4], 32, out int damage)) return false;
        state = new(fields[0], fields[1] == "1", layer, bodyType, damage);
        return true;
    }

    private static bool TryNumber(string value, int maximum, out int result) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result >= 0 && result <= maximum;
}
