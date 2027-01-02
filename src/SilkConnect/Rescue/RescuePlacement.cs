#if WITH_SSMP
// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// HollowConnect/StoryRescuePlacement.cs.
// Adapted for Hollow Knight: Silksong (1.1.33502, Steam build 27590378):
// Safe footprint trail, local ground landing, moving-platform support carrier, teammate ground,
// aerial recovery with walljump check (PlayerData.hasWalljump + NonSlider), battle-gate isolation
// (BattleScene.gates / BG Control), and periodic anchor revalidation/relocation.

using System;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using UnityEngine;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace SilkConnect.Rescue;

internal sealed class RescuePlacement
{
    private sealed class Footprint
    {
        internal Vector2 Position;
        internal Vector2 LocalSupportPosition;
        internal Collider2D? Support;
    }

    private readonly RescueClient client;
    private readonly List<Footprint> trail = new();
    private int trailScene = int.MinValue;
    private uint trailRound;
    private uint anchorRequest;
    private uint anchorAccepted;
    private float nextSample;
    private float nextValidation;
    private float anchorDeadline;
    private float gateIsolationSince = -1f;
    private bool anchorPending;
    private bool hazardDeath, arena, waterDeath, frostTraversal;
    private float deathY, unreachableSince;
    internal string Source { get; private set; } = "none";
    private int anchorFailures;
    private Vector2 bodySize;
    private Vector2 bodyOffset;
    private Collider2D? support;
    private Vector2 supportLocal;

    internal bool AirAnchor { get; private set; }
    internal bool InPlaceAnchor { get; private set; }

    internal RescuePlacement(RescueClient client) => this.client = client;

    internal void Reset()
    {
        trail.Clear();
        trailScene = int.MinValue;
        support = null;
        AirAnchor = false;
        InPlaceAnchor = false;
        anchorRequest = 0;
        anchorAccepted = 0;
        anchorPending = false;
        anchorFailures = 0;
        nextSample = 0f;
        nextValidation = 0f;
        gateIsolationSince = -1f;
    }

    internal void BeginDown(HeroController hero, bool isTerrainHazardDeath, bool inBoss, bool rushingWater, bool frostTraversal)
    {
        var scene = UnitySceneManager.GetActiveScene();
        if (trailScene != scene.handle || trailRound != client.Round)
            trail.Clear();
        trailScene = scene.handle;
        trailRound = client.Round;

        CaptureBody(hero, out bodySize, out bodyOffset);
        hazardDeath = isTerrainHazardDeath;
        waterDeath = rushingWater;
        this.frostTraversal = frostTraversal;
        arena = inBoss;
        deathY = hero.transform.position.y;
        unreachableSince = -1f;
        Source = "none";
        support = null;
        AirAnchor = false;
        InPlaceAnchor = false;
        anchorRequest = 0;
        anchorAccepted = 0;
        anchorPending = false;
        anchorFailures = 0;
        nextValidation = Time.unscaledTime + 0.5f;
        gateIsolationSince = -1f;
    }

    internal Vector3? FindInitialRescuePosition(HeroController hero)
    {
        var origin = (Vector2)hero.transform.position;
        Physics2D.SyncTransforms();
        // A marker elsewhere in the scene is not an authored placement for this death.
        // Keep ordinary deaths in place when the current area has no nearby native anchor.
        if (!arena && !hazardDeath && !HasNearbyNativeMarker(origin) && TryKeepAnchorInPlace(hero, origin))
            return origin;

        var landing = FindRescuePosition(hero);
        // The nearest native marker may only be reachable after respawning from a bench.
        // Failure to find a reachable alternative does not make a clear death point unsafe.
        return landing ?? (TryKeepAnchorInPlace(hero, origin) ? origin : (Vector3?)null);
    }

