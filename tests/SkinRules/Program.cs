using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using SilkConnect.Skins;

int checks = 0;

void Check(bool condition, string label)
{
    checks++;
    if (!condition)
    {
        throw new InvalidOperationException($"FAIL [{checks}]: {label}");
    }
}

void CheckEq<T>(T actual, T expected, string label)
{
    Check(EqualityComparer<T>.Default.Equals(actual, expected), $"{label} (expected '{expected}', got '{actual}')");
}

// 1. Strict atlas filename parsing (including real community quirks from Fiendlords PureVessle.zip)
Check(SkinCatalogRules.TryParseAtlasFileName("Knight", "atlas0.png", out int idx, out int pri) && idx == 0 && pri == 2, "exact atlas0");
Check(SkinCatalogRules.TryParseAtlasFileName("Knight", "ATLAS3.PNG", out idx, out pri) && idx == 3 && pri == 2, "case-insensitive ATLAS3");
Check(SkinCatalogRules.TryParseAtlasFileName("First Weaver Cln", "First Weaver Cln_atlas1.png", out idx, out pri) && idx == 1 && pri == 1, "prefixed First Weaver Cln_atlas1");
Check(!SkinCatalogRules.TryParseAtlasFileName("Hornet CrestWeapon Dagger Cln", "1atlas0.png", out _, out _), "reject author backup 1atlas0.png");
Check(!SkinCatalogRules.TryParseAtlasFileName("Hornet CrestWeapon Warrior Cln", "2atlas0.png", out _, out _), "reject author backup 2atlas0.png");
Check(!SkinCatalogRules.TryParseAtlasFileName("Knight", "atlas_old.png", out _, out _), "reject non-numeric atlas_old.png");
Check(!SkinCatalogRules.TryParseAtlasFileName("Knight", "atlas99.png", out _, out _), "reject out-of-range atlas99.png");

// 2. Texture2D sactx normalization (bridging Silksong patch hashes)
CheckEq(
    SkinCatalogRules.NormalizeTexture2DName("sactx-0-4096x4096-BC7-Hornet-edc12abe.png"),
    "sactx-0-4096x4096-BC7-Hornet",
    "normalize Vampire sactx hash");
CheckEq(
    SkinCatalogRules.NormalizeTexture2DName("sactx-0-4096x4096-BC7-Hornet-5bdf1644.png"),
    "sactx-0-4096x4096-BC7-Hornet",
    "normalize Miyabi/PureVessel sactx hash");
CheckEq(
    SkinCatalogRules.NormalizeTexture2DName("sactx-0-4096x4096-BC7-Hornet-edc12abe"),
    SkinCatalogRules.NormalizeTexture2DName("sactx-0-4096x4096-BC7-Hornet-5bdf1644"),
    "cross-version sactx hashes match");
CheckEq(
    SkinCatalogRules.NormalizeTexture2DName("pipe|name.png"),
    "pipe_name",
    "pipe character replaced with underscore");

// 3. Tier classification & runtime collection name matching
CheckEq(SkinCatalogRules.ClassifyCollection("Knight"), SkinCollectionTier.CoreCharacter, "Knight -> Core");
CheckEq(SkinCatalogRules.ClassifyCollection("Hornet CrestWeapon Scythe"), SkinCollectionTier.CoreCharacter, "CrestWeapon -> Core");
CheckEq(SkinCatalogRules.ClassifyCollection("Tools Cln"), SkinCollectionTier.CoreCharacter, "Tools -> Core");
CheckEq(SkinCatalogRules.ClassifyCollection("HUD Cln"), SkinCollectionTier.FullThemeHud, "HUD -> FullThemeHud");
CheckEq(SkinCatalogRules.ClassifyCollection("Lost Lace Cln"), SkinCollectionTier.FullThemeWorld, "Boss -> FullThemeWorld");
CheckEq(SkinCatalogRules.NormalizeSkinDisplayName("05.吸血鬼"), "吸血鬼", "strip numeric ordering prefix");
CheckEq(SkinCatalogRules.NormalizeSkinDisplayName("Vampire Hornet Skin 1.1"), "Vampire Hornet Skin 1.1", "keep regular name");
Check(SkinCatalogRules.TryDecodeNetworkFingerprint(new string('a', 16), out var bodyFp, out var appearanceFp, out var hasAppearance) &&
      bodyFp == new string('a', 16) && appearanceFp == "" && !hasAppearance, "decode legacy body fingerprint");
Check(SkinCatalogRules.TryDecodeNetworkFingerprint(new string('a', 16) + new string('b', 16), out bodyFp, out appearanceFp, out hasAppearance) &&
      bodyFp == new string('a', 16) && appearanceFp == new string('b', 16) && hasAppearance, "decode negotiated appearance fingerprint");
Check(!SkinCatalogRules.TryDecodeNetworkFingerprint("same-name-but-no-fingerprint", out _, out _, out _), "reject malformed fingerprint envelope");

// 4. Optional local skin-pack sample verification (enabled when SILKCONNECT_SKIN_SAMPLE_DIR is set)
string sampleDir = Environment.GetEnvironmentVariable("SILKCONNECT_SKIN_SAMPLE_DIR") ?? "";
string vampireZh = string.IsNullOrWhiteSpace(sampleDir) ? "" : Path.Combine(sampleDir, "05.吸血鬼.zip");
string vampireEn = string.IsNullOrWhiteSpace(sampleDir) ? "" : Path.Combine(sampleDir, "Vampire Hornet Skin 1.1-856-1-1-1766003069.zip");
string pureVessel = string.IsNullOrWhiteSpace(sampleDir) ? "" : Path.Combine(sampleDir, "Fiendlords PureVessle.zip");
string miyabiDir = string.IsNullOrWhiteSpace(sampleDir) ? "" : Path.Combine(sampleDir, "丝之歌x星见雅皮肤2.0");

