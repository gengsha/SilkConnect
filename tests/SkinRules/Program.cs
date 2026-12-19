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
        Console.Error.WriteLine($"FAIL [{checks}]: {label}");
        Environment.Exit(1);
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

// 4. Optional local skin-pack sample verification (enabled when SILKCONNECT_SKIN_SAMPLE_DIR is set)
string sampleDir = Environment.GetEnvironmentVariable("SILKCONNECT_SKIN_SAMPLE_DIR") ?? "";
string vampireZh = string.IsNullOrWhiteSpace(sampleDir) ? "" : Path.Combine(sampleDir, "05.吸血鬼.zip");
string vampireEn = string.IsNullOrWhiteSpace(sampleDir) ? "" : Path.Combine(sampleDir, "Vampire Hornet Skin 1.1-856-1-1-1766003069.zip");
string pureVessel = string.IsNullOrWhiteSpace(sampleDir) ? "" : Path.Combine(sampleDir, "Fiendlords PureVessle.zip");
string miyabiDir = string.IsNullOrWhiteSpace(sampleDir) ? "" : Path.Combine(sampleDir, "丝之歌x星见雅皮肤2.0");

if (sampleDir.Length > 0 && File.Exists(vampireZh) && File.Exists(vampireEn) && File.Exists(pureVessel) && Directory.Exists(miyabiDir))
{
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

// 5. Regression tests for library directories ("Skins\") containing multiple/single unpacked skins & ZIPs
byte[] MakeMinimalPng(int width, int height, byte salt)
{
    var png = new byte[32];
    png[0] = 137; png[1] = 80; png[2] = 78; png[3] = 71;
    png[4] = 13; png[5] = 10; png[6] = 26; png[7] = 10;
    png[12] = (byte)'I'; png[13] = (byte)'H'; png[14] = (byte)'D'; png[15] = (byte)'R';
    png[16] = (byte)(width >> 24); png[17] = (byte)(width >> 16); png[18] = (byte)(width >> 8); png[19] = (byte)width;
    png[20] = (byte)(height >> 24); png[21] = (byte)(height >> 16); png[22] = (byte)(height >> 8); png[23] = (byte)height;
    png[24] = salt;
    return png;
}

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
}
finally
{
    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
}

// 5d. Read-only check against local Steam SilkConnect/Skins folder when present
string localSteamSkins = @"E:\SteamLibrary\steamapps\common\Hollow Knight Silksong\BepInEx\plugins\SilkConnect\Skins";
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