    private static bool HasNearbyNativeMarker(Vector2 origin)
    {
        var scene = UnitySceneManager.GetActiveScene();
        var markers = UnityEngine.Object.FindObjectsByType<HeroCorpseMarker>(FindObjectsSortMode.None);
        foreach (var marker in markers)
        {
            if (marker == null || marker.gameObject.scene.handle != scene.handle) continue;
            var point = marker.transform.position;
            if (RescuePlacementRules.IsWithinNativeMarkerRadius(origin.x, origin.y, point.x, point.y))
                return true;
        }
        return false;
    }

    internal Vector3? FindNeedleRevivePosition(HeroController hero)
    {
        // A confirmed strike is stronger evidence than a rescuer's next (possibly
        // airborne) heartbeat. Only physical safety still needs revalidation.
        if (arena && !InPlaceAnchor)
        {
            Physics2D.SyncTransforms();
            if (AirAnchor && HasAirSpace(hero, client.DeathPosition)) return client.DeathPosition;
            if (TryLanding(hero, client.DeathPosition, .25f, false, out var same, out _) &&
                Vector2.Distance(same, client.DeathPosition) < .3f) return client.DeathPosition;
        }
        if (InPlaceAnchor)
        {
            Physics2D.SyncTransforms();
            if (CanReviveAt(hero, client.DeathPosition)) return client.DeathPosition;
        }
        return FindRescuePosition(hero);
    }

    private bool TryKeepAnchorInPlace(HeroController hero, Vector2 point)
    {
        if (hazardDeath || !CanReviveAt(hero, point) || arena && !HasStrikeSpace(hero, point) && !HasAirStrikeSpace(hero, point)) return false;
        Source = "in-place";
        InPlaceAnchor = true;
        AirAnchor = false;
        support = null;
        return true;
    }

    private bool CanReviveAt(HeroController hero, Vector2 point) =>
        RescueParty.Finite(point.x) && RescueParty.Finite(point.y) && !IsOccupied(hero, point);

