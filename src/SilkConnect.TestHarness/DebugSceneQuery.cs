using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using BepInEx.Bootstrap;
using HarmonyLib;
using HutongGames.PlayMaker;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect;

internal static class DebugSceneQuery
{
    private static readonly AccessTools.FieldRef<CollectableItemPickup, double> PickupReadyTime =
        AccessTools.FieldRefAccess<CollectableItemPickup, double>("canPickupTime");
    private static readonly AccessTools.FieldRef<CollectableItemPickup, bool> PickupConsumed =
        AccessTools.FieldRefAccess<CollectableItemPickup, bool>("activatedRead");
    private static readonly AccessTools.FieldRef<CollectableItemPickup, InteractEvents> PickupInteraction =
        AccessTools.FieldRefAccess<CollectableItemPickup, InteractEvents>("interactEvents");
    private static readonly AccessTools.FieldRef<InteractableBase, bool> InteractionShowing =
        AccessTools.FieldRefAccess<InteractableBase, bool>("isShowingInteraction");

    private static JToken ReadCameraRumbles()
    {
        var camera = GlobalSettings.Camera.MainCameraShakeManager;
        if (camera == null) return JValue.CreateNull();
        var result = new JArray();
        foreach (var tracker in camera.EnumerateCurrentShakes())
            if (tracker.Shake is CameraShakeProfile profile && profile != null && !profile.CanFinish)
                result.Add(profile.name);
        return result;
    }

    internal static JObject Capabilities(string run, int rpcPort)
    {
        var plugins = new JObject();
        foreach (var pair in Chainloader.PluginInfos.OrderBy(p => p.Key, StringComparer.Ordinal))
            plugins[pair.Key] = pair.Value.Metadata.Version.ToString();

        return new JObject
        {
            ["run"] = run,
            ["rpcPort"] = rpcPort,
            ["transport"] = new JArray("loopback-http", "local-file"),
            ["gameVersion"] = Application.version,
            ["unityVersion"] = Application.unityVersion,
            ["gameAssemblyMvid"] = typeof(GameManager).Module.ModuleVersionId.ToString(),
            ["pluginMvid"] = typeof(ProbePlugin).Module.ModuleVersionId.ToString(),
            ["harnessMvid"] = typeof(TestHarnessPlugin).Module.ModuleVersionId.ToString(),
            ["silent"] = TestRuntime.IsSilent,
            ["roomTest"] = TestRuntime.IsRoomTest,
            ["audioToggleKey"] = ProbePlugin.Instance?.AudioToggleKeyName ?? "None",
            ["audioEnabledByUser"] = ProbePlugin.Instance?.UserAudioEnabled ?? false,
            ["vSyncCount"] = QualitySettings.vSyncCount,
            ["targetFrameRate"] = Application.targetFrameRate,
            ["plugins"] = plugins,
            ["methods"] = new JObject
            {
                ["debug.capabilities"] = "Return runtime capabilities, loaded plugins, and RPC schema.",
                ["debug.nativeProfile"] = "Bounded inclusive native managed callback timings: {seconds?:1..8,suspendRender?:bool}. Optional camera suppression is diagnostic only and always restored. Scene changes or session reset stop and remove instrumentation.",
                ["scene.query"] = "Generic live scene query: { rootName?, rootNames?, pathContains?, nameRegex?, components?: string[], includeInactive?, includeAdditive?, includePersistent?, includeCameraEffects?, includeCameraRumbles?, includeMusic?, includeDialogue?, wishName?, includeFsmGraph?, includeRenderers?, playerDataFields?: string[], sceneBools?: [{scene,id}], sceneInts?: [{scene,id}], limit? }",
                ["debug.syncTrace"] = "Test-only allocation-free event trace control and receive queue inventory: {enabled?, export?}. Export writes a CSV in this profile BepInEx folder.",
                ["combat.sceneIndexCheck"] = "Isolated read-only reference/timing comparison of original and candidate scene indices; not gameplay acceptance.",
                ["combat.nativeCheckpoint"] = "Read passive FSM, component and body checkpoint for one exact path: {path}. No state changes.",
                ["combat.hitOptions"] = "Isolated native contact metadata: { path, mode: Full|FirstHit|None, first?, forbidden? } or {status:true} / {clear:true}. Does not call Hit or add silk.",
                ["fsm.act"] = "Generic FSM/object driver: { rootName?, path?, pathSuffix?, name?, fsmName?, action: sendEvent|setState|getVars|setBool|setInt|setFloat|setString|pickupInstant|setActive, event?, state?, varName?, value?, active? }",
                ["wait.until"] = "In-game frame-accurate wait: { timeoutMs?, scene?, sceneNot?, slot?, visitGt?, ready?, menuReady?, connected?, roomReady?, hosting?, heroXMin?, heroXMax?, heroYMin?, heroYMax?, heroCanInput?, heroOnGround?, playerDataBool?, sceneBool?, encounterId?, encounterStarted?, encounterCompleted?, encounterWave?, encounterEnemies?, encounterGateCollidersActive?, fsm?: {path?,pathSuffix?,name?,fsmName,state} }",
                ["input.route"] = "Drive InControl HeroActions step sequence: { scene?, steps: [{ms, keys: [Left|Right|Up|Down|Jump|Dash|SuperDash|Evade|Attack|Cast|QuickCast|Needolin|MenuSubmit], stopWhen?: {xGte?,xLte?,sceneChanged?}}] }. RoomTest uiRoute:true also supports MenuCancel, OpenInventoryTools and QuickMap; traceMap:true records quick-map events, markers and a window screenshot during a long hold.",
                ["fault.inject"] = "Inject save or network fault: { target: save|network, mode: failOnce|failAlways|delayMs|hold|release|drop|duplicate|capture|replay, channel?, ms?, count? }",
                ["fault.clear"] = "Clear active fault injectors: { target?: save|network|all }",
                ["fault.status"] = "Inspect active fault injection rules and counters.",
                ["session.reset"] = "Atomically dispose active probes, clear faults/cheats, disconnect/stop room, and return to Menu_Title.",
                ["legacy"] = "Dispatch any legacy DebugWarp @command or scene warp: { target, argument?, fromScene?, slot?, payload? }"
            }
        };
    }


