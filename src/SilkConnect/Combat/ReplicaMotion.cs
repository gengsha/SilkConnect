#if WITH_SSMP
// HC v0.3.3 PositionInterpolation adaptation; see PositionHistory.cs and the
// provenance record. Copyright the original authors. GPL-3.0-only.
using UnityEngine;
namespace SilkConnect.Combat;

internal sealed class ReplicaMotion : MonoBehaviour
{
    private readonly PositionHistory history = new();
    private Transform? parent;
    private float? visualDepth;
    private bool visualFacing;
    private float bellAngle, bellSpin, bellAngleTime;
    private bool spinBell;
    private KelpReplicaMesh? kelpMesh;
    internal bool WorldSpace = true;
    internal bool PredictPlayer;
    internal bool Controlled;
    internal float InterpolationDelay = .075f;
    internal uint AppliedFrames { get; private set; }
    internal uint Samples { get; private set; }
    // Avatars keep following their peers while the local pause menu is open.
    private float MotionTime => PredictPlayer ? Time.unscaledTime : Time.time;
    internal Vector3 Latest => history.HasSamples ? new Vector3(history.Latest.X, history.Latest.Y, history.Latest.Z) : (WorldSpace ? transform.position : transform.localPosition);
    internal void Push(Vector3 point, bool immediate = false)
    {
        bool changedParent = parent != transform.parent;
        parent = transform.parent;
        if (immediate || changedParent || !gameObject.activeInHierarchy) history.Clear();
        Samples++;
        if (history.Add(new System.Numerics.Vector3(point.x, point.y, point.z), MotionTime)) Apply(point);
    }
    internal void UseKelpMesh() => kelpMesh ??= KelpReplicaMesh.Create(gameObject);
    internal void PushBellAngle(float angle, float spin)
    {
        bellAngle = angle;
        bellSpin = spin;
        bellAngleTime = Time.time;
        spinBell = true;
        transform.rotation = Quaternion.Euler(0f, 0f, angle);
    }
    internal void StopBellSpin() => spinBell = false;

    internal void SetVisualFacing(float angle)
    {
        visualFacing = true;
        transform.rotation = Quaternion.Euler(0f, 0f, angle);
    }

    internal void ApplyPoseFacing(float facing, bool independentFlip = false)
    {
        // Registered special attacks couple their flip to the full angle frame.
        if (visualFacing && !independentFlip) return;
        var scale = transform.localScale;
        scale.x = Mathf.Abs(scale.x) * facing;
        transform.localScale = scale;
    }

    internal void SetVisualDepth(float depth)
    {
        visualDepth = depth;
        var position = transform.position;
        if (position.z == depth) return;
        position.z = depth;
        transform.position = position;
    }

    internal void Flush()
    {
        if (history.HasSamples)
        {
            var p = history.Latest; Apply(new Vector3(p.X, p.Y, p.Z));
        }
        history.Clear();
    }
    private void LateUpdate()
    {
        if (!Controlled) return;
        if (spinBell)
            transform.rotation = Quaternion.Euler(0f, 0f, bellAngle + bellSpin * Mathf.Min(Time.time - bellAngleTime, .8f));
        if (!history.HasSamples) return;
        using var measurement = CombatTiming.MeasureWindow("ReplicaMotion.LateUpdate");
        if (parent != transform.parent) { Flush(); parent = transform.parent; return; }
        // World poses arrive at 20 Hz. Leave room for jitter between updates.
        var p = history.Evaluate(MotionTime, PredictPlayer, PredictPlayer ? PositionHistory.Delay : InterpolationDelay);
        Apply(new Vector3(p.X, p.Y, p.Z)); AppliedFrames++;
    }
    private void Apply(Vector3 point)
    {
        if (WorldSpace)
        {
            if (visualDepth is float depth) point.z = depth;
            transform.position = point;
        }
        else transform.localPosition = point;
    }
    private void OnDisable()
    {
        Flush();
        kelpMesh?.Hide();
    }
    private void OnDestroy() => kelpMesh?.Dispose();
    internal static ReplicaMotion For(Transform target)
    {
        var motion = target.GetComponent<ReplicaMotion>() ?? target.gameObject.AddComponent<ReplicaMotion>();
        motion.Controlled = true;
        return motion;
    }
    internal static void Release(Transform target)
    {
        if (target.GetComponent<ReplicaMotion>() is not { } motion) return;
        motion.Flush();
        motion.kelpMesh?.Dispose();
        motion.kelpMesh = null;
        motion.visualDepth = null;
        motion.visualFacing = false;
        motion.StopBellSpin();
        motion.Controlled = false;
    }
}
#endif