    internal void Tick()
    {
        var scene = UnitySceneManager.GetActiveScene();
        if (trailScene != scene.handle || trailRound != client.Round)
        {
            trail.Clear();
            trailScene = scene.handle;
            trailRound = client.Round;
            support = null;
        }

        var hero = HeroController.instance;
        var gm = GameManager.instance;
        if (hero == null || gm == null || !client.Playable || client.Resetting || client.Returning ||
            client.ChangingScene || gm.isPaused)
            return;

        if (!client.Down)
        {
            frostTraversal = false;
            if (Time.unscaledTime < nextSample || !hero.acceptingInput || hero.controlReqlinquished ||
                hero.cState.dead || hero.cState.transitioning || hero.cState.hazardDeath || hero.cState.hazardRespawning)
                return;

            nextSample = Time.unscaledTime + 0.15f;
            var position = (Vector2)hero.transform.position;
            if (trail.Count > 0 && Vector2.Distance(trail[trail.Count - 1].Position, position) > 12f)
                trail.Clear();

            var fp = new Footprint { Position = position };
            if (hero.cState.onGround && TryLanding(hero, position, 0.4f, false, out var supported, out var sup) &&
                sup != null && Vector2.Distance(position, supported) < 0.5f)
            {
                fp.Support = sup;
                fp.LocalSupportPosition = sup.transform.InverseTransformPoint(supported);
            }

            if (trail.Count == 160) trail.RemoveAt(0);
            trail.Add(fp);
            return;
        }

        if (anchorPending && Time.unscaledTime >= anchorDeadline)
            OnAnchorFailed();

        if (client.Spectating || !client.RescueAvailable || client.GiveUpRequested || anchorPending ||
            client.LocalScene != client.DeathScene || Time.unscaledTime < nextValidation)
            return;

        nextValidation = Time.unscaledTime + 0.5f;
        Physics2D.SyncTransforms();

        if (IsIsolatedByBattleGate(hero))
        {
            if (gateIsolationSince < 0f) gateIsolationSince = Time.unscaledTime;
            if (Time.unscaledTime - gateIsolationSince >= 3.0f)
            {
                client.Log("[rescue] placement.gateIsolated -> requesting personal return");
                client.RequestPersonalReturn("战斗封门已隔开所有可救援队友，正在返回自己的复活点…");
            }
            return;
        }
        gateIsolationSince = -1f;

        if (InPlaceAnchor && !arena) return;
        // An airborne rescuer or one stale presence sample must not move a valid cocoon.
        if (arena && CanReviveAt(hero, client.DeathPosition))
        {
            if (HasStrikeSpace(hero, client.DeathPosition) || HasAirStrikeSpace(hero, client.DeathPosition))
            {
                unreachableSince = -1f;
                if (InPlaceAnchor) return;
            }
            else
            {
                if (unreachableSince < 0f) unreachableSince = Time.unscaledTime;
                if (Time.unscaledTime - unreachableSince < 2f) return;
            }
        }

        if (TryLanding(hero, client.DeathPosition, 0.25f, true, out var same, out _) &&
            Vector2.Distance(same, client.DeathPosition) < 0.3f)
        {
            AirAnchor = false;
            return;
        }
        if (AirAnchor && HasAirSpace(hero, client.DeathPosition) && (!arena || unreachableSince < 0f))
            return;

        var replacement = FindRescuePosition(hero);
        if (!replacement.HasValue)
        {
            // Lack of a witnessed route alone is not grounds for a forced return.
            if (arena && CanReviveAt(hero, client.DeathPosition) && (InPlaceAnchor || AirAnchor && HasAirSpace(hero, client.DeathPosition) ||
                TryLanding(hero, client.DeathPosition, .25f, false, out var floor, out _) &&
                Vector2.Distance(floor, client.DeathPosition) < .3f)) return;
            if (TryKeepAnchorInPlace(hero, client.DeathPosition))
            {
                client.Log("[rescue] placement.anchorUnavailable -> keeping current cocoon position");
                return;
            }
            client.Log("[rescue] placement.anchorUnavailable -> requesting personal return");
            client.RequestPersonalReturn("当前位置已无法安全救援，正在按原版死亡规则返回…");
            return;
        }

        if (anchorRequest >= int.MaxValue)
        {
            client.RequestPersonalReturn("当前位置已无法安全救援，正在按原版死亡规则返回…");
            return;
        }

        anchorPending = true;
        anchorDeadline = Time.unscaledTime + 3.0f;
        client.Log($"[rescue] placement.relocate serial={client.DeathSerial} source={Source} to=({replacement.Value.x:F2},{replacement.Value.y:F2})");
        client.SendAnchorProposal(++anchorRequest, replacement.Value.x, replacement.Value.y);
    }

