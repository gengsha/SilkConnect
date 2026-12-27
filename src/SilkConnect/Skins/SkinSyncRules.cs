using System;
using System.Collections.Generic;
using System.Linq;

namespace SilkConnect.Skins;

internal enum SkinSelectionChange { None, Unchanged, Commit, Restore }

// A null pack is a valid choice when scrolling past the native appearance.
internal sealed class SkinSelection
{
    internal const double Delay = 0.5;
    internal SkinPackMetadata? Committed { get; private set; }
    internal SkinPackMetadata? Preview { get; private set; }
    internal bool Pending { get; private set; }
    private double due;

    internal void Reset(SkinPackMetadata? pack)
    {
        Committed = pack;
        Pending = false;
        Preview = null;
    }

    internal void Browse(SkinPackMetadata? pack, double now)
    {
        Preview = pack;
        Pending = true;
        due = now + Delay;
    }

    internal SkinSelectionChange Advance(double now, SkinPackMetadata? active, bool loading, bool usable, bool flush = false)
    {
        if (!Pending || !ReferenceEquals(active, Preview)) return SkinSelectionChange.None;
        if (flush) due = now;
        if (now < due || loading) return SkinSelectionChange.None;
        if (!usable)
        {
            Reset(Committed);
            return SkinSelectionChange.Restore;
        }
        bool changed = !ReferenceEquals(Committed, Preview);
        Reset(Preview);
        return changed ? SkinSelectionChange.Commit : SkinSelectionChange.Unchanged;
    }

    internal (string Name, string Fingerprint) Publication(bool share, bool appearance) =>
        share && Committed is { CoreCollectionCount: > 0 } pack
            ? (pack.DisplayName, SkinCatalogRules.EncodeNetworkFingerprint(pack, appearance)) : ("", "");
}

internal enum SkinDisplayStatus
{
    Unknown, Default, Waiting, Loading, Matched, Disabled, Missing, Conflict, Failed, Partial,
    Variant, Ambiguous, BodyOnly, NameOnly
}

// SSMP can play an override from the local hero's library. The texture on
// that shared material is never evidence of the remote player's selection.
internal static class SkinActionRules
{
    internal static bool UsePeerAtlas(string key, bool bodyOnly, bool declared) => declared &&
        (bodyOnly ? key.Equals("Knight", StringComparison.OrdinalIgnoreCase) :
            SkinCatalogRules.ClassifyCollection(key) == SkinCollectionTier.CoreCharacter);

    internal static SkinDisplayStatus Display(int verifiedBody, int declaredBody, bool hasLiveTexture,
        bool liveMatches, bool actionsReady)
    {
        if (!hasLiveTexture || verifiedBody == 0) return SkinDisplayStatus.Failed;
        return verifiedBody == declaredBody && liveMatches && actionsReady
            ? SkinDisplayStatus.Matched : SkinDisplayStatus.Partial;
    }
}

// Roster copies queued before capability negotiation can arrive after the
// full declaration. Negotiation is monotonic for the lifetime of a connection,
// including while the owner has withdrawn their appearance.
internal sealed class SkinDeclarationOrder
{
    private bool receivedFull;

    internal bool Accept(string name, string fingerprint)
    {
        if (name.Length == 0 && fingerprint.Length == 0) return true;
        if (fingerprint.Length == 0) return !receivedFull;
        if (!SkinCatalogRules.TryDecodeNetworkFingerprint(fingerprint, out _, out _, out bool full)) return false;
        if (full) receivedFull = true;
        return full || !receivedFull;
    }
}

