#if WITH_SSMP
// Adapted from HollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd),
// src/HollowConnect/NativeMaskGraphic.cs — GPL-3.0-only, Copyright (c) 2026 HollowConnect contributors.
using System;
using UnityEngine;
using UnityEngine.UI;

namespace SilkConnect.Room;

// Render native HUD tk2d sprite geometry and UVs inside the UGUI overlay without
// mutating or taking ownership of the game's textures or HUD FSMs.
internal sealed class NativeMaskGraphic : MaskableGraphic
{
    internal tk2dSpriteDefinition? Frame { get; private set; }
    public override Texture mainTexture => Frame?.material?.mainTexture ?? base.mainTexture;

    internal static tk2dSpriteAnimator? FindHudAnimator()
    {
        var cameras = GameCameras.instance;
        var root = cameras != null && cameras.hudCamera != null ? cameras.hudCamera.transform : null;
        if (root == null) return null;
        var direct = root.Find("Hud Canvas/Health/Health 1/Idle")?.GetComponent<tk2dSpriteAnimator>()
            ?? root.Find("Health/Health 1/Idle")?.GetComponent<tk2dSpriteAnimator>();
        if (direct != null) return direct;
        foreach (var fsm in root.GetComponentsInChildren<PlayMakerFSM>(true))
        {
            if (fsm.FsmName is not ("health_display" or "Health Display" or "Mask Display")) continue;
            tk2dSpriteAnimator? idle = fsm.transform.Find("Idle")?.GetComponent<tk2dSpriteAnimator>()
                ?? fsm.GetComponentInChildren<tk2dSpriteAnimator>(true);
            if (idle != null) return idle;
        }
        return null;
    }

    internal static tk2dSpriteDefinition? ReadFrame(tk2dSpriteAnimator? animator, params string[] clipNames)
    {
        if (animator == null) return null;
        foreach (var name in clipNames)
        {
            var clip = animator.GetClipByName(name);
            if (clip != null && clip.frames != null && clip.frames.Length > 0 &&
                clip.frames[0].spriteCollection != null && clip.frames[0].spriteCollection.inst != null)
                return clip.frames[0].spriteCollection.inst.spriteDefinitions[clip.frames[0].spriteId];
        }
        return null;
    }

    internal void SetFrame(tk2dSpriteDefinition? frame)
    {
        if (ReferenceEquals(Frame, frame)) return;
        Frame = frame;
        SetAllDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        if (Frame == null || Frame.positions == null || Frame.positions.Length == 0) return;
        float left = float.PositiveInfinity, right = float.NegativeInfinity;
        float bottom = float.PositiveInfinity, top = float.NegativeInfinity;
        foreach (var point in Frame.positions)
        {
            left = Mathf.Min(left, point.x); right = Mathf.Max(right, point.x);
            bottom = Mathf.Min(bottom, point.y); top = Mathf.Max(top, point.y);
        }
        var rect = GetPixelAdjustedRect();
        if (right <= left || top <= bottom) return;
        float scale = Mathf.Min(rect.width / (right - left), rect.height / (top - bottom));
        var center = new Vector2((left + right) * 0.5f, (bottom + top) * 0.5f);
        for (int i = 0; i < Frame.positions.Length; i++)
        {
            var point = (Vector2)Frame.positions[i];
            mesh.AddVert(rect.center + (point - center) * scale, color, Frame.uvs[i]);
        }
        for (int i = 0; i < Frame.indices.Length; i += 3)
            mesh.AddTriangle(Frame.indices[i], Frame.indices[i + 1], Frame.indices[i + 2]);
    }
}
#endif