    internal Vector3? FindRescuePosition(HeroController hero)
    {
        Physics2D.SyncTransforms();
        var origin = client.Down ? (Vector2)client.DeathPosition : (Vector2)hero.transform.position;

        if (client.Down && AirAnchor && HasAirSpace(hero, origin) && (!arena || HasAirStrikeSpace(hero, origin)))
            return new Vector3(origin.x, origin.y, hero.transform.position.z);

        bool Accept(Vector2 candidate, float drop, string source, out Vector3 result, Collider2D? carriedBy = null)
        {
            result = default;
            if (!TryLanding(hero, candidate, drop, true, out var supported, out var sup) || sup == null) return false;
            if (!HasRoute(hero, origin, supported, carriedBy))
            {
                // The straight line from the current to a witnessed deck cuts through
                // its underside. Check both legs around the lip, including gates.
                if (!(waterDeath || frostTraversal) || source != "teammate" || supported.y <= origin.y ||
                    Vector2.Distance(origin, supported) > 24f) return false;
                var above = new Vector2(origin.x, supported.y + .5f);
                if (!HasRoute(hero, origin, above) || !HasAirRoute(hero, above, supported)) return false;
            }
            AirAnchor = false;
            support = sup;
            supportLocal = sup.transform.InverseTransformPoint(supported);
            Source = source;
            result = new Vector3(supported.x, supported.y, hero.transform.position.z);
            return true;
        }

        Vector3? FollowTrail()
        {
            var previous = origin;
            for (int i = trail.Count - 1; i >= 0; i--)
            {
                var fp = trail[i];
                if (Vector2.Distance(previous, fp.Position) > 12f || !HasRoute(hero, previous, fp.Position))
                    break;
                previous = fp.Position;
                if (fp.Support == null || !fp.Support.enabled || !fp.Support.gameObject.activeInHierarchy)
                    continue;
                var candidate = (Vector2)fp.Support.transform.TransformPoint(fp.LocalSupportPosition);
                if (Vector2.Distance(fp.Position, candidate) > 2f ||
                    !TryLanding(hero, candidate, 0.6f, true, out var supported, out var sup) || sup == null ||
                    !HasRoute(hero, fp.Position, supported))
                    continue;
                if (arena && !RescuePlacementRules.ArenaTrail(waterDeath, supported.y - origin.y,
                    Vector2.Distance(origin, supported))) continue;
                Source = "trail";
                AirAnchor = false;
                support = sup;
                supportLocal = sup.transform.InverseTransformPoint(supported);
                return new Vector3(supported.x, supported.y, hero.transform.position.z);
            }
            return null;
        }

        // 1. Lethal terrain hazards (spikes/acid/pit) backtrack safe footprints first.
        if (hazardDeath)
        {
            var safeTrail = FollowTrail();
            if (safeTrail.HasValue) return safeTrail;
        }

        // 2. Nearby safe ground support.
        if (Accept(origin, arena ? RescuePlacementRules.ArenaBand : 20f, "nearby", out var nearby)) return nearby;

        // 3. Safe trail fallback for ordinary deaths.
        if (!hazardDeath)
        {
            var safeTrail = FollowTrail();
            if (safeTrail.HasValue) return safeTrail;
        }

        // 4. Nearby living teammate observed ground.
        foreach (var point in Witnesses().OrderBy(p => (p - origin).sqrMagnitude))
        {
            if (Vector2.Distance(point, origin) <= 24f && Accept(point, arena ? 1f : 4f, "teammate", out var teammate))
                return teammate;
        }

        // 5. Moving platform carrier only if a living peer currently stands on that same support.
        if (client.Down && support != null && support.enabled && support.gameObject.activeInHierarchy)
        {
            var carrier = support;
            var carried = (Vector2)carrier.transform.TransformPoint(supportLocal);
            if (Vector2.Distance(carried, origin) <= 24f &&
                client.Peers.Values.Any(p => p.Id != client.LocalId && p.Life == RescueLife.Alive && p.Scene == client.DeathScene &&
                    RescueClient.Now - p.Seen < RescueParty.FreshnessSeconds &&
                    TryLanding(hero, new Vector2(p.X, p.Y), 1f, false, out _, out var peerSupport) &&
                    peerSupport == carrier) &&
                Accept(carried, 1f, "carrier", out var moving, carrier))
            {
                return moving;
            }
        }

        if (arena && Witnesses().Any() && Accept(origin, 20f, "deep-witnessed", out var deep)) return deep;

        // 6. Validated aerial rescue anchor with floor or wall-jump recovery exit.
        return FindAirRescuePosition(hero, origin);
    }

    /// <summary>
    /// Finds a safe grounded landing near a surviving teammate's coordinates for Boss death revival,
    /// avoiding mid-air pogo/jump spots or overlapping hazards while staying right in the arena.
    /// </summary>
    internal Vector3? FindSafeNearPosition(HeroController hero, Vector3 nearPosition)
    {
        if (hero == null) return null;
        CaptureBody(hero, out bodySize, out bodyOffset);
        var probe = new Vector2(nearPosition.x, nearPosition.y);
        if (TryLanding(hero, probe, 8f, false, out var grounded, out _))
            return new Vector3(grounded.x, grounded.y, nearPosition.z);
        return null;
    }