if (!string.IsNullOrWhiteSpace(sampleDir))
{
    Check(File.Exists(vampireZh) && File.Exists(vampireEn) && File.Exists(pureVessel) && Directory.Exists(miyabiDir),
        $"SILKCONNECT_SKIN_SAMPLE_DIR must contain the four requested samples: {sampleDir}");
    var discovered = SkinCatalogRules.DiscoverFromRoots(new[] { vampireZh, vampireEn, pureVessel, miyabiDir });
    CheckEq(discovered.Count, 4, "all 4 real skin samples discovered cleanly");

    SkinPackMetadata? pVampZh = null, pVampEn = null, pPure = null, pMiyabi = null;
    foreach (var p in discovered)
    {
        if (p.DisplayName.Contains("吸血鬼")) pVampZh = p;
        else if (p.DisplayName.Contains("Vampire")) pVampEn = p;
        else if (p.DisplayName.Contains("PureVessle")) pPure = p;
        else if (p.DisplayName.Contains("星见雅")) pMiyabi = p;
    }

    Check(pVampZh != null && pVampEn != null && pPure != null && pMiyabi != null, "all 4 named samples resolved");

    // Identical Vampire Chinese & Nexus packs must share the EXACT same content fingerprint!
    CheckEq(pVampZh!.Fingerprint, pVampEn!.Fingerprint, "Vampire ZH and Vampire EN share exact content fingerprint");
    Check(pVampZh.Fingerprint != pPure!.Fingerprint, "Vampire != PureVessel fingerprint");
    Check(pVampZh.Fingerprint != pMiyabi!.Fingerprint, "Vampire != Miyabi fingerprint");
    Check(pPure.Fingerprint != pMiyabi.Fingerprint, "PureVessel != Miyabi fingerprint");

    // Cross-language multiplayer matching: peer has only EN pack, sender advertises ZH pack + fingerprint
    var matchedPeer = SkinCatalogRules.ResolveRemoteSkin(new[] { pVampEn }, pVampZh.DisplayName, pVampZh.Fingerprint);
    Check(ReferenceEquals(matchedPeer, pVampEn), "cross-language fingerprint bridges 05.吸血鬼 -> Vampire Hornet Skin 1.1");

    // Missing skin cleanly returns null (fallback to native Hornet)
    var missing = SkinCatalogRules.ResolveRemoteSkin(new[] { pVampEn }, pMiyabi.DisplayName, pMiyabi.Fingerprint);
    Check(missing == null, "uninstalled remote skin cleanly returns null");

    // Verify Pure Vessel edge cases: First Weaver prefixed atlases parsed, 1atlas0/2atlas0 rejected
    Check(pPure.HasHornetBody && pPure.Collections["Knight"].Count == 4, "PureVessel Knight has 4 atlases");
    Check(pPure.Collections.TryGetValue("First Weaver Cln", out var fw) && fw.Count == 2, "PureVessel First Weaver Cln_atlas0..1 parsed");
    Check(pPure.Collections.TryGetValue("Hornet CrestWeapon Dagger Cln", out var dagger) &&
          dagger.Count == 1 && dagger[0].RelativePath.EndsWith("/atlas0.png", StringComparison.OrdinalIgnoreCase),
        "PureVessel Dagger picked atlas0.png and rejected 1atlas0.png");
    Check(pPure.Collections.TryGetValue("Hornet CrestWeapon Warrior Cln", out var warrior) &&
          warrior.Count == 1 && warrior[0].RelativePath.EndsWith("/atlas0.png", StringComparison.OrdinalIgnoreCase),
        "PureVessel Warrior picked atlas0.png and rejected 1atlas0.png/2atlas0.png");

    // Verify Miyabi nested directory auto-unwrapping (丝之歌x星见雅皮肤2.0 -> XJY-Zycl_dhth)
    Check(pMiyabi.SourceKind == SkinSourceKind.Directory, "Miyabi is Directory");
    Check(pMiyabi.HasHornetBody && pMiyabi.Collections["Knight"].Count == 4, "Miyabi Knight has 4 atlases");
    Check(pMiyabi.CrestWeaponCount == 6, "Miyabi has all 6 CrestWeapon collections");
    Check(pMiyabi.Texture2Ds.ContainsKey("sactx-0-4096x4096-BC7-Hornet"), "Miyabi normalized sactx Hornet Texture2D");
    Check(pVampZh.Texture2Ds.ContainsKey("sactx-0-4096x4096-BC7-Hornet"), "Vampire normalized sactx Hornet Texture2D");

    // Verify real byte read & PNG dimension check from both ZIP and Directory
    var vampBytes = pVampZh.ReadBytes(pVampZh.Collections["Knight"][0]);
    Check(vampBytes != null && SkinCatalogRules.TryReadPngDimensions(vampBytes, out int vw, out int vh) && vw > 512 && vh > 512,
        "Vampire ZIP Knight/atlas0.png reads valid PNG bytes");
    var miyabiBytes = pMiyabi.ReadBytes(pMiyabi.Collections["Knight"][0]);
    Check(miyabiBytes != null && SkinCatalogRules.TryReadPngDimensions(miyabiBytes, out int mw, out int mh) && mw > 512 && mh > 512,
        "Miyabi DIR Knight/atlas0.png reads valid PNG bytes");

    Console.WriteLine($"Verified 4 real samples: VampZH={pVampZh.Fingerprint} VampEN={pVampEn.Fingerprint} Pure={pPure.Fingerprint} Miyabi={pMiyabi.Fingerprint}");
}

// Header fixtures exercise discovery and byte reads; Unity decoding is covered by Test-Skins.ps1.
static byte[] MakeMinimalPng(int width, int height, byte salt)
{
    var png = new byte[32];
    png[0] = 137; png[1] = 80; png[2] = 78; png[3] = 71;
    png[4] = 13; png[5] = 10; png[6] = 26; png[7] = 10;
    png[11] = 13;
    png[12] = (byte)'I'; png[13] = (byte)'H'; png[14] = (byte)'D'; png[15] = (byte)'R';
    png[16] = (byte)(width >> 24); png[17] = (byte)(width >> 16); png[18] = (byte)(width >> 8); png[19] = (byte)width;
    png[20] = (byte)(height >> 24); png[21] = (byte)(height >> 16); png[22] = (byte)(height >> 8); png[23] = (byte)height;
    png[24] = 8; png[25] = 6; png[31] = salt;
    return png;
}

// Header and network boundaries: failures must not return stale dimensions or indices.
var maxHeader = MakeMinimalPng(8192, 8192, 0);
Check(SkinCatalogRules.TryReadPngDimensions(maxHeader, out int w, out int h) && w == 8192 && h == 8192, "maximum legal dimensions");
foreach (var (width, height) in new[] { (0, 1), (1, 0), (8193, 1), (1, 8193), (-1, 1), (1, int.MinValue) })
    Check(!SkinCatalogRules.TryReadPngDimensions(MakeMinimalPng(width, height, 0), out w, out h) && w == 0 && h == 0,
        $"invalid dimensions {width}x{height}");