    private static JObject HeroAnimation(HeroController hero)
    {
        var animator = hero.GetComponent<tk2dSpriteAnimator>();
        if (animator == null) return new JObject();
        bool controlled = false;
#if WITH_SSMP
        if (AccessTools.Field(typeof(Combat.ReplicaPresentation), "controlled").GetValue(null) is HashSet<tk2dSpriteAnimator> replicas)
            controlled = replicas.Contains(animator);
#endif
        return new JObject { ["clip"] = animator.CurrentClip?.name, ["playing"] = animator.Playing,
            ["time"] = animator.CurrentClip == null ? 0 : animator.ClipTimeSeconds, ["enabled"] = animator.enabled,
            ["replicaControlled"] = controlled, ["completionCallback"] = animator.AnimationCompleted != null };
    }

    internal static JObject Query(JObject args, GameManager? manager, HeroController? hero, int? slot, int visit, string scene, bool ready)
    {
        float fps = Time.unscaledDeltaTime > 0.0001f ? Mathf.Round(1f / Time.unscaledDeltaTime) : 0f;
        var result = new JObject
        {
            ["ts"] = TestRuntime.UtcStamp(),
            ["t"] = Math.Round(Time.realtimeSinceStartup, 3),
            ["scene"] = scene,
            ["visit"] = visit,
            ["slot"] = slot,
            ["ready"] = ready,
            ["gameState"] = manager?.GameState.ToString(),
            ["inTransition"] = manager?.IsInSceneTransition ?? false,
            ["paused"] = manager?.isPaused ?? false,
            ["fps"] = fps,
            ["vSyncCount"] = QualitySettings.vSyncCount,
            ["targetFrameRate"] = Application.targetFrameRate,
            ["timeScale"] = Time.timeScale,
            ["audioMuted"] = AudioListener.volume == 0f,
            ["audioEnabledByUser"] = ProbePlugin.Instance?.UserAudioEnabled ?? false,
            ["audioToggleKey"] = ProbePlugin.Instance?.AudioToggleKeyName ?? "None",
            ["cameraBlurSpacing"] = Math.Round(CameraBlurPlane.Spacing, 3),
            ["screenWidth"] = Screen.width,
            ["screenHeight"] = Screen.height
        };

        if (args.Value<bool?>("includeMusic") == true && manager?.AudioManager is { } audio)
        {
            var sources = AccessTools.Field(typeof(AudioManager), "musicSources")?.GetValue(audio) as AudioSource[];
            result["music"] = new JObject
            {
                ["cue"] = audio.CurrentMusicCue?.name,
                ["playingClips"] = new JArray(sources?.Where(source => source != null && source.isPlaying && source.clip != null)
                    .Select(source => source.clip.name) ?? Enumerable.Empty<string>()),
                ["listenerVolume"] = AudioListener.volume,
                ["listenerPaused"] = AudioListener.pause
            };
        }

        if (hero != null)
        {
            var pos = hero.transform.position;
            result["hero"] = new JObject
            {
                ["x"] = Math.Round(pos.x, 3),
                ["y"] = Math.Round(pos.y, 3),
                ["facingRight"] = hero.cState.facingRight,
                ["onGround"] = hero.cState.onGround,
                ["dead"] = hero.cState.dead,
                ["entryGate"] = hero.sceneEntryGate == null ? null : hero.sceneEntryGate.name,
                ["canInput"] = hero.CanInput(),
                ["controlRelinquished"] = hero.controlReqlinquished,
                ["hunterMeterHits"] = hero.HunterUpgState.CurrentMeterHits,
                ["canAttack"] = hero.CanAttack(), ["attacking"] = hero.cState.attacking,
                ["dashing"] = hero.cState.dashing, ["hazardDeath"] = hero.cState.hazardDeath,
                ["hazardRespawning"] = hero.cState.hazardRespawning,
                ["sliding"] = SlideSurface.IsHeroSliding,
                ["inWater"] = hero.GetComponent<HeroWaterController>()?.IsInWater == true,
                ["frosted"] = hero.cState.isFrosted,
                ["bodyEnabled"] = hero.GetComponent<BoxCollider2D>()?.enabled == true,
                ["attackCooldown"] = SafeToken(AccessTools.Field(typeof(HeroController), "attack_cooldown").GetValue(hero)),
                ["animation"] = HeroAnimation(hero)
            };
        }

#if WITH_SSMP
        if (args.Value<bool>("includeRemoteVisibility") && Room.RoomPlugin.Client?.Api is { } api)
        {
            var peers = new JArray();
            foreach (var player in api.ClientManager.Players)
            {
                if (!player.IsInLocalScene || player.PlayerContainer is not { } root || root == null) continue;
                var renderers = root.GetComponentsInChildren<Renderer>(true);
                peers.Add(new JObject
                {
                    ["id"] = player.Id, ["active"] = root.activeInHierarchy,
                    ["total"] = renderers.Length, ["hidden"] = renderers.Count(r => r.forceRenderingOff),
                    ["visible"] = renderers.Count(r => r.enabled && r.gameObject.activeInHierarchy && !r.forceRenderingOff)
                });
            }
            result["remoteVisibility"] = peers;
        }
#endif
        if (args.Value<bool?>("includeDialogue") == true)
        {
            var box = AccessTools.Field(typeof(DialogueBox), "_instance").GetValue(null) as DialogueBox;
            result["dialogue"] = new JObject
            {
                ["running"] = box != null && AccessTools.Field(typeof(DialogueBox), "isDialogueRunning").GetValue(box) is true,
                ["open"] = box != null && AccessTools.Field(typeof(DialogueBox), "isBoxOpen").GetValue(box) is true
            };
        }

        if (args.Value<string>("wishName") is { Length: > 0 } wishName && PlayerData.instance is { } wishPlayer)
        {
            var completion = wishPlayer.QuestCompletionData.GetData(wishName);
            var choice = AccessTools.Field(typeof(QuestYesNoBox), "_instance").GetValue(null) as QuestYesNoBox;
            var list = choice != null ? AccessTools.Field(typeof(YesNoBox), "uiList").GetValue(choice) as UISelectionList : null;
            var qm = AccessTools.Field(typeof(QuestManager), "instance").GetValue(null) as QuestManager;
            var sequence = qm != null ? AccessTools.Field(typeof(QuestManager), "spawnedQuestAcceptedSequence").GetValue(qm) as GameObject : null;
            var activeChoice = choice != null && choice.isActiveAndEnabled && list != null &&
                AccessTools.Field(typeof(YesNoBox), "currentYes").GetValue(choice) is Action &&
                AccessTools.Field(typeof(UISelectionList), "isActive").GetValue(list) is true;
            result["wish"] = new JObject
            {
                ["accepted"] = completion.IsAccepted, ["completed"] = completion.IsCompleted,
                ["choice"] = activeChoice,
                ["choiceReady"] = activeChoice && (float)AccessTools.Field(typeof(UISelectionList), "activeCooldown").GetValue(list) <= 0,
                ["selection"] = activeChoice ? (int)AccessTools.Field(typeof(UISelectionList), "selectedIndex").GetValue(list) : -1,
                ["acceptUI"] = sequence != null && sequence.activeInHierarchy,
                ["sequenceStates"] = sequence != null && sequence.activeInHierarchy ? new JArray(sequence
                    .GetComponentsInChildren<PlayMakerFSM>().Select(f => $"{f.FsmName}:{f.ActiveStateName}")) : null,
                ["blocked"] = hero != null && hero.IsInputBlocked()
            };
        }

        if (args["playerDataFields"] is JArray pdFields && PlayerData.instance is { } pd)
        {
            var pdOut = new JObject();
            var pdType = typeof(PlayerData);
            foreach (var token in pdFields)
            {
                string? name = token.Value<string>();
                if (string.IsNullOrEmpty(name)) continue;
                var field = pdType.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (field != null)
                {
                    pdOut[name] = SafeToken(field.GetValue(pd));
                    continue;
                }
                var prop = pdType.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (prop != null && prop.CanRead)
                {
                    pdOut[name] = SafeToken(prop.GetValue(pd));
                    continue;
                }
                pdOut[name] = new JObject { ["missing"] = true };
            }
            result["playerData"] = pdOut;
        }

        if (SceneData.instance is { } sd)
        {
            if (args["sceneBools"] is JArray boolSpecs)
            {
                var boolsOut = new JArray();
                foreach (var spec in boolSpecs.OfType<JObject>())
                {
                    string s = spec.Value<string>("scene") ?? scene;
                    string id = spec.Value<string>("id") ?? "";
                    boolsOut.Add(new JObject
                    {
                        ["scene"] = s,
                        ["id"] = id,
                        ["value"] = sd.PersistentBools.GetValueOrDefault(s, id)
                    });
                }
                result["sceneBools"] = boolsOut;
            }
            if (args["sceneInts"] is JArray intSpecs)
            {
                var intsOut = new JArray();
                foreach (var spec in intSpecs.OfType<JObject>())
                {
                    string s = spec.Value<string>("scene") ?? scene;
                    string id = spec.Value<string>("id") ?? "";
                    intsOut.Add(new JObject
                    {
                        ["scene"] = s,
                        ["id"] = id,
                        ["value"] = sd.PersistentInts.GetValueOrDefault(s, id)
                    });
                }
                result["sceneInts"] = intsOut;
            }
        }

        if (args.Value<bool?>("includeCameraRumbles") == true)
            result["cameraRumbles"] = ReadCameraRumbles();

        bool wantObjects = args["rootName"] != null || args["rootNames"] != null || args["components"] != null ||
            args["pathContains"] != null || args["nameRegex"] != null;
        if (wantObjects)
        {
            var components = (args["components"] as JArray)?.Select(t => t.Value<string>() ?? "")
                .Where(s => s.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? pathContains = args.Value<string>("pathContains");
            string? nameRegexText = args.Value<string>("nameRegex");
            Regex? nameRegex = string.IsNullOrEmpty(nameRegexText) ? null : new Regex(nameRegexText, RegexOptions.CultureInvariant);
            bool includeInactive = args.Value<bool?>("includeInactive") ?? true;
            bool includeFsmGraph = args.Value<bool?>("includeFsmGraph") ?? false;
            bool includeRenderers = args.Value<bool>("includeRenderers");
            int limit = Math.Clamp(args.Value<int?>("limit") ?? 50, 1, 200);

            using var paths = TransformPath.ReadSnapshot();
            var matched = new JArray();
            var seen = new HashSet<int>();
            foreach (var root in QueryRoots(args, SceneManager.GetActiveScene()))
            {
                foreach (var tr in root.GetComponentsInChildren<Transform>(includeInactive))
                {
                    if (matched.Count >= limit) break;
                    var go = tr.gameObject;
                    if (!seen.Add(go.GetInstanceID())) continue;
                    if (nameRegex != null && !nameRegex.IsMatch(go.name)) continue;
                    string path = TransformPath.PathOf(tr);
                    if (!string.IsNullOrEmpty(pathContains) &&
                        path.IndexOf(pathContains, StringComparison.OrdinalIgnoreCase) < 0) continue;

                    var entry = DescribeObject(go, path, components, includeFsmGraph, includeRenderers);
                    if (entry != null) matched.Add(entry);
                }
                if (matched.Count >= limit) break;
            }
            if (matched.Count < limit && args.Value<bool?>("includeCameraEffects") == true && manager?.gameCams is { } cameras)
                foreach (var child in cameras.GetComponentsInChildren<Transform>(includeInactive))
                {
                    if (nameRegex == null || !nameRegex.IsMatch(child.name)) continue;
                    string path = TransformPath.PathOf(child);
                    if (pathContains != null && path.IndexOf(pathContains, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (seen.Add(child.gameObject.GetInstanceID()) && DescribeObject(child.gameObject, path, components, includeFsmGraph, includeRenderers) is { } entry)
                        matched.Add(entry);
                    if (matched.Count >= limit) break;
                }
            result["objects"] = matched;
            result["objectLimit"] = limit;
        }

        return result;
    }

    private static IEnumerable<GameObject> QueryRoots(JObject args, Scene scene)
    {
        var roots = args.Value<bool?>("includeAdditive") == true ? Combat.CombatSceneObjects.Roots() : scene.GetRootGameObjects();
        if (args.Value<bool>("includePersistent") && GameManager.instance is { } manager &&
            manager.gameObject.scene is { name: "DontDestroyOnLoad", isLoaded: true } persistent)
            roots = roots.Concat(persistent.GetRootGameObjects());
        string? rootName = args.Value<string>("rootName");
        // Filter before walking descendants or building indexed paths on the game thread.
        if (!string.IsNullOrEmpty(rootName)) return roots.Where(root => root.name == rootName);
        var rootNames = (args["rootNames"] as JArray)?.Values<string>().ToHashSet(StringComparer.Ordinal);
        return rootNames == null ? roots : roots.Where(root => rootNames.Contains(root.name));
    }

    private static JObject? DescribeObject(GameObject go, string path, HashSet<string> filterComponents, bool includeFsmGraph, bool includeRenderers)
    {
        var comps = go.GetComponents<Component>().Where(c => c != null).ToArray();
        if (filterComponents.Count > 0 && !comps.Any(c => MatchesComponentFilter(c, filterComponents)))
            return null;

        var pos = go.transform.position;
        var obj = new JObject
        {
            ["name"] = go.name,
            ["path"] = path,
            ["active"] = go.activeInHierarchy,
            ["activeSelf"] = go.activeSelf,
            ["layer"] = go.layer,
            ["x"] = Math.Round(pos.x, 3),
            ["y"] = Math.Round(pos.y, 3),
            ["z"] = Math.Round(pos.z, 3),
            ["rotationZ"] = Math.Round(go.transform.eulerAngles.z, 2)
        };

        var health = go.GetComponent<HealthManager>();
        if (health != null)
        {
            obj["health"] = new JObject
            {
                ["hp"] = health.hp,
                ["dead"] = health.isDead,
                ["invincible"] = health.IsInvincible,
                ["enabled"] = health.enabled
            };
        }

        if (includeRenderers)
        {
            var scale = go.transform.lossyScale;
            obj["worldScale"] = new JArray(scale.x, scale.y, scale.z);
            if (go.GetComponent<Rigidbody2D>() is { } body)
                obj["bodyPosition"] = new JArray(body.position.x, body.position.y);
            if (go.GetComponent<tk2dBaseSprite>() is { } tkSprite)
                obj["spriteScale"] = new JArray(tkSprite.scale.x, tkSprite.scale.y, tkSprite.scale.z);
            obj["renderers"] = new JArray(go.GetComponents<Renderer>().Select(renderer => new JObject
            {
                ["type"] = renderer.GetType().Name,
                ["enabled"] = renderer.enabled,
                ["forceRenderingOff"] = renderer.forceRenderingOff,
                ["isVisible"] = renderer.isVisible,
                ["spriteAlpha"] = renderer is SpriteRenderer sprite ? new JValue(sprite.color.a) : JValue.CreateNull(),
                ["top"] = renderer.bounds.max.y
            }));
        }

        var sprite = go.GetComponent<SpriteRenderer>();
        if (sprite != null) obj["spriteRenderer"] = new JObject { ["enabled"] = sprite.enabled, ["sprite"] = sprite.sprite?.name,
            ["angle"] = Math.Round(go.transform.eulerAngles.z, 2) };

        if (go.GetComponent<ParticleSystem>() is { } particles)
        {
            obj["particles"] = new JObject { ["emitting"] = particles.isEmitting,
                ["count"] = particles.particleCount, ["time"] = Math.Round(particles.time, 3) };
        }

        if (go.GetComponent<tk2dSpriteAnimator>() is { } animation)
            obj["spriteAnimation"] = new JObject { ["clip"] = animation.CurrentClip?.name,
                ["playing"] = animation.Playing, ["fps"] = animation.ClipFps,
                ["time"] = animation.CurrentClip == null ? 0 : Math.Round(animation.ClipTimeSeconds, 3),
                ["frame"] = go.GetComponent<tk2dBaseSprite>()?.spriteId };

        var colliders = go.GetComponents<Collider2D>();
        if (colliders.Length > 0 && (filterComponents.Count == 0 || filterComponents.Contains("Collider2D") || health != null))
        {
            obj["colliders"] = new JArray(colliders.Select(c => new JObject
            {
                ["type"] = c.GetType().Name,
                ["enabled"] = c.enabled,
                ["active"] = c.isActiveAndEnabled,
                ["trigger"] = c.isTrigger,
                ["center"] = new JArray(Math.Round(c.bounds.center.x, 3), Math.Round(c.bounds.center.y, 3)),
                ["size"] = new JArray(Math.Round(c.bounds.size.x, 3), Math.Round(c.bounds.size.y, 3))
            }));
        }

        var fsms = go.GetComponents<PlayMakerFSM>();
        if (fsms.Length > 0)
        {
            obj["fsms"] = new JArray(fsms.Select(f =>
            {
                var info = new JObject
                {
                    ["name"] = f.FsmName,
                    ["state"] = f.ActiveStateName,
                    ["enabled"] = f.enabled
                };
                if (includeFsmGraph)
                {
                    info["states"] = new JArray(f.FsmStates.Select(s => new JObject
                    {
                        ["name"] = s.Name,
                        ["transitions"] = new JArray(s.Transitions.Select(t => $"{t.EventName}->{t.ToState}"))
                    }));
                }
                return info;
            }));
        }

        var tp = go.GetComponent<TransitionPoint>();
        if (tp != null)
        {
            obj["transition"] = new JObject
            {
                ["targetScene"] = tp.targetScene,
                ["entryPoint"] = tp.entryPoint,
                ["isADoor"] = tp.isADoor,
                ["enabled"] = tp.isActiveAndEnabled
            };
        }

        var pbi = go.GetComponent<PersistentBoolItem>();
        if (pbi != null)
        {
            _ = pbi.ItemData;
            obj["persistentBool"] = new JObject
            {
                ["scene"] = pbi.GetSceneName(),
                ["id"] = pbi.GetId(),
                ["value"] = pbi.GetCurrentValue(),
                ["semiPersistent"] = pbi.GetIsSemiPersistent()
            };
        }

        var pickup = go.GetComponent<CollectableItemPickup>();
        var interaction = pickup != null ? PickupInteraction(pickup) : go.GetComponent<InteractableBase>();
        if (interaction != null)
        {
            obj["interaction"] = new JObject
            {
                ["available"] = interaction.isActiveAndEnabled && !interaction.IsDisabled,
                ["showing"] = interaction.isActiveAndEnabled && InteractionShowing(interaction)
            };
        }
        if (pickup != null)
        {
            obj["pickup"] = new JObject
            {
                ["item"] = pickup.Item?.name,
                ["amount"] = (pickup.Item as CollectableItem)?.CollectedAmount,
                ["enabled"] = pickup.isActiveAndEnabled,
                ["consumed"] = PickupConsumed(pickup),
                ["ready"] = pickup.isActiveAndEnabled && Time.timeAsDouble >= PickupReadyTime(pickup)
            };
        }

        var battle = go.GetComponent<BattleScene>();
        if (battle != null)
        {
            obj["battleScene"] = new JObject
            {
                ["started"] = (bool)AccessTools.Field(typeof(BattleScene), "started").GetValue(battle),
                ["completed"] = (bool)AccessTools.Field(typeof(BattleScene), "completed").GetValue(battle),
                ["currentWave"] = (int)AccessTools.Field(typeof(BattleScene), "currentWave").GetValue(battle),
                ["currentEnemies"] = (int)AccessTools.Field(typeof(BattleScene), "currentEnemies").GetValue(battle),
                ["completionFlag"] = AccessTools.Field(typeof(BattleScene), "setPDBoolOnEnd").GetValue(battle) as string
            };
        }

        return obj;
    }

    private static bool MatchesComponentFilter(Component c, HashSet<string> filters)
    {
        for (Type? t = c.GetType(); t != null && t != typeof(object); t = t.BaseType)
        {
            if (filters.Contains(t.Name))
                return true;
        }
        return false;
    }

    internal static JObject FsmAct(JObject args)
    {
        string action = args.Value<string>("action") ?? throw new ArgumentException("Missing 'action'.");
        var go = ResolveTargetObject(args);
        string path = TransformPath.PathOf(go.transform);

        if (action == "setActive")
        {
            bool active = args["active"]?.Value<bool>() ?? throw new ArgumentException("Missing boolean 'active'.");
            go.SetActive(active);
            return new JObject { ["path"] = path, ["action"] = action, ["active"] = go.activeInHierarchy };
        }

        if (action == "pickupInstant")
        {
            var pickup = go.GetComponent<CollectableItemPickup>()
                ?? throw new InvalidOperationException($"No CollectableItemPickup on '{path}'.");
            AccessTools.Method(typeof(CollectableItemPickup), "DoPickupInstant").Invoke(pickup, Array.Empty<object>());
            return new JObject
            {
                ["path"] = path, ["action"] = action, ["item"] = pickup.Item?.name,
                ["toolUnlocked"] = pickup.Item is ToolItem tool ? tool.IsUnlocked : (bool?)null
            };
        }

        string? fsmName = args.Value<string>("fsmName");
        var fsms = go.GetComponents<PlayMakerFSM>();
        var fsm = string.IsNullOrEmpty(fsmName)
            ? (fsms.Length == 1 ? fsms[0] : throw new ArgumentException($"Specify 'fsmName'; found {fsms.Length} FSMs on '{path}'."))
            : fsms.SingleOrDefault(f => f.FsmName == fsmName)
              ?? throw new ArgumentException($"FSM '{fsmName}' not found on '{path}'.");

        string before = fsm.ActiveStateName;
        switch (action)
        {
            case "sendEvent":
            {
                string evt = args.Value<string>("event") ?? throw new ArgumentException("Missing 'event'.");
                fsm.SendEvent(evt);
                break;
            }
            case "setState":
            {
                string state = args.Value<string>("state") ?? throw new ArgumentException("Missing 'state'.");
                if (!fsm.FsmStates.Any(s => s.Name == state))
                    throw new ArgumentException($"Unknown state '{state}' on FSM '{fsm.FsmName}'.");
                fsm.SetState(state);
                break;
            }
            case "getVars":
            {
                var vars = new JObject
                {
                    ["bools"] = new JObject(fsm.FsmVariables.BoolVariables.Select(v => new JProperty(v.Name, v.Value))),
                    ["ints"] = new JObject(fsm.FsmVariables.IntVariables.Select(v => new JProperty(v.Name, v.Value))),
                    ["floats"] = new JObject(fsm.FsmVariables.FloatVariables.Select(v => new JProperty(v.Name, v.Value))),
                    ["strings"] = new JObject(fsm.FsmVariables.StringVariables.Select(v => new JProperty(v.Name, v.Value))),
                    ["gameObjects"] = new JObject(fsm.FsmVariables.GameObjectVariables.Select(v =>
                        new JProperty(v.Name, v.Value != null ? v.Value.name : null)))
                };
                return new JObject
                {
                    ["path"] = path,
                    ["fsm"] = fsm.FsmName,
                    ["state"] = fsm.ActiveStateName,
                    ["enabled"] = fsm.enabled,
                    ["variables"] = vars
                };
            }
            case "setBool":
            {
                string v = args.Value<string>("varName") ?? throw new ArgumentException("Missing 'varName'.");
                var target = fsm.FsmVariables.FindFsmBool(v) ?? throw new ArgumentException($"Unknown FSM bool '{v}'.");
                target.Value = args["value"]?.Value<bool>() ?? throw new ArgumentException("Missing boolean 'value'.");
                break;
            }
            case "setInt":
            {
                string v = args.Value<string>("varName") ?? throw new ArgumentException("Missing 'varName'.");
                var target = fsm.FsmVariables.FindFsmInt(v) ?? throw new ArgumentException($"Unknown FSM int '{v}'.");
                target.Value = args["value"]?.Value<int>() ?? throw new ArgumentException("Missing integer 'value'.");
                break;
            }
            case "setFloat":
            {
                string v = args.Value<string>("varName") ?? throw new ArgumentException("Missing 'varName'.");
                var target = fsm.FsmVariables.FindFsmFloat(v) ?? throw new ArgumentException($"Unknown FSM float '{v}'.");
                target.Value = args["value"]?.Value<float>() ?? throw new ArgumentException("Missing numeric 'value'.");
                break;
            }
            case "setString":
            {
                string v = args.Value<string>("varName") ?? throw new ArgumentException("Missing 'varName'.");
                var target = fsm.FsmVariables.FindFsmString(v) ?? throw new ArgumentException($"Unknown FSM string '{v}'.");
                target.Value = args["value"]?.Value<string>() ?? throw new ArgumentException("Missing string 'value'.");
                break;
            }
            default:
                throw new ArgumentException($"Unsupported fsm.act action '{action}'.");
        }

        return new JObject
        {
            ["path"] = path,
            ["fsm"] = fsm.FsmName,
            ["action"] = action,
            ["stateBefore"] = before,
            ["stateAfter"] = fsm.ActiveStateName,
            ["active"] = go.activeInHierarchy
        };
    }

    internal static GameObject ResolveTargetObject(JObject args)
    {
        string? exactPath = args.Value<string>("path");
        string? suffix = args.Value<string>("pathSuffix");
        string? name = args.Value<string>("name");
        bool includeInactive = args.Value<bool?>("includeInactive") ?? true;
        var scene = SceneManager.GetActiveScene();
        var candidates = new List<GameObject>();
        foreach (var root in QueryRoots(args, scene))
        {
            foreach (var tr in root.GetComponentsInChildren<Transform>(includeInactive))
            {
                if (!string.IsNullOrEmpty(exactPath))
                {
                    if (TransformPath.PathOf(tr) == exactPath) candidates.Add(tr.gameObject);
                }
                else if (!string.IsNullOrEmpty(suffix))
                {
                    if (TransformPath.PathOf(tr).EndsWith(suffix, StringComparison.Ordinal)) candidates.Add(tr.gameObject);
                }
                else if (!string.IsNullOrEmpty(name))
                {
                    if (tr.gameObject.name == name) candidates.Add(tr.gameObject);
                }
                else
                {
                    throw new ArgumentException("Specify 'path', 'pathSuffix', or 'name'.");
                }
            }
        }
        if (candidates.Count == 0)
            throw new ArgumentException($"No GameObject matched target in scene '{scene.name}'.");
        if (candidates.Count > 1)
        {
            string sample = string.Join(", ", candidates.Take(5).Select(g => TransformPath.PathOf(g.transform)));
            throw new ArgumentException($"Ambiguous target ({candidates.Count} matches): {sample}");
        }
        return candidates[0];
    }

    private static JToken SafeToken(object? value) => value switch
    {
        null => JValue.CreateNull(),
        bool b => new JValue(b),
        byte b => new JValue(b),
        short s => new JValue(s),
        int i => new JValue(i),
        long l => new JValue(l),
        float f => new JValue(f),
        double d => new JValue(d),
        string s => new JValue(s),
        Enum e => new JValue(e.ToString()),
        _ => new JValue(Convert.ToString(value, CultureInfo.InvariantCulture))
    };
}