    internal bool TryProposeExternalAnchor(HeroController hero, Vector2 target)
    {
        if (hero == null || anchorPending || !RescueParty.Finite(target.x) || !RescueParty.Finite(target.y))
            return false;
        var origin = (Vector2)client.DeathPosition;
        if (Vector2.Distance(origin, target) > 6f) return false;
        Physics2D.SyncTransforms();
        if (!TryLanding(hero, target, 1.5f, true, out var grounded, out var sup) || sup == null)
            return false;
        if (!HasRoute(hero, origin, grounded)) return false;

        support = sup;
        supportLocal = sup.transform.InverseTransformPoint(grounded);
        AirAnchor = false;
        anchorPending = true;
        anchorDeadline = Time.unscaledTime + 1.5f;
        anchorRequest++;
        client.SendAnchorProposal(anchorRequest, grounded.x, grounded.y);
        return true;
    }

    internal void ReceiveAnchor(RescuePacket m)
    {
        if (m.Id == client.LocalId && m.Value < 0 && m.Value != int.MinValue)
        {
            if (client.Down && !client.Returning && !client.Resetting &&
                m.Serial == client.DeathSerial && m.Scene == client.DeathScene &&
                anchorPending && (uint)-m.Value == anchorRequest)
                OnAnchorFailed();
            return;
        }

        if (client.Resetting || m.Serial == 0 || m.Value <= 0 ||
            !RescueParty.Finite(m.X) || !RescueParty.Finite(m.Y))
            return;

        if (m.Id == client.LocalId)
        {
            if (!client.Down || client.Spectating || client.Returning ||
                m.Serial != client.DeathSerial || m.Scene != client.DeathScene ||
                (uint)m.Value <= anchorAccepted || (uint)m.Value > anchorRequest)
                return;

            anchorAccepted = (uint)m.Value;
            InPlaceAnchor = false;
            unreachableSince = -1f;
            anchorPending = false;
            anchorFailures = 0;
            client.ApplyConfirmedAnchor(m.X, m.Y);
        }
    }

    private void OnAnchorFailed()
    {
        anchorPending = false;
        nextValidation = Time.unscaledTime + 0.5f;
        if (++anchorFailures >= 3 && client.Down && !client.Returning && !client.GiveUpRequested)
            client.RequestPersonalReturn("救援落点多次校验失败，正在按原版死亡规则返回…");
    }

    private Vector3? FindAirRescuePosition(HeroController hero, Vector2 origin)
    {
        foreach (var witness in Witnesses().OrderBy(p => (p - origin).sqrMagnitude))
        {
            if (Vector2.Distance(origin, witness) > 24f || !HasRoute(hero, origin, witness)) continue;
            foreach (var seed in new[] { origin, witness })
            {
                foreach (float dy in new[] { 0f, 2f, 4f })
                {
                    foreach (float dx in new[] { 0f, -1.5f, 1.5f, -3f, 3f, -6f, 6f, -9f, 9f })
                    {
                        var point = seed + new Vector2(dx, dy);
                        if (Vector2.Distance(point, origin) > 24f || Vector2.Distance(point, witness) > 12f ||
                            !HasRoute(hero, origin, point) || !HasAirRoute(hero, witness, point) ||
                            !HasAirSpace(hero, point) || arena && !HasAirStrikeSpace(hero, point))
                            continue;
                        support = null;
                        Source = "air";
                        AirAnchor = true;
                        return new Vector3(point.x, point.y, hero.transform.position.z);
                    }
                }
            }
        }
        return null;
    }

    private bool HasAirRoute(HeroController hero, Vector2 from, Vector2 to)
    {
        if (IsOccupied(hero, from) || IsOccupied(hero, to)) return false;
        GetBody(hero, out var size, out var offset);
        var delta = to - from;
        if (delta.magnitude < 0.1f) return true;
        return !Physics2D.BoxCastAll(from + offset, size * 0.94f, 0f, delta.normalized, delta.magnitude)
            .Any(h => SameRoomScene(h.collider) && !h.collider.transform.IsChildOf(hero.transform) &&
                (IsHazardDamage(h.collider) || IsSolid(h.collider, hero)) && h.distance < delta.magnitude - 0.05f);
    }