foreach (int offset in Enumerable.Range(0, 8).Concat(Enumerable.Range(12, 4)))
{
    var broken = maxHeader.ToArray();
    broken[offset] ^= 1;
    Check(!SkinCatalogRules.TryReadPngDimensions(broken, out _, out _), $"damaged PNG signature/IHDR at {offset}");
}
using (var stream = new FragmentedStream(maxHeader))
    Check(SkinCatalogRules.TryReadPngDimensions(stream, out w, out h) && w == 8192 && h == 8192 && stream.Position == 24,
        "short reads assemble just the header");
using (var stream = new FragmentedStream(maxHeader[..23]))
    Check(!SkinCatalogRules.TryReadPngDimensions(stream, out w, out h) && w == 0 && h == 0, "truncated header");
Check(SkinCatalogRules.TryParseAtlasFileName("Knight", "atlas31.png", out idx, out pri) && idx == 31 && pri == 2, "last atlas index");
foreach (var file in new[] { "atlas32.png", "Knight_atlas32.png", "atlas-1.png", "atlas+1.png", "atlas１.png", "atlas.png", "atlas0.png.bak", "Other_atlas0.png" })
    Check(!SkinCatalogRules.TryParseAtlasFileName("Knight", file, out idx, out pri) && idx == -1 && pri == 0, $"reject {file}");
foreach (int limit in new[] { SkinCatalogRules.MaxSkinNameLength, SkinCatalogRules.MaxFingerprintLength })
{
    var token = new string('丝', limit);
    Check(SkinCatalogRules.IsValidNetworkToken(token, limit) && !SkinCatalogRules.IsValidNetworkToken(token + "a", limit), $"token length {limit}");
    foreach (var invalid in new string?[] { null, "x\0y", "a\nb", "a\u007fb" })
        Check(!SkinCatalogRules.IsValidNetworkToken(invalid, limit), $"invalid network token, limit {limit}");
}

// A teammate can temporarily pin the last body slot. Do not count idle or
// just-destroyed textures as available until the eviction has actually settled.
var budget = new SkinTextureBudget(1024);
const long mib = SkinTextureBudget.MiB;
long fourth = SkinTextureBudget.PeakBytes(4096, 4096, 10481771);
const long pinned = 941621248;
CheckEq(budget.Plan(1, pinned, fourth, 0, deferPinned: true), SkinDecodeAdmission.Defer, "defer the fourth 4K atlas while the previous body is pinned");
CheckEq(budget.Plan(2, pinned, fourth, 64 * mib, deferPinned: true), SkinDecodeAdmission.Trim, "releasing one old slot allows eviction");
budget.Released(2, 64 * mib);
CheckEq(budget.Plan(2, pinned - 64 * mib, fourth, 0, deferPinned: true), SkinDecodeAdmission.Wait, "deferred decode waits for actual destruction");
CheckEq(budget.Plan(3, pinned - 64 * mib, fourth, 0, deferPinned: true), SkinDecodeAdmission.Ready, "retry succeeds on the next frame");
CheckEq(budget.Plan(4, 0, budget.Limit + 1, 0, deferPinned: true), SkinDecodeAdmission.Decline, "impossible peak is never queued");

