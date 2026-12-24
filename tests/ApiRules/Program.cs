using System;
using System.Collections.Generic;
using SilkConnect.Api;

int passed = 0;

void Check(bool condition, string message)
{
    if (!condition) throw new Exception("ApiRules check failed: " + message);
    passed++;
}

// 1. Extension registry ordering, dedup, replacement, and unregistration.
SilkExtensionRegistry.ClearForTests();
int v0 = SilkExtensionRegistry.Version;
Check(SilkExtensionRegistry.Count == 0, "Registry starts empty");

bool toggleValue = true;
int choiceValue = 1;
var pageB = new SilkExtensionPageDescriptor(
    "org.test.beta",
    "Beta Extension",
    "Beta Entry",
    "Beta Desc",
    "Attribution Beta",
    () => new List<SilkExtensionSettingItem>
    {
        SilkExtensionSettingItem.Toggle("b.flag", "Flag", "Desc", SilkExtensionSettingCategory.HostRule,
            () => toggleValue, v => toggleValue = v)
    });
var pageA = new SilkExtensionPageDescriptor(
    "org.test.alpha",
    "Alpha Extension",
    "Alpha Entry",
    "Alpha Desc",
    "Attribution Alpha",
    () => new List<SilkExtensionSettingItem>
    {
        new("a.key", "Key", "Desc", SilkExtensionSettingCategory.Local, SilkExtensionSettingKind.Choice,
            new[] { "G", "H", "V" }, () => choiceValue, v => choiceValue = v)
    });

Check(SilkExtensionRegistry.Register(pageB), "First register returns true");
Check(SilkExtensionRegistry.Register(pageA), "Second register returns true");
Check(SilkExtensionRegistry.Count == 2, "Count is 2");
Check(SilkExtensionRegistry.Version > v0, "Version incremented on register");

var snap = SilkExtensionRegistry.Snapshot();
Check(snap.Length == 2 && snap[0].Id == "org.test.alpha" && snap[1].Id == "org.test.beta",
    "Pages sorted deterministically by Id");

var pageAUpdated = new SilkExtensionPageDescriptor(
    "org.test.alpha",
    "Alpha Updated",
    "Alpha Entry 2",
    "Desc 2",
    "Attribution Alpha 2",
    () => Array.Empty<SilkExtensionSettingItem>());
Check(!SilkExtensionRegistry.Register(pageAUpdated), "Re-registering same Id replaces and returns false");
Check(SilkExtensionRegistry.Count == 2, "Count remains 2 after replace");
Check(SilkExtensionRegistry.Find("org.test.alpha")?.Title == "Alpha Updated", "Replacement updated descriptor");

Check(SilkExtensionRegistry.Unregister("org.test.beta"), "Unregister existing returns true");
Check(!SilkExtensionRegistry.Unregister("org.test.beta"), "Unregister missing returns false");
Check(SilkExtensionRegistry.Count == 1, "Count is 1 after unregister");

// 2. Host rule lock semantics.
Check(!SilkExtensionRegistry.IsSettingLocked(SilkExtensionSettingCategory.Local, true, false),
    "Local setting never locks while connected");
Check(SilkExtensionRegistry.IsSettingLocked(SilkExtensionSettingCategory.HostRule, true, false),
    "HostRule locks while connected outside host launch prompt");
Check(!SilkExtensionRegistry.IsSettingLocked(SilkExtensionSettingCategory.HostRule, true, true),
    "HostRule stays editable inside host launch prompt");
Check(!SilkExtensionRegistry.IsSettingLocked(SilkExtensionSettingCategory.HostRule, false, false),
    "HostRule stays editable while offline");

// 3. Setting item index clamping & toggle helper.
var choiceItem = pageA.GetItems()[0];
choiceValue = -5;
Check(choiceItem.ReadClampedIndex() == 0, "Negative index clamps to 0");
choiceValue = 99;
Check(choiceItem.ReadClampedIndex() == 2, "Overflow index clamps to last choice");
choiceItem.SetIndex(1);
Check(choiceValue == 1, "Choice setter writes value");

