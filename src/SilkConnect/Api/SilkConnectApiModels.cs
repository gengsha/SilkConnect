// Pure C# public extension API data models, damage sanitization rules, and extension page registry.
// Zero Unity/SSMP dependencies so ApiRules can unit-test every invariant standalone.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SilkConnect.Api;

public readonly struct SilkPeerSnapshot
{
    public ushort PlayerId { get; }
    public string Name { get; }
    public string Scene { get; }
    public int Visit { get; }
    public int Slot { get; }
    public bool IsConnected { get; }
    public bool IsSameScene { get; }

    public SilkPeerSnapshot(
        ushort playerId,
        string name,
        string scene,
        int visit,
        int slot,
        bool isConnected,
        bool isSameScene)
    {
        PlayerId = playerId;
        Name = name ?? "";
        Scene = scene ?? "";
        Visit = visit;
        Slot = slot;
        IsConnected = isConnected;
        IsSameScene = isSameScene;
    }
}

public readonly struct SilkPeerVitals
{
    public ushort PlayerId { get; }
    public int Health { get; }
    public int MaxHealth { get; }
    public int TemporaryHealth { get; }
    public bool Dead { get; }
    public bool HasPosition { get; }
    public float X { get; }
    public float Y { get; }
    public float AgeSeconds { get; }

    public SilkPeerVitals(
        ushort playerId,
        int health,
        int maxHealth,
        int temporaryHealth,
        bool dead,
        bool hasPosition,
        float x,
        float y,
        float ageSeconds)
    {
        PlayerId = playerId;
        Health = health;
        MaxHealth = maxHealth;
        TemporaryHealth = temporaryHealth;
        Dead = dead;
        HasPosition = hasPosition;
        X = x;
        Y = y;
        AgeSeconds = ageSeconds;
    }
}

public readonly struct SilkMeleeClashEvent
{
    public ushort PlayerId { get; }
    public bool IsLocal { get; }
    public float X { get; }
    public float Y { get; }
    public bool SmallClash { get; }

    public SilkMeleeClashEvent(ushort playerId, bool isLocal, float x, float y, bool smallClash)
    {
        PlayerId = playerId;
        IsLocal = isLocal;
        X = x;
        Y = y;
        SmallClash = smallClash;
    }
}

public enum SilkReviveReason : byte
{
    Needle = 0,
    BossVictory = 1,
    BenchExhaustion = 2
}

public readonly struct SilkRescueRevivedEvent
{
    public ushort PlayerId { get; }
    public bool IsLocal { get; }
    public uint Serial { get; }
    public float X { get; }
    public float Y { get; }
    public SilkReviveReason Reason { get; }

    public SilkRescueRevivedEvent(
        ushort playerId,
        bool isLocal,
        uint serial,
        float x,
        float y,
        SilkReviveReason reason)
    {
        PlayerId = playerId;
        IsLocal = isLocal;
        Serial = serial;
        X = x;
        Y = y;
        Reason = reason;
    }
}

public enum SilkExtensionSettingKind : byte
{
    Toggle = 0,
    Choice = 1
}

public enum SilkExtensionSettingCategory : byte
{
    Local = 0,
    HostRule = 1
}

public sealed class SilkExtensionSettingItem
{
    public string Id { get; }
    public string Label { get; }
    public string Description { get; }
    public SilkExtensionSettingCategory Category { get; }
    public SilkExtensionSettingKind Kind { get; }
    public string[] ChoiceLabels { get; }
    public Func<int> GetIndex { get; }
    public Action<int> SetIndex { get; }
    public Func<bool>? IsEditable { get; }
    public bool Indented { get; }

    public SilkExtensionSettingItem(
        string id,
        string label,
        string description,
        SilkExtensionSettingCategory category,
        SilkExtensionSettingKind kind,
        string[] choiceLabels,
        Func<int> getIndex,
        Action<int> setIndex,
        Func<bool>? isEditable = null,
        bool indented = false)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Setting id is required.", nameof(id));
        if (string.IsNullOrWhiteSpace(label)) throw new ArgumentException("Setting label is required.", nameof(label));
        if (choiceLabels == null || choiceLabels.Length == 0)
            throw new ArgumentException("At least one choice label is required.", nameof(choiceLabels));
        Id = id.Trim();
        Label = label;
        Description = description ?? "";
        Category = category;
        Kind = kind;
        ChoiceLabels = choiceLabels.ToArray();
        GetIndex = getIndex ?? throw new ArgumentNullException(nameof(getIndex));
        SetIndex = setIndex ?? throw new ArgumentNullException(nameof(setIndex));
        IsEditable = isEditable;
        Indented = indented;
    }

    public int ReadClampedIndex()
    {
        int raw = GetIndex();
        if (raw < 0) return 0;
        if (raw >= ChoiceLabels.Length) return ChoiceLabels.Length - 1;
        return raw;
    }

    public static SilkExtensionSettingItem Toggle(
        string id,
        string label,
        string description,
        SilkExtensionSettingCategory category,
        Func<bool> getValue,
        Action<bool> setValue,
        Func<bool>? isEditable = null,
        bool indented = false,
        string offLabel = "关闭",
        string onLabel = "开启")
    {
        if (getValue == null) throw new ArgumentNullException(nameof(getValue));
        if (setValue == null) throw new ArgumentNullException(nameof(setValue));
        return new SilkExtensionSettingItem(
            id,
            label,
            description,
            category,
            SilkExtensionSettingKind.Toggle,
            new[] { offLabel, onLabel },
            () => getValue() ? 1 : 0,
            idx => setValue(idx != 0),
            isEditable,
            indented);
    }
}

