using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using Newtonsoft.Json.Linq;

namespace SilkConnect;

internal sealed class DebugState
{
    // Named base-game assets and supplementary unlock flags cross-checked against ItemChanger.Silksong.
    private static readonly Dictionary<string, string> AbilityFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Swift Step"] = "hasDash", ["Drifter's Cloak"] = "hasBrolly", ["Cling Grip"] = "hasWalljump",
        ["Clawline"] = "hasHarpoonDash", ["Faydown Cloak"] = "hasDoubleJump", ["Silk Soar"] = "hasSuperJump",
        ["Needolin"] = "hasNeedolin", ["Beastling Call"] = "UnlockedFastTravelTeleport",
        ["Elegy of the Deep"] = "hasNeedolinMemoryPowerup", ["Needle Strike"] = "hasChargeSlash",
        ["Hunter's Journal"] = "hasJournal", ["Quill"] = "hasQuill"
    };
    private static readonly Dictionary<string, (string Asset, string Flag)> Skills = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Silkspear"] = ("Silk Spear", "hasNeedleThrow"), ["Thread Storm"] = ("Thread Sphere", "hasThreadSphere"),
        ["Cross Stitch"] = ("Parry", "hasParry"), ["Sharpdart"] = ("Silk Charge", "hasSilkCharge"),
        ["Rune Rage"] = ("Silk Bomb", "hasSilkBomb"), ["Pale Nails"] = ("Silk Boss Needle", "hasSilkBossNeedle")
    };
    private static readonly Dictionary<string, (string Asset, string? Flag)> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Simple Key"] = ("Simple Key", null), ["Architect's Key"] = ("Architect Key", null),
        ["Bellhome Key"] = ("Belltown House Key", null), ["Craw Summons"] = ("Craw Summons", null),
        ["Diving Bell Key"] = ("Dock Key", null), ["Surgeon's Key"] = ("Ward Boss Key", null),
        ["White Key"] = ("Ward Key", null), ["Key of the Indolent"] = ("Slab Key", "HasSlabKeyA"),
        ["Key of the Heretic"] = ("Slab Key", "HasSlabKeyB"), ["Key of the Apostate"] = ("Slab Key", "HasSlabKeyC")
    };
    private static readonly Dictionary<string, (string Field, string Toggle)> Cheats = new(StringComparer.OrdinalIgnoreCase)
    {
        ["invincible"] = ("playerInvincible", "ToggleInvincibility"), ["infiniteHealth"] = ("infiniteHP", "ToggleInfiniteHP"),
        ["infiniteSilk"] = ("infiniteSilk", "ToggleInfiniteSilk"), ["infiniteTools"] = ("infiniteTools", "ToggleInfiniteTools"),
        ["freeEquip"] = ("freeEquip", "FreeEquip")
    };
    private static readonly HashSet<string> Sections = new(StringComparer.Ordinal)
    {
        "abilities", "silkSkills", "keys", "collectables", "relics", "materium", "tools", "unlockCrests", "crest",
        "quests", "stats", "cheats", "playerFlags", "fillActiveQuestItems", "craftTools", "toolAmmo", "sceneBools", "sceneInts"
    };

    private readonly List<Action> writes = new();
    private readonly Dictionary<string, (Func<object> Read, Func<bool> Matches)> checks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> plannedFlags = new(StringComparer.Ordinal);
    private readonly Assembly debugMod;
    private readonly PlayerData player = PlayerData.instance;
    private readonly HeroController hero;
    private bool? futureShellSatchelEquipped;
    private CheatManager.InvincibilityStates? previousRoomInvincibility;

    internal DebugState(JObject config, HeroController hero)
    {
        this.hero = hero;
        Need(Chainloader.PluginInfos.TryGetValue("io.github.hk-speedrunning.debugmod", out var plugin) &&
             plugin.Instance != null && plugin.Metadata.Version == new Version(1, 2, 1), "DebugMod v1.2.1 is required. Start with -DebugMod.");
        debugMod = plugin!.Instance!.GetType().Assembly;
        foreach (var section in config.Properties())
            Need(Sections.Contains(section.Name), $"Unknown section '{section.Name}'.");


        foreach (var entry in Object(config, "abilities"))
        {
            Need(AbilityFlags.TryGetValue(entry.Name, out var flag), $"Unknown ability '{entry.Name}'.");
            bool enabled = Boolean(entry.Value, entry.Name);
            switch (entry.Name.ToLowerInvariant())
            {
                case "clawline": Ability("Clawline", flag!, enabled, "ToggleClawline"); break;
                case "faydown cloak": Ability("Faydown Cloak", flag!, enabled, "ToggleFaydownCloak"); break;
                default: Flag("ability." + AbilityFlags.Keys.First(name => name.Equals(entry.Name, StringComparison.OrdinalIgnoreCase)), flag!, enabled); break;
            }
            if (enabled && flag is "UnlockedFastTravelTeleport" or "hasNeedolinMemoryPowerup")
                Flag("ability.Needolin", "hasNeedolin", true);
        }
        if (plannedFlags.TryGetValue("hasNeedolin", out bool needolin) && !needolin)
            Need(!FinalFlag("UnlockedFastTravelTeleport") && !FinalFlag("hasNeedolinMemoryPowerup"), "Disable Needolin upgrades before disabling Needolin.");
        foreach (var flag in Object(config, "playerFlags"))
        {
            Need(!AbilityFlags.Values.Contains(flag.Name) && !Skills.Values.Any(x => x.Flag == flag.Name) &&
                !Keys.Values.Any(x => x.Flag == flag.Name) && flag.Name != "infiniteAirJump", $"Use the named ability, skill or key for '{flag.Name}'.");
            Flag("flag." + flag.Name, flag.Name, Boolean(flag.Value, flag.Name));
        }

        var grantTools = new Dictionary<string, ToolItem>(StringComparer.Ordinal);
        foreach (string id in Names(config, "tools")) AddTool(Tool(id));
        foreach (string name in Names(config, "silkSkills"))
        {
            var skill = Skills.FirstOrDefault(kv => kv.Key.Equals(name, StringComparison.OrdinalIgnoreCase) || kv.Value.Asset == name);
            Need(skill.Key != null, $"Unknown silk skill '{name}'.");
            Flag("skill." + skill.Key, skill.Value.Flag, true);
            AddTool(Tool(skill.Value.Asset));
        }
        foreach (string id in Names(config, "relics"))
        {
            var relic = CollectableRelicManager.GetRelic(id);
            Need(relic != null, $"Unknown relic '{id}'.");
            Grant(relic!, "relic." + id, () => relic!.SavedData.IsCollected);
        }
        foreach (string id in Names(config, "materium"))
        {
            var item = MateriumItemManager.Instance.MasterList.GetByName(id);
            Need(item != null, $"Unknown Materium ID '{id}'.");
            Grant(item!, "materium." + id, () => item!.IsCollected);
        }

        var quantities = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in Object(config, "collectables"))
        {
            Need(entry.Name != "Slab Key", "Use the three named Slab keys in 'keys'.");
            quantities.Add(entry.Name, Number(entry.Value, entry.Name, 1, 999));
        }
        var slabFlags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in Object(config, "keys"))
        {
            Need(Keys.TryGetValue(entry.Name, out var key), $"Unknown key '{entry.Name}'. Find additional asset IDs in -Catalog.");
            int amount = Number(entry.Value, entry.Name, 1, entry.Name.Equals("Simple Key", StringComparison.OrdinalIgnoreCase) ? 99 : 1);
            if (key.Flag != null)
            {
                Need(slabFlags.Add(key.Flag), $"Duplicate key '{entry.Name}'.");
                Flag("key." + entry.Name, key.Flag, true);
            }
            else
            {
                Need(!quantities.ContainsKey(key.Asset), $"Key '{entry.Name}' is listed twice.");
                quantities.Add(key.Asset, amount);
            }
        }
        if (slabFlags.Count > 0) quantities.Add("Slab Key", 1);

        var grantCrests = new Dictionary<string, ToolCrest>(StringComparer.Ordinal);
        foreach (string id in Names(config, "unlockCrests")) AddCrest(Crest(id));
        if (config["crest"] is { } crestToken)
            PlanCrest(AsObject(crestToken, "crest"), AddCrest, AddTool);

        // Plan collection and equipment changes only after all names and counts have resolved.
        var collectables = CollectableItemManager.Instance.GetAllCollectables().Where(item => item != null).ToDictionary(item => item.name, StringComparer.Ordinal);
        foreach (var pair in quantities)
        {
            Need(collectables.TryGetValue(pair.Key, out var item), $"Unknown collectable '{pair.Key}'.");
            Need(!item!.IsUnique || pair.Value == 1, $"'{pair.Key}' is unique and requires a quantity of 1.");
            Need(item.CollectedAmount >= pair.Value || item.CanGetMore(), $"'{pair.Key}' cannot be collected in the current state.");
            var requestedCount = pair.Value;
            writes.Add(() =>
            {
                if (item.CollectedAmount < requestedCount)
                    item.Collect(requestedCount - item.CollectedAmount, false);
            });
            checks.Add("collectable." + pair.Key, (() => item.CollectedAmount, () => item.CollectedAmount >= requestedCount));
        }
        foreach (var entry in Object(config, "quests")) PlanQuest(entry);
        if (OptionalBool(config, "fillActiveQuestItems")) writes.Add(Upstream("GiveQuestItems"));
        var stats = Object(config, "stats").ToArray();
        foreach (var entry in stats.Where(p => p.Name is "masks" or "extraSilk")) PlanStat(entry);
        foreach (var entry in stats.Where(p => p.Name is not ("masks" or "extraSilk" or "rosaries" or "shellShards"))) PlanStat(entry);
        ValidateResources(config);
        var explicitAmmo = Object(config, "toolAmmo").ToArray();
        if (OptionalBool(config, "craftTools"))
        {
            var filledTools = new List<ToolItem>();
            var overriddenTools = new HashSet<string>(explicitAmmo.Select(entry => entry.Name), StringComparer.Ordinal);
            writes.Add(() =>
            {
                foreach (var tool in ToolItemManager.GetAllTools().Where(t => t != null && t.IsEquipped && t.IsCounted).Distinct())
                {
                    if (overriddenTools.Contains(tool.name)) continue;
                    var data = tool.SavedData;
                    data.AmountLeft = ToolItemManager.GetToolStorageAmount(tool);
                    tool.SavedData = data;
                    filledTools.Add(tool);
                }
            });
            Expect("craftTools", () => filledTools.All(tool => tool.SavedData.AmountLeft == ToolItemManager.GetToolStorageAmount(tool)), true);
        }
        int futurePouchUpgrades = config["stats"]?["toolPouchUpgrades"]?.Value<int>() ?? player.ToolPouchUpgrades;
        foreach (var entry in explicitAmmo)
        {
            var tool = Tool(entry.Name);
            Need(tool.IsCounted, $"'{tool.name}' has no ammo counter.");
            int amount = Number(entry.Value, entry.Name, 0, 999);
            Need(!ToolItemManager.IsCustomToolOverride, "Cannot set tool ammo during a temporary tool override.");
            int predictedCapacity = PlannedToolCapacity(tool, futurePouchUpgrades);
            Need(amount <= predictedCapacity, $"'{tool.name}' ammo {amount} exceeds capacity {predictedCapacity} for this loadout.");
            AddTool(tool);
            writes.Add(() =>
            {
                int capacity = ToolItemManager.GetToolStorageAmount(tool);
                if (amount > capacity) throw new InvalidOperationException($"'{tool.name}' ammo {amount} exceeds runtime capacity {capacity}.");
                var data = tool.SavedData;
                data.AmountLeft = amount;
                tool.SavedData = data;
            });
            Expect("ammo." + tool.name, () => tool.SavedData.AmountLeft, amount);
        }
        foreach (var entry in stats.Where(p => p.Name is "rosaries" or "shellShards")) PlanStat(entry);
        PlanSceneData(config, "sceneBools", SceneData.instance.PersistentBools, Boolean);
        PlanSceneData(config, "sceneInts", SceneData.instance.PersistentInts, (token, label) => Number(token, label, int.MinValue, int.MaxValue));
        foreach (var entry in Object(config, "cheats")) PlanCheat(entry);
        void AddCrest(ToolCrest crest)
        {
            if (!grantCrests.TryAdd(crest.name, crest)) return;
            writes.Insert(0, () => { if (!crest.IsUnlocked) crest.Get(false); });
            checks.Add("crestUnlocked." + crest.name, (() => crest.IsUnlocked, () => crest.IsUnlocked));
        }
        void AddTool(ToolItem item)
        {
            if (!grantTools.TryAdd(item.name, item)) return;
            writes.Insert(0, () => { if (!item.IsUnlocked) item.Get(false); });
            checks.Add("tool." + item.name, (() => item.IsUnlocked, () => item.IsUnlocked));
        }
    }

    internal void Apply()
    {
        foreach (var write in writes) write();
    }

    internal void RestoreRoomInvincibility()
    {
        if (previousRoomInvincibility is not { } previous) return;
        CheatManager.Invincibility = previous;
        previousRoomInvincibility = null;
    }

    internal JObject Readback(out string[] mismatches)
    {
        var data = new JObject();
        var failed = new List<string>();
        foreach (var check in checks)
        {
            data.Add(check.Key, JToken.FromObject(check.Value.Read()));
            if (!check.Value.Matches()) failed.Add(check.Key);
        }
        mismatches = failed.ToArray();
        return data;
    }

    internal static JObject Catalog() => new()
    {
        ["scenes"] = new JArray((SceneTeleportMap.GetTeleportMap()?.Keys.AsEnumerable() ?? Enumerable.Empty<string>())
            .OrderBy(scene => scene, StringComparer.Ordinal)),
        ["abilities"] = new JArray(AbilityFlags.Keys),
        ["keys"] = JObject.FromObject(Keys.ToDictionary(p => p.Key, p => p.Value.Asset)),
        ["silkSkills"] = JObject.FromObject(Skills.ToDictionary(p => p.Key, p => p.Value.Asset)),
        ["collectables"] = Ids(CollectableItemManager.Instance.GetAllCollectables()),
        ["relics"] = Ids(CollectableRelicManager.GetAllRelics()),
        ["materium"] = Ids(MateriumItemManager.Instance.MasterList),
        ["quests"] = Ids(QuestManager.GetAllQuests().OfType<FullQuestBase>()),
        ["tools"] = JObject.FromObject(ToolItemManager.GetAllTools().Where(t => t != null).OrderBy(t => t.name, StringComparer.Ordinal)
            .ToDictionary(t => t.name, t => t.Type.ToString())),
        ["crests"] = JObject.FromObject(ToolItemManager.GetAllCrests().Where(c => c != null).OrderBy(c => c.name, StringComparer.Ordinal)
            .ToDictionary(c => c.name, c => c.Slots.Select(s => new { type = s.Type.ToString(), locked = s.IsLocked }).ToArray()))
    };

    internal static JObject Inventory()
    {
        var pd = PlayerData.instance;
        return new JObject
        {
            ["abilities"] = JObject.FromObject(AbilityFlags.ToDictionary(a => a.Key, a => pd.GetBool(a.Value))),
            ["silkSkills"] = JObject.FromObject(Skills.ToDictionary(s => s.Key, s => pd.GetBool(s.Value.Flag))),
            ["keys"] = JObject.FromObject(Keys.ToDictionary(k => k.Key, k => k.Value.Flag == null
                ? CollectableItemManager.GetItemByName(k.Value.Asset)?.CollectedAmount ?? 0 : pd.GetBool(k.Value.Flag) ? 1 : 0)),
            ["stats"] = JObject.FromObject(new { masks = pd.maxHealthBase, health = pd.health, maskShards = pd.heartPieces,
                extraSilk = pd.silkMax - 9, silk = pd.silk, spoolFragments = pd.silkSpoolParts, silkHearts = pd.silkRegenMax,
                rosaries = pd.geo, shellShards = pd.ShellShards, needleUpgrades = pd.nailUpgrades,
                toolPouchUpgrades = pd.ToolPouchUpgrades, toolKitUpgrades = pd.ToolKitUpgrades }),
            ["collectables"] = JObject.FromObject(CollectableItemManager.Instance.GetAllCollectables().Where(i => i != null && i.CollectedAmount > 0)
                .ToDictionary(i => i.name, i => i.CollectedAmount)),
            ["relics"] = Ids(CollectableRelicManager.GetAllRelics().Where(r => r != null && r.SavedData.IsCollected)),
            ["materium"] = Ids(MateriumItemManager.Instance.MasterList.Where(i => i != null && i.IsCollected)),
            ["tools"] = Ids(ToolItemManager.GetAllTools().Where(t => t != null && t.IsUnlocked)),
            ["toolAmmo"] = JObject.FromObject(ToolItemManager.GetAllTools().Where(t => t != null && t.IsUnlocked && t.IsCounted)
                .Distinct().ToDictionary(t => t.name, t => t.SavedData.AmountLeft)),
            ["crests"] = Ids(ToolItemManager.GetAllCrests().Where(c => c != null && c.IsUnlocked)),
            ["crest"] = pd.CurrentCrestID,
            ["slots"] = JObject.FromObject(Crest(pd.CurrentCrestID).Slots.Select((s, i) =>
                new { type = s.Type.ToString(), unlocked = IsOpen(Crest(pd.CurrentCrestID), i), tool = Equipped(pd.CurrentCrestID, i) })
                .Select((slot, index) => (slot, index)).ToDictionary(x => x.index, x => x.slot)),
            ["vesticrest"] = JObject.FromObject(new
            {
                Blue = new { unlocked = pd.UnlockedExtraBlueSlot, tool = ExtraEquipped(pd, "Blue") },
                Yellow = new { unlocked = pd.UnlockedExtraYellowSlot, tool = ExtraEquipped(pd, "Yellow") }
            }),
            ["quests"] = JObject.FromObject(QuestManager.GetAllQuests().OfType<FullQuestBase>().Distinct().Where(q => q.IsAccepted || q.IsCompleted ||
                pd.QuestCompletionData.GetData(q.name).HasBeenSeen).ToDictionary(q => q.name, q => QuestState(pd, q.name)))
        };
    }

    private void PlanCrest(JObject config, Action<ToolCrest> addCrest, Action<ToolItem> addTool)
    {
        Only(config, "id", "openSlots", "openSlotCount", "tools", "vesticrest");
        string id = Text(config["id"], "crest.id");
        var crest = Crest(id);
        addCrest(crest);
        var slots = crest.Slots;
        Need(config["openSlots"] == null || config["openSlotCount"] == null, "Choose openSlots or openSlotCount.");
        var opened = new HashSet<int>();
        if (config["openSlots"] != null)
        {
            foreach (var token in Array(config, "openSlots"))
                Need(opened.Add(Number(token, "openSlots index", 0, slots.Length - 1)), "Duplicate openSlots index.");
        }
        if (config["openSlotCount"] != null)
        {
            int count = Number(config["openSlotCount"]!, "openSlotCount", 0, slots.Length);
            int CountOpened() => Enumerable.Range(0, slots.Length).Count(i => slots[i].IsLocked && IsOpen(crest, i));
            int alreadyAdded = CountOpened();
            Need(count >= alreadyAdded, $"'{id}' already has {alreadyAdded} extra open slots. Use an earlier test save to reduce that number.");
            var locked = Enumerable.Range(0, slots.Length).Where(i => slots[i].IsLocked && !IsOpen(crest, i)).ToArray();
            Need(locked.Length >= count - alreadyAdded, $"'{id}' has only {alreadyAdded + locked.Length} unlockable slots.");
            foreach (int index in Enumerable.Range(0, slots.Length).Where(i => slots[i].IsLocked && IsOpen(crest, i)))
                opened.Add(index);
            foreach (int index in locked.Take(count - alreadyAdded)) opened.Add(index);
            Expect("crest.extraOpenSlots", CountOpened, count);
        }
        var equipped = new Dictionary<int, string>();
        foreach (var entry in Object(config, "tools"))
        {
            Need(int.TryParse(entry.Name, out int index) && index >= 0 && index < slots.Length, $"Invalid slot '{entry.Name}' on '{id}'.");
            string toolId = Text(entry.Value, entry.Name, allowEmpty: true);
            Need(IsOpen(crest, index) || opened.Contains(index) || toolId.Length == 0, $"Slot {index} on '{id}' is locked.");
            if (toolId.Length > 0)
            {
                var tool = Tool(toolId);
                Need(tool.Type == slots[index].Type, $"Slot {index} on '{id}' accepts {slots[index].Type}, got {tool.Type}.");
                addTool(tool);
                var related = Skills.Values.FirstOrDefault(s => s.Asset == toolId);
                if (related.Flag != null) Flag("equippedSkill." + toolId, related.Flag, true);
            }
            Need(equipped.TryAdd(index, toolId), $"Duplicate slot {index}.");
            Expect("crest.tool." + index, () => Equipped(id, index), toolId);
        }
        var vest = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in Object(config, "vesticrest"))
        {
            Need(entry.Name is "Blue" or "Yellow", "vesticrest supports 'Blue' and 'Yellow'.");
            string toolId = Text(entry.Value, entry.Name, allowEmpty: true);
            if (toolId.Length > 0)
            {
                var tool = Tool(toolId);
                Need(tool.Type.ToString() == entry.Name, $"Vesticrest {entry.Name} rejects '{toolId}'.");
                addTool(tool);
            }
            vest.Add(entry.Name, toolId);
            string color = entry.Name;
            Expect("crest.vesticrest." + color, () => ExtraEquipped(player, color), toolId);
            Expect("crest.vesticrestUnlocked." + color, () => color == "Blue" ? player.UnlockedExtraBlueSlot : player.UnlockedExtraYellowSlot, true);
        }
        var equippedIds = Enumerable.Range(0, slots.Length).Select(i => equipped.TryGetValue(i, out var idAtSlot) ? idAtSlot : Equipped(id, i))
            .Concat(new[] { "Blue", "Yellow" }.Select(color => vest.TryGetValue(color, out var toolId) ? toolId : ExtraEquipped(player, color)))
            .Where(toolId => toolId.Length > 0).ToArray();
        Need(equippedIds.Distinct(StringComparer.Ordinal).Count() == equippedIds.Length, "A tool can only occupy one slot in a loadout.");
        futureShellSatchelEquipped = equippedIds.Contains(GlobalSettings.Gameplay.ShellSatchelTool.name);
        foreach (int i in opened.OrderBy(i => i)) Expect("crest.open." + i, () => IsOpen(crest, i), true);
        Expect("crest.equipped", () => player.CurrentCrestID, id);
        writes.Add(() =>
        {
            var data = player.ToolEquips.GetData(id);
            var saved = data.Slots ??= new List<ToolCrestsData.SlotData>();
            foreach (int index in opened)
            {
                if (IsOpen(crest, index)) continue;
                while (saved.Count <= index) saved.Add(default);
                var entry = saved[index];
                entry.IsUnlocked = true;
                saved[index] = entry;
            }
            player.ToolEquips.SetData(id, data);
            // The inventory combines the asset's default lock with the per-save unlock bit.
            if (player.CurrentCrestID != id) player.PreviousCrestID = player.CurrentCrestID;
            ToolItemManager.SetEquippedCrest(id);
            player.IsCurrentCrestTemp = false;
            if (equipped.Count > 0)
            {
                var contents = Enumerable.Range(0, slots.Length).Select(i => equipped.TryGetValue(i, out var value) ? value : Equipped(id, i)).ToList();
                ToolItemManager.SetEquippedTools(id, contents);
            }
            foreach (var entry in vest)
            {
                if (entry.Key == "Blue") player.UnlockedExtraBlueSlot = true;
                else player.UnlockedExtraYellowSlot = true;
                ToolItemManager.SetExtraEquippedTool(entry.Key == "Blue" ? "Extra Blue" : "Extra Yellow", entry.Value);
            }
            ToolItemManager.SendEquippedChangedEvent(force: true);
        });
    }

    private void PlanQuest(JProperty entry)
    {
        string id = entry.Name;
        var quest = QuestManager.GetAllQuests().OfType<FullQuestBase>().FirstOrDefault(q => q.name == id);
        Need(quest != null, $"Unknown quest '{id}'.");
        string state = Text(entry.Value, id);
        Need(state is "unseen" or "seen" or "accepted" or "completed", $"Invalid quest state '{state}'.");
        writes.Add(() =>
        {
            var data = player.QuestCompletionData.GetData(id);
            if (state == "completed" && !data.IsCompleted) { quest!.SilentlyComplete(); return; }
            data.IsCompleted = state == "completed";
            data.IsAccepted = state is "accepted" or "completed";
            data.HasBeenSeen = state != "unseen";
            if (state == "unseen") { data.CompletedCount = 0; data.WasEverCompleted = false; }
            player.QuestCompletionData.SetData(id, data);
            QuestManager.IncrementVersion();
        });
        Expect("quest." + id, () => QuestState(player, id), state);
    }

    private void PlanSceneData<T, TSaved>(JObject config, string section, SceneData.PersistentItemDataCollection<T, TSaved> store,
        Func<JToken, string, T> parse) where TSaved : SceneData.SerializableItemData<T>, new()
    {
        var scenes = SceneTeleportMap.GetTeleportMap();
        foreach (var sceneEntry in Object(config, section))
        {
            Need(scenes != null && scenes.ContainsKey(sceneEntry.Name), $"Unknown scene '{sceneEntry.Name}' in {section}.");
            foreach (var entry in AsObject(sceneEntry.Value, section).Properties())
            {
                string scene = sceneEntry.Name;
                string id = Text(new JValue(entry.Name), "persistent ID");
                T value = parse(entry.Value, id);
                writes.Add(() => store.SetValue(new PersistentItemData<T> { SceneName = scene, ID = id, Value = value, IsSemiPersistent = false }));
                Expect($"{section}.{scene}.{id}", () => store.GetValueOrDefault(scene, id), value);
            }
        }
    }

    private int PlannedToolCapacity(ToolItem tool, int pouchUpgrades)
    {
        // Match the pinned game's non-override GetToolStorageAmount before applying the plan.
        int baseAmount = tool.BaseStorageAmount;
        if (tool.PreventStorageIncrease) return baseAmount;
        float bonus = baseAmount * GlobalSettings.Gameplay.ToolPouchUpgradeIncrease * pouchUpgrades;
        if (futureShellSatchelEquipped ?? GlobalSettings.Gameplay.ShellSatchelTool.IsEquippedHud)
            bonus += baseAmount * GlobalSettings.Gameplay.ShellSatchelToolIncrease;
        return baseAmount + UnityEngine.Mathf.FloorToInt(bonus);
    }

    private void ValidateResources(JObject config)
    {
        var stats = AsObject(config["stats"] ?? new JObject(), "stats");
        int Final(string name, int previous) => stats[name]?.Value<int>() ?? previous;
        Need(stats["health"] == null || Final("health", player.health) <= Final("masks", player.maxHealthBase), "Current health exceeds maximum masks.");
        Need(stats["silk"] == null || Final("silk", player.silk) <= 9 + Final("extraSilk", player.silkMax - 9), "Current silk exceeds capacity.");
        Need(Final("rosaries", 0) <= GlobalSettings.Gameplay.GetCurrencyCap(CurrencyType.Money), "Rosaries exceed the current currency cap.");
        Need(Final("shellShards", 0) <= GlobalSettings.Gameplay.GetCurrencyCap(CurrencyType.Shard), "Shell shards exceed the current currency cap.");
    }

    private void PlanStat(JProperty entry)
    {
        string name = entry.Name;
        switch (name)
        {
            case "masks":
                int masks = Number(entry.Value, name, 1, 10);
                Step(name, masks, () => player.maxHealthBase, "GiveMask", "TakeAwayMask");
                break;
            case "extraSilk":
                int spools = Number(entry.Value, name, 0, 9);
                Step(name, spools, () => player.silkMax - 9, "GiveSpool", "TakeAwaySpool");
                break;
            case "health": Stat(1, 10, () => player.health, v => { player.health = v; Upstream("RefreshMasks", "DebugMod.Helpers.HudHelper")(); }); break;
            case "silk": Stat(0, 18, () => player.silk, v => { player.silk = v; hero.RefreshSilk(); }); break;
            case "maskShards": Stat(0, 3, () => player.heartPieces, v => player.heartPieces = v); break;
            case "spoolFragments": Stat(0, 1, () => player.silkSpoolParts, v => player.silkSpoolParts = v); break;
            case "silkHearts": Stat(0, 3, () => player.silkRegenMax, v => { player.silkRegenMax = v; hero.RefreshSilk(); }); break;
            case "rosaries": Stat(0, 99999, () => player.geo, v => { if (v > player.geo) player.AddGeo(v - player.geo); else if (v < player.geo) player.TakeGeo(player.geo - v); CurrencyCounter.RefreshStartCount(CurrencyType.Money); }); break;
            case "shellShards": Stat(0, 99999, () => player.ShellShards, v => { if (v > player.ShellShards) player.AddShards(v - player.ShellShards); else if (v < player.ShellShards) player.TakeShards(player.ShellShards - v); CurrencyCounter.RefreshStartCount(CurrencyType.Shard); }); break;
            case "needleUpgrades": Stat(0, 4, () => player.nailUpgrades, v => player.nailUpgrades = v); break;
            case "toolPouchUpgrades": Stat(0, 4, () => player.ToolPouchUpgrades, v => player.ToolPouchUpgrades = v); break;
            case "toolKitUpgrades": Stat(0, 4, () => player.ToolKitUpgrades, v => player.ToolKitUpgrades = v); break;
            default: throw new ArgumentException($"Unknown stat '{name}'.");
        }

        void Stat(int min, int max, Func<int> read, Action<int> write)
        {
            int value = Number(entry.Value, name, min, max);
            writes.Add(() => write(value));
            Expect("stat." + name, read, value);
        }
    }

    private void Step(string name, int target, Func<int> read, string increase, string decrease)
    {
        var up = Upstream(increase);
        var down = Upstream(decrease);
        writes.Add(() =>
        {
            for (int i = 0; i < 10 && read() != target; i++)
            {
                int before = read();
                if (before < target) up(); else down();
                if (before == read()) break;
            }
        });
        Expect("stat." + name, read, target);
    }

    private void PlanCheat(JProperty entry)
    {
        bool enabled = Boolean(entry.Value, entry.Name);
        if (entry.Name.Equals("infiniteJump", StringComparison.OrdinalIgnoreCase))
        {
            var toggleJump = Upstream("ToggleInfiniteJump");
            writes.Add(() => { if (player.infiniteAirJump != enabled) toggleJump(); });
            Expect("cheat.infiniteJump", () => player.infiniteAirJump, enabled);
            return;
        }
        if (TestRuntime.IsRoomTest && entry.Name.Equals("invincible", StringComparison.OrdinalIgnoreCase))
        {
            // TakeDamage reads the native cheat independently of the scene's damage mode.
            var desired = enabled ? CheatManager.InvincibilityStates.FullInvincible : CheatManager.InvincibilityStates.Off;
            writes.Add(() =>
            {
                previousRoomInvincibility ??= CheatManager.Invincibility;
                CheatManager.Invincibility = desired;
            });
            Expect("cheat.invincible", () => CheatManager.Invincibility == CheatManager.InvincibilityStates.FullInvincible, enabled);
            Expect("cheat.nativeInvincibility", () => CheatManager.Invincibility.ToString(), desired.ToString());
            return;
        }
        Need(Cheats.TryGetValue(entry.Name, out var cheat), $"Unknown cheat '{entry.Name}'.");
        var field = debugMod.GetType("DebugMod.DebugMod", true)!.GetField(cheat.Field)!;
        var toggle = Upstream(cheat.Toggle);
        bool Read() => (bool)field.GetValue(null)!;
        writes.Add(() => { if (Read() != enabled) toggle(); });
        Expect("cheat." + entry.Name, Read, enabled);
    }

    private void Grant(SavedItem item, string label, Func<bool> owned)
    {
        writes.Add(() => { if (item.CanGetMore()) item.Get(false); });
        Expect(label, owned, true);
    }
    private bool FinalFlag(string name) => plannedFlags.TryGetValue(name, out bool value) ? value : player.GetBool(name);
    private void Ability(string name, string flag, bool enabled, string method)
    {
        Need(plannedFlags.TryAdd(flag, enabled), $"Duplicate ability '{name}'.");
        var toggle = Upstream(method);
        writes.Add(() => { if (player.GetBool(flag) != enabled) toggle(); });
        Expect("ability." + name, () => player.GetBool(flag), enabled);
    }
    private void Flag(string label, string flag, bool enabled)
    {
        var member = typeof(PlayerData).GetField(flag, BindingFlags.Instance | BindingFlags.Public);
        Need(member?.FieldType == typeof(bool), $"Unknown PlayerData bool '{flag}'.");
        if (plannedFlags.TryGetValue(flag, out bool existing))
        {
            Need(enabled == existing, $"Conflicting values for '{flag}'.");
            if (checks.ContainsKey(label)) return;
        }
        else
        {
            plannedFlags.Add(flag, enabled);
            writes.Add(() => player.SetBool(flag, enabled));
        }
        Expect(label, () => player.GetBool(flag), enabled);
    }
    private Action Upstream(string method, string type = "DebugMod.BindableFunctions")
    {
        var m = debugMod.GetType(type, true)!.GetMethod(method, BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
        Need(m != null, $"DebugMod is missing {type}.{method}.");
        return () => m!.Invoke(null, null);
    }
    private void Expect<T>(string label, Func<T> read, T value) => checks.Add(label, (() => read()!, () => EqualityComparer<T>.Default.Equals(read(), value)));
    private static string QuestState(PlayerData pd, string id)
    {
        var data = pd.QuestCompletionData.GetData(id);
        return data.IsCompleted ? "completed" : data.IsAccepted ? "accepted" : data.HasBeenSeen ? "seen" : "unseen";
    }
    private static ToolCrest Crest(string id) => ToolItemManager.GetAllCrests().FirstOrDefault(c => c != null && c.name == id)
        ?? throw new ArgumentException($"Unknown crest '{id}'.");
    private static ToolItem Tool(string id) => ToolItemManager.GetAllTools().FirstOrDefault(t => t != null && t.name == id)
        ?? throw new ArgumentException($"Unknown tool '{id}'.");
    private static string Equipped(string id, int index) => PlayerData.instance.ToolEquips.GetData(id).Slots?.ElementAtOrDefault(index).EquippedTool ?? "";
    private static string ExtraEquipped(PlayerData data, string color) => data.ExtraToolEquips.GetData("Extra " + color).EquippedTool ?? "";
    private static bool IsOpen(ToolCrest crest, int index) => !crest.Slots[index].IsLocked ||
        (PlayerData.instance.ToolEquips.GetData(crest.name).Slots?.ElementAtOrDefault(index).IsUnlocked ?? false);
    private static JArray Ids<T>(IEnumerable<T> values) where T : UnityEngine.Object =>
        new(values.Where(x => x != null).Select(x => x.name).Distinct().OrderBy(x => x, StringComparer.Ordinal));
    private static bool OptionalBool(JObject obj, string key) => obj[key] is { } token && Boolean(token, key);
    private static bool Boolean(JToken token, string name) => token.Type == JTokenType.Boolean ? token.Value<bool>() : throw new ArgumentException($"'{name}' must be a boolean.");
    private static int Number(JToken token, string name, int min, int max)
    {
        Need(token.Type == JTokenType.Integer && int.TryParse(token.ToString(), out _), $"'{name}' must be an integer.");
        int value = token.Value<int>();
        Need(value >= min && value <= max, $"'{name}' must be between {min} and {max}.");
        return value;
    }
    private static string Text(JToken? token, string name, bool allowEmpty = false)
    {
        Need(token?.Type == JTokenType.String, $"'{name}' must be a string.");
        string value = token!.Value<string>()!;
        Need((allowEmpty || value.Length > 0) && value.Length <= 200 && !value.Any(char.IsControl), $"Invalid name '{name}'.");
        return value;
    }
    private static JObject AsObject(JToken token, string name) => token as JObject ?? throw new ArgumentException($"'{name}' must be an object.");
    private static IEnumerable<JProperty> Object(JObject obj, string name) => obj[name] is { } token ? AsObject(token, name).Properties() : System.Array.Empty<JProperty>();
    private static IEnumerable<JToken> Array(JObject obj, string name) => obj[name] == null ? System.Array.Empty<JToken>() :
        obj[name] as JArray ?? throw new ArgumentException($"'{name}' must be an array.");
    private static IEnumerable<string> Names(JObject obj, string name) => Array(obj, name).Select(token => Text(token, name));
    private static void Only(JObject obj, params string[] keys)
    {
        foreach (var entry in obj.Properties()) Need(keys.Contains(entry.Name), $"Unknown property '{entry.Name}'.");
    }
    private static void Need(bool condition, string message)
    {
        if (!condition) throw new ArgumentException(message);
    }
}