    private bool HasAirSpace(HeroController hero, Vector2 point)
    {
        GetBody(hero, out var size, out var offset);
        if (size.x < 0.1f || size.y < 0.1f || !HasAirRoute(hero, point, point + Vector2.down * 3f))
            return false;
        if (!new[] { -0.7f, 0.7f, -1.4f, 1.4f }.Any(dx => HasAirRoute(hero, point, point + Vector2.right * dx)))
            return false;

        foreach (float dx in new[] { 0f, -2f, 2f })
        {
            var target = point + Vector2.right * dx;
            if (TryLanding(hero, target, 12f, false, out var floor, out _) && HasAirRoute(hero, point, floor))
                return true;
        }

        if (PlayerData.instance == null || !PlayerData.instance.hasWalljump) return false;
        foreach (var direction in new[] { Vector2.left, Vector2.right })
        {
            foreach (var hit in Physics2D.RaycastAll(point + offset, direction, 3f).OrderBy(h => h.distance))
            {
                if (!IsSolid(hit.collider, hero) || IsHazardDamage(hit.collider) ||
                    hit.collider.gameObject.layer != (int)PhysLayers.TERRAIN ||
                    hit.collider.GetComponent<NonSlider>() != null ||
                    Math.Abs(hit.normal.x) < 0.9f || hit.distance <= size.x * 0.5f)
                    continue;
                var wall = new Vector2(hit.point.x + hit.normal.x * (size.x * 0.5f + 0.1f), point.y);
                if (HasAirRoute(hero, point, wall) && HasAirRoute(hero, wall, wall + Vector2.down * 3f))
                    return true;
            }
        }
        return false;
    }

    private bool TryLanding(HeroController hero, Vector2 target, float drop, bool requireStrikeSpace,
        out Vector2 landing, out Collider2D? landedSupport)
    {
        landing = default;
        landedSupport = null;
        GetBody(hero, out var size, out var offset);
        if (size.x < 0.1f || size.y < 0.1f) return false;

        foreach (float dx in new[] { 0f, 0.75f, -0.75f, 1.5f, -1.5f })
        {
            var ray = new Vector2(target.x + dx, target.y + 0.25f);
            float maxDist = Math.Max(0.1f, drop + size.y * 0.5f - offset.y + 0.35f);
            foreach (var hit in Physics2D.RaycastAll(ray, Vector2.down, maxDist).OrderBy(h => h.distance))
            {
                if (!IsSolid(hit.collider, hero) || IsHazardDamage(hit.collider) ||
                    hit.normal.y < 0.7f || hit.distance == 0f)
                    continue;
                var point = new Vector2(ray.x, hit.point.y + size.y * 0.5f - offset.y + 0.07f);
                if (point.y > target.y + 0.4f || target.y - point.y > drop || IsOccupied(hero, point))
                    continue;
                if (requireStrikeSpace && !HasStrikeSpace(hero, point) && !HasAirStrikeSpace(hero, point))
                    continue;
                landing = point;
                landedSupport = hit.collider;
                return true;
            }
        }
        return false;
    }

    private IEnumerable<Vector2> Witnesses() => client.Peers.Values
        .Where(p => p.Id != client.LocalId && p.Life == RescueLife.Alive && p.Scene == client.DeathScene &&
            RescueClient.Now - p.Seen < RescueParty.FreshnessSeconds && !Spectate.SpectateRuntime.IsPeerObserving(p.Id))
        .Select(p => new Vector2(p.X, p.Y));

