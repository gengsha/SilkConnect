using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect;

internal static class DebugFaydownProbe
{
    internal static JObject Approach(HeroController? hero)
    {
        var scene = SceneManager.GetActiveScene();
        if (!TestRuntime.IsRoomTest || scene.name != "Peak_08b")
            throw new InvalidOperationException("Faydown placement requires the isolated Peak_08b room test.");
        if (hero == null || !hero.CanInput())
            throw new InvalidOperationException("Faydown placement requires a controllable hero.");
        if (PlayerData.instance.hasDoubleJump || !PlayerData.instance.hasNeedolin)
            throw new InvalidOperationException("Faydown placement requires Needolin and an unclaimed double jump.");

        var sequence = scene.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(true))
            .SingleOrDefault(machine => machine.isActiveAndEnabled && machine.gameObject.name == "DJ Get Sequence" &&
                machine.FsmName == "DJ Get Sequence");
        if (sequence == null)
            throw new InvalidOperationException("The native DJ Get Sequence FSM is unavailable in Peak_08b.");

        int terrain = LayerMask.GetMask("Terrain");
        if (terrain == 0) throw new InvalidOperationException("The native Terrain layer is unavailable.");

        Vector2 target = sequence.transform.position;
        float[] offsets = { -0.8f, -1.15f, -0.45f, 0.45f, 0.8f, 1.15f };
        var floor = offsets
            .Select(offset => Physics2D.Raycast(new Vector2(target.x + offset, target.y + 4f), Vector2.down, 10f, terrain))
            .Where(hit => hit.collider != null && !hit.collider.isTrigger && hit.normal.y >= 0.6f &&
                Mathf.Abs(target.y - hit.point.y) <= 5f)
            .OrderBy(hit => Mathf.Abs(hit.point.x - target.x))
            .FirstOrDefault();
        if (floor.collider == null || Mathf.Abs(floor.point.x - target.x) > 1.5f)
            throw new InvalidOperationException("No walkable Terrain was found beside the native Faydown trigger.");

        var body = hero.GetComponent<Rigidbody2D>() ?? throw new InvalidOperationException("Hero body is missing.");
        Vector3 landing = new(floor.point.x, floor.point.y + 0.72f, hero.transform.position.z);
        hero.move_input = 0f;
        hero.transform.position = landing;
        body.position = landing;
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();

        return new JObject
        {
            ["scene"] = scene.name,
            ["targetX"] = target.x,
            ["targetY"] = target.y,
            ["groundX"] = floor.point.x,
            ["groundY"] = floor.point.y,
            ["landingX"] = landing.x,
            ["landingY"] = landing.y,
            ["sequenceState"] = sequence.ActiveStateName
        };
    }
}