var toggleItem = pageB.GetItems()[0];
Check(toggleItem.ReadClampedIndex() == 1, "Toggle true maps to 1");
toggleItem.SetIndex(0);
Check(!toggleValue && toggleItem.ReadClampedIndex() == 0, "Toggle false maps to 0");

// 4. Co-op bonus damage sanitizer (rapid decay stripping + bounds).
Check(SilkCoopDamageSanitizer.TryNormalizeBonusDamage(15, 1.0f, out int dmg1) && dmg1 == 15,
    "Valid damage passes unchanged");
Check(SilkCoopDamageSanitizer.TryNormalizeBonusDamage(15, 2.2f, out int dmg2) && dmg2 == 33,
    "Fractional multiplier rounds away from zero");
Check(SilkCoopDamageSanitizer.TryNormalizeBonusDamage(50000, 1.0f, out int dmg3) && dmg3 == SilkCoopDamageSanitizer.MaxBonusDamage,
    "Excessive damage clamps to MaxBonusDamage");
Check(!SilkCoopDamageSanitizer.TryNormalizeBonusDamage(0, 1.0f, out _), "Zero damage rejected");
Check(!SilkCoopDamageSanitizer.TryNormalizeBonusDamage(-5, 1.0f, out _), "Negative damage rejected");
Check(!SilkCoopDamageSanitizer.TryNormalizeBonusDamage(10, float.NaN, out _), "NaN multiplier rejected");
Check(!SilkCoopDamageSanitizer.TryNormalizeBonusDamage(10, float.PositiveInfinity, out _), "Infinity multiplier rejected");

const int rapidMask = 0x100 | 0x200 | 0x400;
const int preservedFlag = 0x004;
int stripped = SilkCoopDamageSanitizer.StripRapidMask(rapidMask | preservedFlag, rapidMask);
Check(stripped == preservedFlag, "Rapid decay flags stripped while preserving unrelated flags");

// 5. Value structs sanity.
var peer = new SilkPeerSnapshot(7, "Hornet2", "Tut_01", 3, 1, true, true);
Check(peer.PlayerId == 7 && peer.Name == "Hornet2" && peer.IsSameScene, "Peer snapshot preserves fields");
var vitals = new SilkPeerVitals(7, 4, 5, 1, false, true, 12.5f, -3.5f, 0.2f);
Check(vitals.Health == 4 && vitals.MaxHealth == 5 && vitals.TemporaryHealth == 1 && !vitals.Dead, "Vitals snapshot preserves fields");
var clash = new SilkMeleeClashEvent(7, false, 1.5f, 2.5f, true);
Check(clash.PlayerId == 7 && !clash.IsLocal && clash.SmallClash, "Clash event preserves fields");
var rev = new SilkRescueRevivedEvent(7, true, 9, 3f, 4f, SilkReviveReason.Needle);
Check(rev.IsLocal && rev.Serial == 9 && rev.Reason == SilkReviveReason.Needle, "Revived event preserves fields");

// 6. Extension transport channel & payload bounds.
Check(SilkExtensionTransportRules.IsValidChannel("org.silkconnect.coopactions"), "Valid channel accepted");
Check(!SilkExtensionTransportRules.IsValidChannel(""), "Empty channel rejected");
Check(!SilkExtensionTransportRules.IsValidChannel("has space"), "Whitespace channel rejected");
Check(!SilkExtensionTransportRules.IsValidChannel(new string('a', SilkExtensionTransportRules.MaxChannelLength + 1)),
    "Overlong channel rejected");
Check(SilkExtensionTransportRules.IsValidPayload(Array.Empty<byte>()), "Empty payload accepted");
Check(SilkExtensionTransportRules.IsValidPayload(new byte[SilkExtensionTransportRules.MaxPayloadBytes]), "Max payload accepted");
Check(!SilkExtensionTransportRules.IsValidPayload(new byte[SilkExtensionTransportRules.MaxPayloadBytes + 1]),
    "Oversized payload rejected");
Check(!SilkExtensionTransportRules.IsValidPayload(null), "Null payload rejected");

SilkExtensionRegistry.ClearForTests();
Console.WriteLine($"ApiRules: {passed} checks passed.");
