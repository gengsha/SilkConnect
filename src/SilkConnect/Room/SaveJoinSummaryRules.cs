using System;
using System.Collections.Generic;

namespace SilkConnect.Room;

internal readonly struct SaveJoinSummarySnapshot
{
    internal int Slot { get; }
    internal bool IsNewGame { get; }
    internal bool IsSteelSoul { get; }
    internal int ActNumber { get; }
    internal int KeyAbilityCount { get; }
    internal int KeyAbilityTotal { get; }
    internal int MaxHealth { get; }
    internal float PlayTimeSeconds { get; }
    internal bool HasCompletionPercent { get; }
    internal float CompletionPercent { get; }
    internal bool HasFullPlayerData { get; }

    internal SaveJoinSummarySnapshot(
        int slot,
        bool isNewGame,
        bool isSteelSoul,
        int actNumber,
        int keyAbilityCount,
        int keyAbilityTotal,
        int maxHealth,
        float playTimeSeconds,
        bool hasCompletionPercent,
        float completionPercent,
        bool hasFullPlayerData)
    {
        Slot = slot;
        IsNewGame = isNewGame;
        IsSteelSoul = isSteelSoul;
        ActNumber = actNumber;
        KeyAbilityCount = keyAbilityCount;
        KeyAbilityTotal = keyAbilityTotal;
        MaxHealth = maxHealth;
        PlayTimeSeconds = playTimeSeconds;
        HasCompletionPercent = hasCompletionPercent;
        CompletionPercent = completionPercent;
        HasFullPlayerData = hasFullPlayerData;
    }
}

internal static class SaveJoinSummaryRules
{
    internal const int TotalKeyAbilities = 8;

    internal static int ResolveAct(
        bool blackThreadWorld,
        bool act3WokeUp,
        bool act3EnclaveWakeCompleted,
        bool citadelWoken,
        bool visitedEnclave,
        bool defeatedLastJudge,
        bool seenLastJudgeGateOpen,
        bool defeatedCogworkDancers,
        bool hasHarpoonDash,
        bool hasDoubleJump,
        bool hasMelodyArchitect,
        bool hasMelodyConductor,
        bool hasMelodyLibrarian)
    {
        if (blackThreadWorld || act3WokeUp || act3EnclaveWakeCompleted) return 3;
        if (citadelWoken || visitedEnclave || defeatedLastJudge || seenLastJudgeGateOpen ||
            defeatedCogworkDancers || hasHarpoonDash || hasDoubleJump ||
            hasMelodyArchitect || hasMelodyConductor || hasMelodyLibrarian)
            return 2;
        return 1;
    }

    internal static int CountKeyAbilities(
        bool hasDash,
        bool hasWalljump,
        bool hasBrolly,
        bool hasNeedolin,
        bool hasHarpoonDash,
        bool hasDoubleJump,
        bool hasChargeSlash,
        bool hasSuperJump)
    {
        int count = 0;
        if (hasDash) count++;
        if (hasWalljump) count++;
        if (hasBrolly) count++;
        if (hasNeedolin) count++;
        if (hasHarpoonDash) count++;
        if (hasDoubleJump) count++;
        if (hasChargeSlash) count++;
        if (hasSuperJump) count++;
        return count;
    }

    internal static string FormatPlaytime(float seconds)
    {
        if (float.IsNaN(seconds) || float.IsInfinity(seconds) || seconds < 0f) seconds = 0f;
        int totalMinutes = (int)(seconds / 60f);
        int hours = totalMinutes / 60;
        int minutes = totalMinutes % 60;
        return $"{hours:D2}:{minutes:D2}";
    }

    internal static string FormatSummary(SaveJoinSummarySnapshot s, string language)
    {
        string lang = string.Equals(language, "ZH", StringComparison.OrdinalIgnoreCase) ? "ZH"
            : string.Equals(language, "JA", StringComparison.OrdinalIgnoreCase) ? "JA"
            : "EN";

        var parts = new List<string>(6);
        if (s.IsNewGame)
        {
            parts.Add(s.Slot is >= 1 and <= 4
                ? lang switch
                {
                    "ZH" => $"新存档（槽位 {s.Slot}）",
                    "JA" => $"新規セーブ（スロット {s.Slot}）",
                    _ => $"New save (Slot {s.Slot})"
                }
                : lang switch
                {
                    "ZH" => "新存档",
                    "JA" => "新規セーブ",
                    _ => "New save"
                });
            parts.Add(lang switch
            {
                "ZH" => s.IsSteelSoul ? "钢魂模式" : "普通模式",
                "JA" => s.IsSteelSoul ? "スティールソウル" : "通常モード",
                _ => s.IsSteelSoul ? "Steel Soul" : "Normal"
            });
            parts.Add(lang switch
            {
                "ZH" => "第 1 幕",
                "JA" => "第 1 幕",
                _ => "Act 1"
            });
            parts.Add(lang switch
            {
                "ZH" => $"关键能力 0/{s.KeyAbilityTotal}",
                "JA" => $"能力 0/{s.KeyAbilityTotal}",
                _ => $"Abilities 0/{s.KeyAbilityTotal}"
            });
            return string.Join(" · ", parts);
        }

        if (s.Slot is >= 1 and <= 4)
        {
            parts.Add(lang switch
            {
                "ZH" => $"存档 {s.Slot}",
                "JA" => $"セーブ {s.Slot}",
                _ => $"Save {s.Slot}"
            });
        }
        if (s.IsSteelSoul)
        {
            parts.Add(lang switch
            {
                "ZH" => "钢魂",
                "JA" => "スティールソウル",
                _ => "Steel Soul"
            });
        }
        if (s.ActNumber is >= 1 and <= 3)
        {
            parts.Add(lang switch
            {
                "ZH" => $"第 {s.ActNumber} 幕",
                "JA" => $"第 {s.ActNumber} 幕",
                _ => $"Act {s.ActNumber}"
            });
        }
        if (s.HasFullPlayerData && s.KeyAbilityTotal > 0)
        {
            int clamped = Math.Max(0, Math.Min(s.KeyAbilityTotal, s.KeyAbilityCount));
            parts.Add(lang switch
            {
                "ZH" => $"关键能力 {clamped}/{s.KeyAbilityTotal}",
                "JA" => $"能力 {clamped}/{s.KeyAbilityTotal}",
                _ => $"Abilities {clamped}/{s.KeyAbilityTotal}"
            });
        }
        if (s.MaxHealth > 0)
        {
            parts.Add(lang switch
            {
                "ZH" => $"血量 {s.MaxHealth}",
                "JA" => $"体力 {s.MaxHealth}",
                _ => $"Masks {s.MaxHealth}"
            });
        }
        if (s.HasCompletionPercent)
        {
            int pct = Math.Max(0, Math.Min(100, (int)Math.Round(s.CompletionPercent)));
            parts.Add($"{pct}%");
        }
        if (s.HasFullPlayerData || s.PlayTimeSeconds > 0f)
            parts.Add(FormatPlaytime(s.PlayTimeSeconds));

        if (parts.Count == 0)
        {
            return lang switch
            {
                "ZH" => "已有存档（进度待读取）",
                "JA" => "既存セーブ（進行度読込前）",
                _ => "Existing save (progress pending)"
            };
        }
        return string.Join(" · ", parts);
    }
}
