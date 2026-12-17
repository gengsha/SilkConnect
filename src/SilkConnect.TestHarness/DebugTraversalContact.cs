using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;

namespace SilkConnect;

// Watches a single authored running/jumping fixture during an isolated input route.
internal sealed class DebugTraversalContact : IDisposable
{
    private readonly HeroController hero;
    private readonly Action detach;
    private readonly Vector2 start;
    private readonly int healthBefore;
    private Vector2? contact;
    private int hits;
    private float furthestX, highestY;

    internal DebugTraversalContact(HeroController hero, string scene, JObject fixture)
    {
        if (!TestRuntime.IsRoomTest || scene is not ("Peak_01" or "Coral_24" or "Shadow_19" or "Bay_Island_Clam") ||
            !hero.CanInput() || hero.cState.dead)
            throw new InvalidOperationException("The traversal probe requires a ready client in an isolated traversal scene.");

        this.hero = hero;
        string targetPath = fixture.Value<string>("path") ?? "";
        var target = SceneManager.GetActiveScene().GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<Transform>())
            .Single(tr => TransformPath.PathOf(tr) == targetPath);
        var collider = target.GetComponents<Collider2D>().FirstOrDefault(c => c.isActiveAndEnabled)
            ?? throw new InvalidOperationException("The traversal target has no active collider.");
        var hook = scene == "Peak_01" && target.name == "Peaks Drifter (21)" ? target.GetComponent<HarpoonHook>() : null;
        var tree = scene == "Coral_24" && targetPath == "coral_crust_tree (5)[0]/Coral Crust Tree Activator[0]"
            ? target.GetComponent<TimedActivator>() : null;
        var pod = scene == "Shadow_19" && target.name == "Swamp Bounce Pod (7)" ? target.GetComponent<BouncePod>() : null;
        bool clam = scene == "Bay_Island_Clam" && targetPath == "Clam Ground[0]";
        if (hook == null && tree == null && pod == null && !clam)
            throw new InvalidOperationException($"Unsupported traversal target {targetPath}.");

        if (fixture.Value<bool>("approach"))
        {
            var center = (Vector2)collider.bounds.center;
            // Begin the real attack just west of the target, or above it for a downstrike.
            var offset = hook != null ? new Vector2(-3.5f, 0) : tree != null ? new Vector2(-2.2f, 0.25f) : new Vector2(0, 2.8f);
            var position = center + offset;
            const int terrain = 1 << 8;
            if (clam)
            {
                // Stage the player on the same ledge as the first ground clam.
                var floor = Physics2D.Raycast(center + new Vector2(-1.65f, 2f), Vector2.down, 4f, terrain);
                if (floor.collider == null || floor.normal.y < 0.7f)
                    throw new InvalidOperationException("No floor beside the first ground clam.");
                position = floor.point + Vector2.up * 0.85f;
            }
            if (Physics2D.OverlapBox(position, new Vector2(0.7f, 1.45f), 0, terrain) != null ||
                Physics2D.Linecast(position, center, terrain).collider != null)
                throw new InvalidOperationException($"Terrain blocks the traversal approach from {position} to {center}.");
            var body = hero.GetComponent<Rigidbody2D>();
            hero.transform.position = new Vector3(position.x, position.y, hero.transform.position.z);
            body.position = position;
            body.linearVelocity = Vector2.zero;
            hero.FaceRight();
            Physics2D.SyncTransforms();
        }
        start = hero.transform.position;
        furthestX = start.x;
        highestY = start.y;
        healthBefore = PlayerData.instance.health;
        if (hook != null)
        {
            UnityAction listener = OnContact;
            hook.OnHookStart.AddListener(listener);
            detach = () => { if (hook != null) hook.OnHookStart.RemoveListener(listener); };
        }
        else if (tree != null)
        {
            UnityAction listener = OnContact;
            tree.OnActivated.AddListener(listener);
            detach = () => { if (tree != null) tree.OnActivated.RemoveListener(listener); };
        }
        else if (pod != null)
        {
            pod.BounceHit += OnContact;
            detach = () => { if (pod != null) pod.BounceHit -= OnContact; };
        }
        else detach = () => { };
    }

    private void OnContact()
    {
        hits++;
        if (!contact.HasValue)
        {
            contact = hero.transform.position;
            highestY = contact.Value.y;
        }
    }

    internal void Observe()
    {
        if (hero == null) return;
        var position = hero.transform.position;
        furthestX = Mathf.Max(furthestX, position.x);
        highestY = Mathf.Max(highestY, position.y);
    }

    internal JObject Report() => new()
    {
        ["hits"] = hits,
        ["forwardTravel"] = furthestX - start.x,
        ["peakRise"] = highestY - start.y,
        ["riseAfterContact"] = contact.HasValue ? highestY - contact.Value.y : 0,
        ["healthBefore"] = healthBefore,
        ["healthAfter"] = PlayerData.instance.health
    };

    public void Dispose() => detach();
}