public sealed class SilkExtensionPageDescriptor
{
    public string Id { get; }
    public string Title { get; }
    public string EntryLabel { get; }
    public string EntryDescription { get; }
    public string AttributionNotice { get; }
    public Func<string>? GetStatusBanner { get; }
    public Func<IReadOnlyList<SilkExtensionSettingItem>> GetItems { get; }
    public Action? OnOpened { get; }
    public Action? OnClosed { get; }

    public SilkExtensionPageDescriptor(
        string id,
        string title,
        string entryLabel,
        string entryDescription,
        string attributionNotice,
        Func<IReadOnlyList<SilkExtensionSettingItem>> getItems,
        Func<string>? getStatusBanner = null,
        Action? onOpened = null,
        Action? onClosed = null)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Extension page id is required.", nameof(id));
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("Extension page title is required.", nameof(title));
        if (string.IsNullOrWhiteSpace(entryLabel)) throw new ArgumentException("Entry label is required.", nameof(entryLabel));
        Id = id.Trim();
        Title = title.Trim();
        EntryLabel = entryLabel.Trim();
        EntryDescription = entryDescription ?? "";
        AttributionNotice = attributionNotice ?? "";
        GetItems = getItems ?? throw new ArgumentNullException(nameof(getItems));
        GetStatusBanner = getStatusBanner;
        OnOpened = onOpened;
        OnClosed = onClosed;
    }
}

public static class SilkCoopDamageSanitizer
{
    public const int MaxBonusDamage = 10000;

    public static bool TryNormalizeBonusDamage(int rawDamage, float multiplier, out int effectiveDamage)
    {
        effectiveDamage = 0;
        if (rawDamage <= 0 || float.IsNaN(multiplier) || float.IsInfinity(multiplier) || multiplier <= 0f)
            return false;
        double scaled = rawDamage * (double)multiplier;
        if (double.IsNaN(scaled) || double.IsInfinity(scaled) || scaled <= 0.0)
            return false;
        int rounded = (int)Math.Round(scaled, MidpointRounding.AwayFromZero);
        if (rounded <= 0) return false;
        effectiveDamage = rounded > MaxBonusDamage ? MaxBonusDamage : rounded;
        return true;
    }

    public static int StripRapidMask(int specialTypeBits, int rapidDecayMask) =>
        specialTypeBits & ~rapidDecayMask;
}

public static class SilkExtensionRegistry
{
    private static readonly object Sync = new();
    private static readonly List<SilkExtensionPageDescriptor> RegisteredPages = new();
    private static int version;

    public static int Version
    {
        get { lock (Sync) return version; }
    }

    public static int Count
    {
        get { lock (Sync) return RegisteredPages.Count; }
    }

    public static bool Register(SilkExtensionPageDescriptor page)
    {
        if (page == null) throw new ArgumentNullException(nameof(page));
        lock (Sync)
        {
            for (int i = 0; i < RegisteredPages.Count; i++)
            {
                if (string.Equals(RegisteredPages[i].Id, page.Id, StringComparison.Ordinal))
                {
                    RegisteredPages[i] = page;
                    version++;
                    return false;
                }
            }
            RegisteredPages.Add(page);
            RegisteredPages.Sort((a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id));
            version++;
            return true;
        }
    }

    public static bool Unregister(string pageId)
    {
        if (string.IsNullOrWhiteSpace(pageId)) return false;
        lock (Sync)
        {
            int removed = RegisteredPages.RemoveAll(p => string.Equals(p.Id, pageId.Trim(), StringComparison.Ordinal));
            if (removed > 0) version++;
            return removed > 0;
        }
    }

    public static SilkExtensionPageDescriptor[] Snapshot()
    {
        lock (Sync) return RegisteredPages.ToArray();
    }

    public static SilkExtensionPageDescriptor? Find(string pageId)
    {
        if (string.IsNullOrWhiteSpace(pageId)) return null;
        lock (Sync)
            return RegisteredPages.FirstOrDefault(p => string.Equals(p.Id, pageId.Trim(), StringComparison.Ordinal));
    }

    public static bool IsSettingLocked(SilkExtensionSettingCategory category, bool isConnectedOrHosting, bool inHostLaunchPrompt) =>
        category == SilkExtensionSettingCategory.HostRule && isConnectedOrHosting && !inHostLaunchPrompt;

    public static void ClearForTests()
    {
        lock (Sync)
        {
            RegisteredPages.Clear();
            version++;
        }
    }
}

public static class SilkExtensionTransportRules
{
    public const int MaxChannelLength = 64;
    public const int MaxPayloadBytes = 2048;

    public static bool IsValidChannel(string? channel)
    {
        if (string.IsNullOrWhiteSpace(channel) || channel.Length > MaxChannelLength) return false;
        for (int i = 0; i < channel.Length; i++)
        {
            char c = channel[i];
            if (char.IsControl(c) || char.IsWhiteSpace(c)) return false;
        }
        return true;
    }

    public static bool IsValidPayload(byte[]? payload) =>
        payload != null && payload.Length <= MaxPayloadBytes;
}