    private bool ReachableStand(HeroController hero, Vector2 stand)
    {
        bool observed = false;
        foreach (var peer in Witnesses())
        {
            observed = true;
            if (!RescuePlacementRules.ArenaApproach(deathY, stand.y, peer.y) || Vector2.Distance(peer, stand) > 24f) continue;
            if (HasAirRoute(hero, peer, stand)) return true;
            // Allow a short jump over a lip, but never cast through a closed gate.
            var apex = new Vector2((peer.x + stand.x) * .5f, Math.Max(peer.y, stand.y) + 2f);
            if (Vector2.Distance(peer, stand) <= 8f && HasAirRoute(hero, peer, apex) && HasAirRoute(hero, apex, stand)) return true;
        }
        return !observed && Math.Abs(deathY - stand.y) <= RescuePlacementRules.ArenaBand;
    }

    private bool HasStrikeSpace(HeroController hero, Vector2 anchor)
    {
        foreach (float dx in new[] { -0.7f, 0.7f, -1.4f, 1.4f })
        {
            var target = anchor + Vector2.right * dx;
            if (TryLanding(hero, target, 0.6f, false, out var stand, out _) &&
                Math.Abs(stand.x - anchor.x) >= 0.45f && Math.Abs(stand.y - anchor.y) < 0.6f &&
                HasRoute(hero, anchor, stand) && (!arena || Math.Abs(stand.x - anchor.x) <= 1.5f &&
                    HasAirRoute(hero, anchor, stand) && ReachableStand(hero, stand)))
                return true;
        }
        return false;
    }

    private bool HasAirStrikeSpace(HeroController hero, Vector2 anchor)
    {
        foreach (float dx in new[] { -1.4f, 1.4f })
        {
            var approach = anchor + Vector2.right * dx;
            if (!HasAirRoute(hero, anchor, approach)) continue;
            if (Witnesses().Any(p => Vector2.Distance(p, approach) <= 12f &&
                (!arena || RescuePlacementRules.ArenaApproach(deathY, approach.y, p.y)) && HasAirRoute(hero, p, approach)))
                return true;
        }
        return false;
    }

    private bool HasRoute(HeroController hero, Vector2 from, Vector2 to, Collider2D? carriedBy = null)
    {
        var delta = to - from;
        float distance = delta.magnitude;
        if (distance < 0.1f) return true;
        GetBody(hero, out var size, out var offset);
        return !Physics2D.BoxCastAll(from + offset, size * 0.9f, 0f, delta / distance, distance)
            .Any(h => h.collider != carriedBy && IsSolid(h.collider, hero) && h.distance < distance - 0.12f);
    }

    private bool IsOccupied(HeroController hero, Vector2 point)
    {
        GetBody(hero, out var size, out var offset);
        return Physics2D.OverlapBoxAll(point + offset, size * 0.94f, 0f)
            .Any(c => SameRoomScene(c) && !c.transform.IsChildOf(hero.transform) &&
                (IsHazardDamage(c) || IsSolid(c, hero)));
    }

    private bool IsIsolatedByBattleGate(HeroController hero)
    {
        var survivors = client.Peers.Values.Where(p => p.Id != client.LocalId && p.Life == RescueLife.Alive).ToArray();
        if (survivors.Length == 0) return false;

        GetBody(hero, out var size, out var offset);
        foreach (var peer in survivors)
        {
            if (peer.Scene != client.DeathScene || RescueClient.Now - peer.Seen >= RescueParty.FreshnessSeconds)
                return false;
            var peerPos = new Vector2(peer.X, peer.Y);
            var delta = peerPos - (Vector2)client.DeathPosition;
            if (delta.magnitude < 0.15f) return false;
            bool blockedByGate = Physics2D.BoxCastAll((Vector2)client.DeathPosition + offset, size * 0.9f, 0f, delta.normalized, delta.magnitude)
                .Any(h => IsSolid(h.collider, hero) && h.distance < delta.magnitude - 0.12f &&
                    IsBattleGateCollider(h.collider) && OppositeSides(h.collider.bounds, client.DeathPosition, peerPos));
            if (!blockedByGate) return false;
        }
        return true;
    }