internal static class SkinMatch
{
    internal static (SkinPackMetadata? Pack, SkinDisplayStatus Status) Resolve(
        IReadOnlyList<SkinPackMetadata> catalog, string name, string fingerprint)
    {
        if (name.Length == 0 && fingerprint.Length == 0) return (null, SkinDisplayStatus.Default);
        var pack = SkinCatalogRules.ResolveRemoteSkin(catalog, name, fingerprint);
        bool valid = SkinCatalogRules.TryDecodeNetworkFingerprint(fingerprint, out string body, out _, out bool full);
        if (pack != null) return (pack, full ? SkinDisplayStatus.Matched :
            valid ? SkinDisplayStatus.BodyOnly : SkinDisplayStatus.NameOnly);
        if (valid && catalog.Any(p => p.HasHornetBody && p.Fingerprint.Equals(body, StringComparison.OrdinalIgnoreCase)))
            return (null, full ? SkinDisplayStatus.Variant : SkinDisplayStatus.Ambiguous);
        string normalized = SkinCatalogRules.NormalizeSkinDisplayName(name);
        bool nameExists = normalized.Length > 0 && catalog.Any(p => p.CoreCollectionCount > 0 &&
            SkinCatalogRules.NormalizeSkinDisplayName(p.DisplayName).Equals(normalized, StringComparison.OrdinalIgnoreCase));
        return (null, !nameExists ? SkinDisplayStatus.Missing :
            fingerprint.Length == 0 ? SkinDisplayStatus.Ambiguous : SkinDisplayStatus.Conflict);
    }
}

// Only negotiated peers exchange requests and receipts. A new ticket is issued
// for each viewer, declaration and avatar lifetime, even on A -> B -> A.
internal sealed class SkinReceipt
{
    internal const double Timeout = 8;
    internal string Ticket { get; private set; } = "";
    private string fingerprint = "";
    private (ulong Connection, int LocalVisit, int PeerVisit) scope;
    private SkinDisplayStatus status;
    private double deadline;

    internal void Reset()
    {
        Ticket = fingerprint = "";
        status = SkinDisplayStatus.Unknown;
    }

    internal bool Begin(string published, (ulong, int, int) current, double now)
    {
        if (Ticket.Length > 0 && published == fingerprint && current == scope) return false;
        Ticket = Guid.NewGuid().ToString("N");
        fingerprint = published;
        scope = current;
        status = SkinDisplayStatus.Unknown;
        deadline = now + Timeout;
        return true;
    }

    internal bool Accept(string published, (ulong, int, int)? current, string received, string payload, double now)
    {
        if (Ticket.Length == 0 || current != scope || published != fingerprint || received != fingerprint ||
            !TryDecode(payload, out var ticket, out var result) || ticket != Ticket) return false;
        status = result;
        deadline = now + Timeout;
        return true;
    }

    internal SkinDisplayStatus Read(string published, (ulong, int, int)? current, double now)
    {
        if (published.Length == 0) return SkinDisplayStatus.Default;
        if (current == null) return SkinDisplayStatus.Waiting;
        if (published != fingerprint || current != scope || (status == SkinDisplayStatus.Loading && now >= deadline))
            return SkinDisplayStatus.Unknown;
        return status;
    }

    internal static bool CanRoute(ushort senderId, ushort targetId, bool senderSupports, bool targetSupports,
        string? ownerDeclaration, string received) => senderId != targetId && senderSupports && targetSupports &&
        received.Length == 2 * SkinCatalogRules.FingerprintHexLength && received == ownerDeclaration;

    internal static bool ValidTicket(string text) => text.Length == 32 && Guid.TryParseExact(text, "N", out _);

    internal static bool TryDecode(string text, out string ticket, out SkinDisplayStatus status)
    {
        ticket = "";
        status = SkinDisplayStatus.Unknown;
        if (text.Length is < 34 or > 41 || text[32] != ':') return false;
        ticket = text.Substring(0, 32);
        if (!ValidTicket(ticket)) return false;
        status = text.Substring(33) switch
        {
            "Matched" => SkinDisplayStatus.Matched,
            "Disabled" => SkinDisplayStatus.Disabled,
            "Missing" => SkinDisplayStatus.Missing,
            "Conflict" => SkinDisplayStatus.Conflict,
            "Variant" => SkinDisplayStatus.Variant,
            "Loading" => SkinDisplayStatus.Loading,
            "Partial" => SkinDisplayStatus.Partial,
            "Failed" => SkinDisplayStatus.Failed,
            _ => SkinDisplayStatus.Unknown
        };
        return status != SkinDisplayStatus.Unknown;
    }
}