// 5. Regression tests for library directories ("Skins\") containing multiple/single unpacked skins & ZIPs
string tempRoot = Path.Combine(Path.GetTempPath(), "SilkConnect-SkinRules-" + Guid.NewGuid().ToString("N"));
try
{
    // 5a. Standard "Skins" library root with 3 unpacked skin folders + README.txt
    string multiSkins = Path.Combine(tempRoot, "multi", "Skins");
    Directory.CreateDirectory(Path.Combine(multiSkins, "AlphaSkin", "Knight"));
    Directory.CreateDirectory(Path.Combine(multiSkins, "BetaSkin", "Knight"));
    Directory.CreateDirectory(Path.Combine(multiSkins, "WrappedSkin", "InnerFolder", "Knight"));
    File.WriteAllText(Path.Combine(multiSkins, "README.txt"), "readme");
    File.WriteAllBytes(Path.Combine(multiSkins, "AlphaSkin", "Knight", "atlas0.png"), MakeMinimalPng(64, 64, 1));
    File.WriteAllBytes(Path.Combine(multiSkins, "BetaSkin", "Knight", "atlas0.png"), MakeMinimalPng(64, 64, 2));
    File.WriteAllBytes(Path.Combine(multiSkins, "WrappedSkin", "InnerFolder", "Knight", "atlas0.png"), MakeMinimalPng(64, 64, 3));

    // Also add a ZIP pack right inside Skins alongside unpacked folders
    string zipInSkins = Path.Combine(multiSkins, "ZipSkin.zip");
    using (var z = ZipFile.Open(zipInSkins, ZipArchiveMode.Create))
    {
        var e = z.CreateEntry("Knight/atlas0.png");
        using var s = e.Open();
        var bytes = MakeMinimalPng(64, 64, 4);
        s.Write(bytes, 0, bytes.Length);
    }

    var multiFound = SkinCatalogRules.DiscoverFromRoots(new[] { multiSkins });
    CheckEq(multiFound.Count, 4, "Skins library root discovers all 3 unpacked folders + 1 ZIP instead of collapsing into 'Skins'");
    var selection = new SkinSelection();
    var original = multiFound[0];
    string published = SkinCatalogRules.EncodeNetworkFingerprint(original, true);
    selection.Reset(original);
    for (int i = 0; i < 15; i++)
    {
        var step = i % 3 == 0 ? null : multiFound[i % 3];
        selection.Browse(step, i / 10d);
        CheckEq(selection.Advance(i / 10d + .099, step, false, true), SkinSelectionChange.None, "debounce each native selector step");
        Check(selection.Publication(true, false) == (original.DisplayName, original.Fingerprint) &&
            selection.Publication(true, true) == (original.DisplayName, published) && selection.Publication(false, true) == ("", ""),
            "join, capability upgrade and share toggle never leak the preview");
    }
    CheckEq(selection.Advance(1.899, multiFound[2], false, true), SkinSelectionChange.None, "499 ms does not commit");
    CheckEq(selection.Advance(1.9, multiFound[2], true, true), SkinSelectionChange.None, "deadline is not a loading timeout");
    CheckEq(selection.Advance(2, multiFound[1], false, true), SkinSelectionChange.None, "stale completion cannot commit");
    CheckEq(selection.Advance(2, multiFound[2], false, true), SkinSelectionChange.Commit, "only the final ready preview commits");
    CheckEq(selection.Advance(3, multiFound[2], false, true), SkinSelectionChange.None, "one commit per preview");
    selection.Browse(null, 3);
    selection.Browse(multiFound[2], 3.1);
    CheckEq(selection.Advance(3.6, multiFound[2], false, true), SkinSelectionChange.Unchanged, "round trip skips broadcast and save");
    selection.Browse(original, 4);
    CheckEq(selection.Advance(4.1, original, true, false, true), SkinSelectionChange.None, "close waits for viable data");
    CheckEq(selection.Advance(4.2, original, false, true), SkinSelectionChange.Commit, "close bypasses remaining debounce");
    selection.Browse(multiFound[3], 5);
    CheckEq(selection.Advance(5.5, multiFound[3], false, false), SkinSelectionChange.Restore, "failed decode restores last usable pack");
    Check(selection.Committed == original && !selection.Pending, "failure never replaces the published choice");
    selection.Browse(multiFound[2], 6);
    selection.Browse(null, 6.1);
    CheckEq(selection.Advance(6.1, null, false, true, true), SkinSelectionChange.Commit, "explicit reset takes effect immediately");
    Check(selection.Advance(8, multiFound[2], false, true) == SkinSelectionChange.None && selection.Publication(true, true) == ("", ""), "reset cancels pending work");

    string other = SkinCatalogRules.EncodeNetworkFingerprint(multiFound[1], true);
    var order = new SkinDeclarationOrder();
    Check(order.Accept("Old", "") && order.Accept("Old", original.Fingerprint), "legacy roster remains valid before negotiation");
    Check(order.Accept("Selected", published) && !order.Accept("Selected", original.Fingerprint), "late startup roster cannot downgrade the full identity");
    Check(order.Accept("Renamed", published) && order.Accept("New", other), "renames and content updates remain valid");
    Check(order.Accept("", "") && !order.Accept("Old", original.Fingerprint) && !order.Accept("Old", ""), "withdrawal cannot be undone by a delayed legacy copy");
    Check(order.Accept("New", other) && new SkinDeclarationOrder().Accept("Old", original.Fingerprint), "reenable and new legacy connection remain independent");
    Check(SkinReceipt.CanRoute(7, 0, true, true, published, published), "guest may acknowledge host ID zero");
    Check(!SkinReceipt.CanRoute(7, 7, true, true, published, published), "self-receipt rejected");
    Check(!SkinReceipt.CanRoute(7, 0, false, true, published, published) && !SkinReceipt.CanRoute(7, 0, true, false, published, published), "both capabilities required");
    Check(!SkinReceipt.CanRoute(7, 0, true, true, null, published) && !SkinReceipt.CanRoute(7, 0, true, true, other, published), "withdrawn and superseded declarations rejected");
    Check(!SkinReceipt.CanRoute(7, 0, true, true, original.Fingerprint, original.Fingerprint), "no legacy receipts");
    var receipt = new SkinReceipt();
    var visit = (77UL, 3, 2);
    CheckEq(receipt.Read(published, visit, 0), SkinDisplayStatus.Unknown, "no negotiated confirmation");
    Check(receipt.Begin(published, visit, 1) && !receipt.Begin(published, visit, 2), "subscribe once per scope");
    string matched = receipt.Ticket + ":Matched";
    Check(!receipt.Accept(published, visit, other, matched, 2), "a viewer's own pack is not the subject");
    Check(!receipt.Accept("", visit, published, matched, 2) && !receipt.Accept(other, visit, published, matched, 2), "ignore late receipt after hiding or switching");
    Check(!receipt.Accept(published, null, published, matched, 2) && !receipt.Accept(published, (78UL, 3, 2), published, matched, 2), "reject disconnected or replaced viewer");
    Check(!receipt.Accept(published, (77UL, 4, 2), published, matched, 2) && !receipt.Accept(published, (77UL, 3, 3), published, matched, 2), "reject either stale visit");
    foreach (string bad in new[] { "", "Matched", receipt.Ticket + ":Unknown", receipt.Ticket + ":1", receipt.Ticket + ":Matched\n" })
        Check(!receipt.Accept(published, visit, published, bad, 2), "malformed status rejected");
    foreach (var value in new[] { SkinDisplayStatus.Disabled, SkinDisplayStatus.Missing, SkinDisplayStatus.Conflict, SkinDisplayStatus.Variant,
        SkinDisplayStatus.Partial, SkinDisplayStatus.Failed, SkinDisplayStatus.Loading })
        Check(receipt.Accept(published, visit, published, receipt.Ticket + ":" + value, 2) && receipt.Read(published, visit, 2) == value, "independent view: " + value);
    CheckEq(receipt.Read(published, visit, 2 + SkinReceipt.Timeout), SkinDisplayStatus.Unknown, "stalled loader is unconfirmed");
    Check(receipt.Accept(published, visit, published, matched, 12) && receipt.Read(published, visit, 90) == SkinDisplayStatus.Matched, "confirmed state needs no heartbeat");
    CheckEq(receipt.Read(published, null, 90), SkinDisplayStatus.Waiting, "no cross-scene success");
    receipt.Reset();
    receipt.Begin(published, visit, 91);
    Check(!receipt.Accept(published, visit, published, matched, 91), "same fingerprint cannot revive a retired ticket");
    var retired = receipt.Ticket;
    Check(SkinActionRules.UsePeerAtlas("Knight", true, true), "confirmed legacy body includes Knight slash frames");
    Check(!SkinActionRules.UsePeerAtlas("Hornet CrestWeapon Dagger Cln", true, true), "legacy body cannot claim a shared crest override");
    Check(SkinActionRules.UsePeerAtlas("Hornet CrestWeapon Dagger Cln", false, true), "full variant can bind live weapon frames");
    Check(!SkinActionRules.UsePeerAtlas("Knight Slash Cln", false, false), "missing action atlas stays native");
    Check(!SkinActionRules.UsePeerAtlas("Bone Beast Child Call Cln", false, true), "shared world effects are local only");
    CheckEq(SkinActionRules.Display(4, 4, true, true, true), SkinDisplayStatus.Matched, "confirmed live override with complete body");
    CheckEq(SkinActionRules.Display(2, 2, true, true, true), SkinDisplayStatus.Matched, "only declared slots count");
    CheckEq(SkinActionRules.Display(4, 4, true, false, true), SkinDisplayStatus.Partial, "wrong live action cannot confirm a complete body");
    CheckEq(SkinActionRules.Display(4, 4, true, true, false), SkinDisplayStatus.Partial, "missing action cannot confirm a complete body");
    CheckEq(SkinActionRules.Display(3, 4, true, true, true), SkinDisplayStatus.Partial, "valid attack cannot mask incomplete body");
    CheckEq(SkinActionRules.Display(4, 4, false, false, false), SkinDisplayStatus.Failed, "empty live renderer cannot confirm an appearance");
    Check(receipt.Accept(published, visit, published, retired + ":Loading", 92), "old avatar still loading at release");
    receipt.Reset();
    Check(receipt.Read(published, visit, 93) == SkinDisplayStatus.Unknown &&
        !receipt.Accept(published, visit, published, retired + ":Matched", 93), "released avatar cannot finish a pending confirmation");
    foreach (var nextScope in new[] { visit, (77UL, 3, 4), (77UL, 5, 4), (78UL, 5, 4) })
    {
        Check(receipt.Begin(published, nextScope, 94) && receipt.Ticket != retired &&
            receipt.Read(published, nextScope, 94) == SkinDisplayStatus.Unknown, "pool reuse, either visit and reconnect require fresh confirmation");
        Check(receipt.Accept(published, nextScope, published, receipt.Ticket + ":Matched", 95) &&
            !receipt.Accept(published, nextScope, published, retired + ":Failed", 96) &&
            receipt.Read(published, nextScope, 96) == SkinDisplayStatus.Matched, "retired failure cannot supersede current appearance");
        retired = receipt.Ticket;
    }
    var multiNames = multiFound.Select(p => p.DisplayName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
    CheckEq(string.Join(",", multiNames), "AlphaSkin,BetaSkin,WrappedSkin,ZipSkin", "Skins library pack display names match child folders and ZIP");

    // 5b. Generic "Skins" library root containing ONLY 1 skin folder must still use child's name (NOT "Skins")
    string singleSkins = Path.Combine(tempRoot, "single", "Skins");
    Directory.CreateDirectory(Path.Combine(singleSkins, "OnlyOne", "Knight"));
    File.WriteAllBytes(Path.Combine(singleSkins, "OnlyOne", "Knight", "atlas0.png"), MakeMinimalPng(64, 64, 5));
    var singleFound = SkinCatalogRules.DiscoverFromRoots(new[] { singleSkins });
    CheckEq(singleFound.Count, 1, "Single-pack Skins library discovers 1 pack");
    CheckEq(singleFound[0].DisplayName, "OnlyOne", "Single-pack Skins library preserves child skin name instead of 'Skins'");

    // 5c. Direct unpacked skin folder passed directly as root still works at depth 0
    string directSkin = Path.Combine(tempRoot, "DirectHornet");
    Directory.CreateDirectory(Path.Combine(directSkin, "Knight"));
    File.WriteAllBytes(Path.Combine(directSkin, "Knight", "atlas0.png"), MakeMinimalPng(64, 64, 6));
    var directFound = SkinCatalogRules.DiscoverFromRoots(new[] { directSkin });
    CheckEq(directFound.Count, 1, "Direct skin folder root discovers 1 pack");
    CheckEq(directFound[0].DisplayName, "DirectHornet", "Direct skin folder uses its own folder name");
    Check(!budget.CanLoadSlashFirst(directFound[0]), "body-only pack starts with the body");
    string slashPath = Path.Combine(Directory.CreateDirectory(Path.Combine(directSkin, "Knight Slash Cln")).FullName, "atlas0.png");
    File.WriteAllBytes(slashPath, MakeMinimalPng(512, 1024, 7));
    var smallEffect = SkinCatalogRules.DiscoverFromRoots(new[] { directSkin }).Single();
    Check(budget.CanLoadSlashFirst(smallEffect), "a small slash effect can initialize the decoder");
    Check(!new SkinTextureBudget(4).CanLoadSlashFirst(smallEffect), "cold first upload respects its own peak");
    File.WriteAllBytes(Path.Combine(directSkin, "Knight", "atlas0.png"), MakeMinimalPng(4096, 4096, 8));
    Check(!new SkinTextureBudget(130).CanLoadSlashFirst(SkinCatalogRules.DiscoverFromRoots(new[] { directSkin }).Single()),
        "do not displace a body atlas for the effect");
    File.WriteAllBytes(slashPath, MakeMinimalPng(2048, 2048, 9));
    Check(!budget.CanLoadSlashFirst(SkinCatalogRules.DiscoverFromRoots(new[] { directSkin }).Single()), "large slash effects keep normal priority");

    // The same body in two layouts, with different theme files and reversed atlas order.
    string translated = Path.Combine(tempRoot, "05.月光");
    string body = Directory.CreateDirectory(Path.Combine(translated, "Knight")).FullName;
    Directory.CreateDirectory(Path.Combine(translated, "Hornet CrestWeapon Dagger Cln"));
    var first = MakeMinimalPng(512, 256, 10);
    var last = MakeMinimalPng(1, 1, 11);
    var dagger = MakeMinimalPng(128, 128, 13);
    File.WriteAllBytes(Path.Combine(body, "atlas0.png"), first);
    File.WriteAllBytes(Path.Combine(translated, "Hornet CrestWeapon Dagger Cln", "atlas0.png"), dagger);
    File.WriteAllBytes(Path.Combine(body, "Knight_atlas0.png"), last);
    File.WriteAllBytes(Path.Combine(body, "atlas31.png"), last);
    string archivePath = Path.Combine(tempRoot, "Moon.zip");
    using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
    {
        void Add(string path, byte[] bytes)
        {
            using var stream = zip.CreateEntry(path).Open();
            stream.Write(bytes);
        }
        Add("__MACOSX/Knight/atlas0.png", last);
        Add("a/b/c/Knight/atlas31.png", last);
        Add("a/b/c/Knight/Knight_atlas0.png", last);
        Add("a/b/c/Knight/atlas0.png", first);
        Add("a/b/c/Hornet CrestWeapon Dagger Cln/atlas0.png", dagger);
        Add("a/b/c/Knight/atlas1.png", first[..23]);
        Add("a/b/c/Knight/atlas2.png", MakeMinimalPng(1, 8193, 0));
        Add("a/b/c/Knight/old/atlas3.png", last);
        Add("a/b/c/HUD Cln/atlas0.png", last);
        Add("a/b/c/UI Journal Cln Data/atlas0.png", last);
        Add("a/b/c/Belltown House Cln/atlas0.png", last);
        Add("a/b/c/Hornet Boss Cln/atlas0.png", last);
        Add("a/b/c/Texture2D/sactx-Hornet-1234abcd.png", last);
    }
    string badZip = Path.Combine(tempRoot, "bad.zip");
    File.WriteAllBytes(badZip, first);
    string tooDeep = Path.Combine(tempRoot, "TooDeep.zip");
    using (var zip = ZipFile.Open(tooDeep, ZipArchiveMode.Create))
    using (var output = zip.CreateEntry("a/b/c/d/Knight/atlas0.png").Open()) output.Write(first);
    Check(!SkinCatalogRules.TryInspectZipPack(tooDeep, out var rejected) && rejected == null, "reject a fourth ZIP wrapper");
    Check(!SkinCatalogRules.TryInspectZipPack(badZip, out rejected) && rejected == null, "reject invalid ZIP without partial metadata");
    var copies = SkinCatalogRules.DiscoverFromRoots(new[] { badZip, archivePath, translated, archivePath, translated });
    CheckEq(copies.Count, 2, "skip corrupt archive and deduplicate repeated roots without dropping translations");
    var dir = copies[0];
    var zipPack = copies[1];
    Check(dir.DisplayName == "05.月光" && zipPack.DisplayName == "Moon" && zipPack.InnerPrefix == "a/b/c/", "sorted catalog and maximum ZIP wrapper depth");
    CheckEq(dir.Fingerprint, zipPack.Fingerprint, "body fingerprint independent of language, order, wrapper, storage and HUD");
    CheckEq(dir.AppearanceFingerprint, zipPack.AppearanceFingerprint,
        "appearance fingerprint independent of language, order and storage");
    Check(dir.AppearanceFingerprint != dir.Fingerprint, "appearance fingerprint includes core variation labels");
    foreach (var pack in copies)
    {
        var atlases = pack.Collections["knight"];
        Check(pack.HasHornetBody && atlases.Count == 2 && atlases.ContainsKey(31), $"only valid immediate atlases in {pack.Id}");
        Check(pack.ReadBytes(atlases[0], first.Length)?.SequenceEqual(first) == true && pack.ReadBytes(atlases[0], first.Length - 1) == null,
            $"exact file wins in either enumeration order, exact byte cap enforced in {pack.Id}");
        string location;
        Check(SkinAtlasSource.HasCurrentHeader(pack, atlases[0]), $"selector validates the current header for {pack.Id}");
        using (var source = SkinAtlasSource.Open(pack, atlases[0]))
        {
            location = source.Uri.LocalPath;
            Check(source.Uri.IsFile && source.Uri.IsLoopback && File.ReadAllBytes(location).SequenceEqual(first),
                $"threaded decoder gets verified local bytes for {pack.Id}");
            Check((location == Path.Combine(body, "atlas0.png")) == (pack == dir), $"only ZIP needs a temporary file for {pack.Id}");
        }
        Check(File.Exists(location) == (pack == dir), $"release preserves the original and removes the staged atlas for {pack.Id}");
        foreach (var stale in new[] {
            new SkinAssetEntry(atlases[0].RelativePath, first.Length - 1, 512, 256),
            new SkinAssetEntry(atlases[0].RelativePath, first.Length, 512, 255),
            new SkinAssetEntry(atlases[0].RelativePath, SkinCatalogRules.MaxAtlasBytes + 1, 512, 256) })
        {
            bool failed = false;
            Check(!SkinAtlasSource.HasCurrentHeader(pack, stale), $"selector detects a stale header for {pack.Id}");
            try { using var unexpected = SkinAtlasSource.Open(pack, stale); }
            catch (InvalidDataException) { failed = true; }
            Check(failed, $"reject a stale or over-budget decoder input for {pack.Id} ({stale.ByteLength}, {stale.Height})");
        }
    }
    Check(zipPack.HudCollectionCount == 2 && zipPack.WorldCollectionCount == 2 && zipPack.Texture2Ds.ContainsKey("sactx-Hornet"),
        "HUD, world, boss and texture metadata survive discovery");
    selection.Reset(dir);
    var corePublication = selection.Publication(true, true);
    selection.Reset(zipPack);
    CheckEq(selection.Publication(true, true).Fingerprint, corePublication.Fingerprint,
        "adding HUD, world, boss and Texture2D files leaves the published fingerprint unchanged");
    string themeDirectory = Path.Combine(tempRoot, "LocalTheme");
    foreach (string key in new[] { "HUD Cln", "Belltown House Cln", "Hornet Boss Cln" })
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(themeDirectory, key)).FullName, "atlas0.png"), last);
    var localTheme = SkinCatalogRules.DiscoverFromRoots(new[] { themeDirectory }).Single();
    selection.Reset(localTheme);
    Check(localTheme.CoreCollectionCount == 0 && selection.Publication(true, true) == ("", "") &&
        selection.Publication(true, false) == ("", ""), "theme-only choice announces neither name nor fingerprint to either protocol");
    Check(SkinMatch.Resolve(new[] { localTheme }, localTheme.DisplayName, "").Pack == null,
        "a local-only theme never matches an old remote name");

    // Two indistinguishable legacy IDs must survive the catalog scan and a reversed scan order.
    string twinRoot = Path.Combine(tempRoot, "variants", dir.DisplayName);
    foreach (string folder in new[] { "Knight", "Hornet CrestWeapon Dagger Cln" })
        Directory.CreateDirectory(Path.Combine(twinRoot, folder));
    File.WriteAllBytes(Path.Combine(twinRoot, "Knight", "atlas0.png"), first);
    File.WriteAllBytes(Path.Combine(twinRoot, "Knight", "atlas31.png"), last);
    File.WriteAllBytes(Path.Combine(twinRoot, "Hornet CrestWeapon Dagger Cln", "atlas0.png"), MakeMinimalPng(128, 128, 21));
    var twins = SkinCatalogRules.DiscoverFromRoots(new[] { translated, twinRoot, translated });
    var reversed = SkinCatalogRules.DiscoverFromRoots(new[] { twinRoot, translated });
    Check(twins.Count == 2 && twins[0].LegacyId == twins[1].LegacyId && twins[0].Id != twins[1].Id,
        "same name, same body and a different weapon survive deduplication");
    Check(twins.Select(p => p.Id).SequenceEqual(reversed.Select(p => p.Id)), "variant IDs are scan-order independent");
    foreach (var twin in twins)
    {
        string wire = SkinCatalogRules.EncodeNetworkFingerprint(twin, true);
        var restored = SkinCatalogRules.ResolveLocalSelection(reversed, twin.Id);
        Check(restored?.SourcePath == twin.SourcePath && SkinMatch.Resolve(reversed, "translated", wire).Pack == restored,
            "saved selection and negotiated appearance both restore the correct source");
        var otherTwin = twins.Single(p => p != twin);
        Check(SkinMatch.Resolve(new[] { otherTwin }, twin.DisplayName, wire) == (null, SkinDisplayStatus.Variant),
            "missing weapon variant has its own fallback even when names match");
        Check(SkinCatalogRules.ResolveRescannedSelection(twin, twin.Id, new SkinScan { Packs = { otherTwin } }).Result == SkinRescanResult.Removed,
            "removing a variant never selects its namesake");
    }
    Check(SkinCatalogRules.ResolveRescannedSelection(dir, dir.Id, new SkinScan { Packs = { zipPack } }).Pack == zipPack,
        "a unique relocated variant remains selected across language and storage changes");
    Check(SkinCatalogRules.ResolveLocalSelection(new[] { dir }, dir.LegacyId) == dir &&
        SkinCatalogRules.ResolveLocalSelection(twins, dir.LegacyId) == null &&
        SkinCatalogRules.ResolveLocalSelection(twins, "月光", true) == null, "reject ambiguous short IDs and partial commands");
    Check(SkinMatch.Resolve(twins, dir.DisplayName, dir.Fingerprint) == (null, SkinDisplayStatus.Ambiguous),
        "a legacy body fingerprint cannot pick a weapon variant");
    Check(SkinMatch.Resolve(copies, "anything", dir.Fingerprint).Status == SkinDisplayStatus.BodyOnly &&
        SkinMatch.Resolve(copies, dir.DisplayName, "").Status == SkinDisplayStatus.NameOnly, "flag limited legacy evidence");
    Check(SkinMatch.Resolve(twins, dir.DisplayName, "").Status == SkinDisplayStatus.Ambiguous,
        "duplicate legacy names carry no confirmation");
    Check(SkinMatch.Resolve(twins, dir.DisplayName, original.Fingerprint + dir.AppearanceFingerprint) == (null, SkinDisplayStatus.Conflict),
        "both parts of the negotiated identity must match");
    foreach (var (runtime, key) in new[] { (" Knight Data (Clone) ", "Knight"), ("UI Journal Cln", "UI Journal Cln Data") })
        Check(SkinCatalogRules.TryResolveCollectionMatch(zipPack.Collections, runtime, out var matches, out var resolved) &&
            resolved == key && ReferenceEquals(matches, zipPack.Collections[key]), $"resolve runtime alias {runtime}");
    Check(!SkinCatalogRules.TryResolveCollectionMatch(zipPack.Collections, "Knight Slash", out var absent, out string absentKey) &&
        absent == null && absentKey == "", "unrelated collection never gets a partial match");

    File.WriteAllBytes(Path.Combine(body, "atlas31.png"), MakeMinimalPng(1, 1, 12));
    var changed = SkinCatalogRules.DiscoverFromRoots(new[] { translated }).Single();
    Check(changed.Id != dir.Id && changed.Fingerprint != dir.Fingerprint, "same-size edit to the final body atlas invalidates the ID");
    Check(changed.AppearanceFingerprint != dir.AppearanceFingerprint, "body edits also invalidate the appearance fingerprint");
    Check(SkinCatalogRules.ResolveRescannedSelection(dir, dir.Id, new SkinScan { Packs = { zipPack, changed } }).Pack == changed,
        "an update at the selected source wins over a moved copy of the previous content");
    Check(SkinCatalogRules.ResolveRescannedSelection(null, dir.Id, new SkinScan { Packs = { zipPack } }).Pack == zipPack,
        "full ID uniquely resolves an offline rename");
    Check(SkinCatalogRules.ResolveRescannedSelection(null, dir.LegacyId, new SkinScan { Packs = { twins[0], twins[1] } }).Result == SkinRescanResult.Ambiguous,
        "ambiguous short IDs prompt for a new choice on startup");
    Check(SkinCatalogRules.ResolveRescannedSelection(null, dir.Id, new SkinScan { Packs = { changed } }).Result == SkinRescanResult.Ambiguous,
        "a changed same-name pack cannot establish source identity at startup");
    Check(!SkinCatalogRules.Scan(new[] { archivePath }).Complete, "a corrupt ZIP slot cannot produce a successful partial rescan");
    Check(!SkinCatalogRules.Scan(new[] { badZip }).Complete, "an unreadable ZIP is not a deletion");
    var missingRoot = SkinCatalogRules.Scan(new[] { Path.Combine(tempRoot, "offline") });
    Check(!missingRoot.Complete && SkinCatalogRules.ResolveRescannedSelection(null, dir.Id, missingRoot).Result == SkinRescanResult.Incomplete,
        "an offline library must not invalidate a saved selection");

    string library = Directory.CreateDirectory(Path.Combine(tempRoot, "rescan")).FullName;
    string sourceFolder = Directory.CreateDirectory(Path.Combine(library, "Selected", "Knight")).FullName;
    string primary = Path.Combine(sourceFolder, "atlas0.png");
    string secondary = Path.Combine(sourceFolder, "atlas1.png");
    byte[] complete = first.Concat(new byte[] { 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130 }).ToArray();
    File.WriteAllBytes(primary, complete);
    File.WriteAllBytes(secondary, complete);
    var fresh = SkinCatalogRules.Scan(new[] { library });
    var current = fresh.Packs.Single();
    Check(fresh.Complete && SkinCatalogRules.ResolveRescannedSelection(null, current.Id, fresh).Pack == current,
        "saved full ID survives a successful rescan");
    string strictZip = Path.Combine(tempRoot, "complete.zip");
    using (var zip = ZipFile.Open(strictZip, ZipArchiveMode.Create))
        foreach (int slot in new[] { 1, 0 })
        {
            using var output = zip.CreateEntry($"wrap/Knight/atlas{slot}.png").Open();
            output.Write(complete);
        }
    var archived = SkinCatalogRules.Scan(new[] { strictZip });
    Check(archived.Complete && SkinCatalogRules.ResolveRescannedSelection(current, current.Id, archived).Pack == archived.Packs.Single(),
        "complete wrapped archive keeps the directory's exact body and appearance identity");
    using (var opened = SkinAtlasSource.Open(archived.Packs[0], archived.Packs[0].Collections["Knight"][0]))
        Check(File.ReadAllBytes(opened.Uri.LocalPath).SequenceEqual(complete), "verified archive survives the worker content check");
    string boundary = Directory.CreateDirectory(Path.Combine(tempRoot, "boundary", "Knight")).FullName;
    foreach (int size in new[] { 65535, 65536, 65537, 65547, 65548 })
    {
        var data = new byte[size];
        first.CopyTo(data, 0);
        complete[^12..].CopyTo(data, size - 12);
        File.WriteAllBytes(Path.Combine(boundary, "atlas0.png"), data);
        var bounded = SkinCatalogRules.Scan(new[] { Path.GetDirectoryName(boundary)! });
        Check(bounded.Complete && bounded.Packs.Single().HasHornetBody, $"end marker around the stream buffer boundary: {size}");
    }
    SkinRescanResult Rescan() => SkinCatalogRules.ResolveRescannedSelection(current, current.Id,
        SkinCatalogRules.Scan(new[] { library }, current)).Result;
    using (File.Open(secondary, FileMode.Open, FileAccess.Write, FileShare.None))
        Check(Rescan() == SkinRescanResult.Incomplete, "inaccessible non-primary file invalidates the scan");
    foreach (var bytes in new[] { Array.Empty<byte>(), first[..23], complete[..^1] })
    {
        File.WriteAllBytes(secondary, bytes);
        Check(Rescan() == SkinRescanResult.Incomplete, "invalid header or truncated body is not a usable replacement");
    }
    File.Delete(secondary);
    Check(Rescan() == SkinRescanResult.Incomplete, "partially copied body retains the original selection");
    File.Delete(primary);
    Check(Rescan() == SkinRescanResult.Incomplete, "empty existing source is not a confirmed deletion");
    File.WriteAllBytes(primary, complete);
    complete[31] ^= 1;
    File.WriteAllBytes(secondary, complete);
    bool staleRejected = false;
    try { using var unexpected = SkinAtlasSource.Open(current, current.Collections["Knight"][1]); }
    catch (InvalidDataException) { staleRejected = true; }
    Check(staleRejected && Rescan() == SkinRescanResult.Ready, "same-length post-scan edit requires fresh metadata before decode");
    complete[31] ^= 1;
    File.WriteAllBytes(secondary, complete);
    Directory.Move(current.SourcePath, Path.Combine(library, "Moved"));
    Check(Rescan() == SkinRescanResult.Ready, "one relocated body still resolves");
    string duplicate = Directory.CreateDirectory(Path.Combine(library, "Copy", "Knight")).FullName;
    foreach (int i in new[] { 0, 1 }) File.WriteAllBytes(Path.Combine(duplicate, $"atlas{i}.png"), complete);
    Check(Rescan() == SkinRescanResult.Ambiguous, "two relocated bodies cannot choose for the player");
    Directory.Delete(Path.Combine(library, "Moved"), true);
    Directory.Delete(Path.Combine(library, "Copy"), true);
    Check(Rescan() == SkinRescanResult.Removed, "empty readable library confirms deletion");
    selection.Reset(current);
    selection.Browse(changed, 10);
    selection.Reset(current);
    Check(selection.Advance(12, changed, false, true, true) == SkinSelectionChange.None && selection.Committed == current &&
        selection.Publication(false, true) == ("", ""), "rescan invalidates the pending preview and keeps private publications empty");
    var peers = new[] { changed, zipPack };
    Check(ReferenceEquals(SkinCatalogRules.ResolveRemoteSkin(peers, dir.DisplayName, dir.Fingerprint.ToUpperInvariant()), zipPack),
        "translated fingerprint wins over a conflicting exact name");
    Check(ReferenceEquals(SkinCatalogRules.ResolveRemoteSkin(peers, dir.DisplayName,
        SkinCatalogRules.EncodeNetworkFingerprint(dir, includeAppearance: true)), zipPack),
        "negotiated appearance fingerprint selects the exact core variant");
    Check(SkinCatalogRules.ResolveRemoteSkin(new[] { changed }, dir.DisplayName, dir.Fingerprint) == null,
        "same-name body fingerprint conflict never falls back to name");
    Check(SkinCatalogRules.ResolveRemoteSkin(new[] { dir, changed }, dir.DisplayName, "") == null,
        "legacy name-only matching rejects ambiguous candidates");
    Check(ReferenceEquals(SkinCatalogRules.ResolveRemoteSkin(peers, changed.Id, ""), changed), "exact ID fallback");
    Check(ReferenceEquals(SkinCatalogRules.ResolveRemoteSkin(peers, " 02-月光 ", null), changed), "normalized name fallback");
    Check(SkinCatalogRules.ResolveRemoteSkin(peers, "Moonlight", "missing") == null, "uninstalled skin never matches by substring");
    File.Delete(archivePath);
    File.Delete(Path.Combine(body, "atlas0.png"));
    Check(copies.All(p => p.ReadBytes(p.Collections["Knight"][0]) == null), "discovery releases files and missing assets fall back safely");

    if (args.Contains("--perf")) SkinPerformance.Run(tempRoot, first, Check);
}
finally
{
    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
}

// 5d. Read-only check against local Steam SilkConnect/Skins folder when present
string localSteamSkins = Path.Combine(Environment.GetEnvironmentVariable("SILKSONG_PATH") ??
    @"E:\SteamLibrary\steamapps\common\Hollow Knight Silksong", "BepInEx", "plugins", "SilkConnect", "Skins");
if (Directory.Exists(localSteamSkins))
{
    var installed = SkinCatalogRules.DiscoverFromRoots(new[] { localSteamSkins });
    Console.WriteLine($"Local Steam SilkConnect/Skins discovered {installed.Count} packs: " +
        string.Join(", ", installed.Select(p => $"{p.DisplayName}#{p.Fingerprint.Substring(0, 6)}")));
    if (Directory.GetDirectories(localSteamSkins).Length >= 3)
    {
        Check(installed.Count >= 3, "Local Steam SilkConnect/Skins discovers all installed skin packs");
        Check(installed.All(p => !string.Equals(p.DisplayName, "Skins", StringComparison.OrdinalIgnoreCase)),
            "No pack is misnamed 'Skins'");
    }
}

Console.WriteLine($"SkinRules passed {checks} checks.");

sealed class FragmentedStream(byte[] bytes) : MemoryStream(bytes)
{
    public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(3, count));
}
