#if WITH_SSMP
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SilkConnect.Skins;
using UnityEngine;

namespace SilkConnect.Room;

// Opt-in on a short RoomTest route. Never call SetSprite or enable a material
// keyword here: those operations belong to the subsequent cache check.
internal sealed class SkinActionProbe
{
    private readonly string directory;
    private int actionTicks;
    private int lastFrame = -1;
    internal readonly JArray Frames = new();

    internal SkinActionProbe(string directory)
    {
        Directory.CreateDirectory(directory);
        this.directory = directory;
    }

    internal void Observe(HeroController hero)
    {
        if (lastFrame == Time.frameCount || Frames.Count >= 180) return;
        lastFrame = Time.frameCount;
        var client = RoomPlugin.Client;
        var peer = client?.Api?.ClientManager.Players.SingleOrDefault(p => p.IsInLocalScene && p.PlayerObject != null);
        if (peer?.PlayerObject == null || peer.PlayerContainer == null || client == null ||
            !client.TryGetLocalParticipant(out var local, out _)) return;
        var state = hero.cState;
        var speed = hero.GetComponent<Rigidbody2D>().linearVelocity;
        var frame = new JObject { ["frame"] = lastFrame, ["grounded"] = state.onGround,
            ["attack"] = state.attacking, ["dash"] = state.dashing, ["vx"] = speed.x, ["vy"] = speed.y,
            ["crest"] = PlayerData.instance.CurrentCrestID, ["peerCrest"] = peer.CrestType.ToString() };
        if ((state.attacking || state.dashing || !state.onGround || Mathf.Abs(speed.x) > 1) && ++actionTicks == 5)
        {
            var image = DebugCapture.Render();
            if (image != null)
            {
                string path = Path.Combine(directory, "skin-" + Guid.NewGuid().ToString("N") + ".png");
                File.WriteAllBytes(path, image);
                frame["shot"] = path;
                var status = SkinsPlugin.Instance?.SnapshotPeers().Single();
                frame["myView"] = status?.MyView.ToString();
                frame["receipt"] = status?.MySkinOnPeer.ToString();
            }
        }
        frame["local"] = Body(local, hero.gameObject, hero.gameObject);
        frame["remote"] = Body(peer.Id, peer.PlayerObject, peer.PlayerContainer);
        Frames.Add(frame);
    }

    private static JObject Body(ushort id, GameObject body, GameObject root)
    {
        var sprite = body.GetComponent<tk2dSprite>();
        var data = Live(sprite);
        data["player"] = id;
        data["container"] = root.GetInstanceID();
        data["x"] = body.transform.position.x;
        data["y"] = body.transform.position.y;
        var effects = new JArray();
        foreach (var effect in root.GetComponentsInChildren<tk2dSprite>())
        {
            if (effect == sprite || effect.Collection == null || effect.GetComponent<Renderer>() is not { enabled: true }) continue;
            var live = Live(effect);
            if (SkinCatalogRules.ClassifyCollection(live.Value<string>("key")!) != SkinCollectionTier.CoreCharacter) continue;
            effects.Add(live);
        }
        data["effects"] = effects;
        return data;
    }

    private static JObject Live(tk2dSprite sprite)
    {
        var renderer = sprite.GetComponent<Renderer>();
        var collection = sprite.Collection.inst;
        var definitions = collection.spriteDefinitions;
        var definition = (uint)sprite.spriteId < definitions.Length ? definitions[sprite.spriteId] : null;
        var texture = renderer.sharedMaterial?.mainTexture;
        // TK2D keeps the native atlas array even when the shared material is skinned.
        var native = definition != null && collection.textures is { } atlases && (uint)definition.materialId < atlases.Length
            ? atlases[definition.materialId] : null;
        var key = SkinCatalogRules.NormalizeCollectionKey(string.IsNullOrEmpty(collection.spriteCollectionName) ? collection.name : collection.spriteCollectionName);
        return new JObject { ["name"] = sprite.name, ["body"] = sprite.gameObject.GetInstanceID(),
            ["key"] = key == "Player Prefab" ? "Knight" : key,
            ["clip"] = sprite.GetComponent<tk2dSpriteAnimator>()?.CurrentClip?.name, ["visible"] = renderer.enabled && renderer.isVisible,
            ["collection"] = collection.GetInstanceID(), ["slot"] = definition?.materialId,
            ["texture"] = texture?.name, ["textureId"] = texture?.GetInstanceID(),
            ["sourceId"] = definition?.materialInst?.mainTexture?.GetInstanceID(), ["nativeId"] = native?.GetInstanceID() };
    }
}
#endif