    private static bool IsBattleGateCollider(Collider2D collider)
    {
        for (var t = collider.transform; t != null; t = t.parent)
        {
            if (t.GetComponents<PlayMakerFSM>().Any(f => f.FsmName == "BG Control"))
                return true;
            if (t.name.IndexOf("Battle Gate", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }
        return false;
    }

    private static bool OppositeSides(Bounds gate, Vector2 from, Vector2 to) => gate.size.y >= gate.size.x
        ? (from.x < gate.min.x && to.x > gate.max.x) || (to.x < gate.min.x && from.x > gate.max.x)
        : (from.y < gate.min.y && to.y > gate.max.y) || (to.y < gate.min.y && from.y > gate.max.y);

    private static bool SameRoomScene(Collider2D collider)
    {
        if (collider == null) return false;
        string current = GameManager.GetBaseSceneName(UnitySceneManager.GetActiveScene().name);
        string candidate = GameManager.GetBaseSceneName(collider.gameObject.scene.name);
        return candidate == current;
    }

    private bool IsHazardDamage(Collider2D collider)
    {
        // Flow regions displace the hero through SwimBegin, without a DamageHero.
        if (collider.isTrigger)
        {
            if (collider.GetComponentInParent<SurfaceWaterRegion>() is { isActiveAndEnabled: true } region &&
                (region.IsFlowHazard || frostTraversal)) return true;
            if (frostTraversal && collider.GetComponentInParent<SlideSurface>() is { isActiveAndEnabled: true }) return true;
        }
        var damage = collider.GetComponentInParent<DamageHero>();
        if (damage == null || !damage.enabled || damage.damageDealt <= 0) return false;
        if (collider.GetComponentInParent<HealthManager>() != null) return false;
        // Terrain hazards (spikes, acid, lava, pit, etc.) always block safe rescue placement.
        return damage.hazardType != HazardType.NON_HAZARD && damage.hazardType != HazardType.ENEMY;
    }

    private bool IsSolid(Collider2D collider, HeroController hero)
    {
        if (collider == null || !collider.enabled || !collider.gameObject.activeInHierarchy ||
            !SameRoomScene(collider) || collider.isTrigger ||
            collider.transform.IsChildOf(hero.transform) ||
            collider.GetComponentInParent<RescueCocoonView>() != null ||
            collider.GetComponentInParent<HealthManager>() != null ||
            collider.gameObject.layer == (int)PhysLayers.ENEMIES)
            return false;

        // Exclude remote SSMP player containers from solid terrain geometry.
        if (client.IsRemoteAvatar(collider.transform)) return false;

        return !Physics2D.GetIgnoreLayerCollision((int)PhysLayers.PLAYER, collider.gameObject.layer);
    }

    private void GetBody(HeroController hero, out Vector2 size, out Vector2 offset)
    {
        if (client.Down && bodySize.x >= 0.1f && bodySize.y >= 0.1f)
        {
            size = bodySize;
            offset = bodyOffset;
            return;
        }
        CaptureBody(hero, out size, out offset);
    }

    private static void CaptureBody(HeroController hero, out Vector2 size, out Vector2 offset)
    {
        var col = hero.GetComponent<Collider2D>();
        if (col != null)
        {
            var bounds = col.bounds;
            size = bounds.size;
            offset = bounds.center - hero.transform.position;
            if (size.x >= 0.1f && size.y >= 0.1f) return;
        }
        var box = hero.GetComponent<BoxCollider2D>();
        if (box != null)
        {
            var scale = box.transform.lossyScale;
            size = new Vector2(Math.Abs(box.size.x * scale.x), Math.Abs(box.size.y * scale.y));
            offset = (Vector2)box.transform.TransformPoint(box.offset) - (Vector2)hero.transform.position;
            return;
        }
        size = new Vector2(0.75f, 1.4f);
        offset = Vector2.zero;
    }
}
#endif
