#if WITH_SSMP
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Combat;

// On the guest the authored mesh can stay at the initial pose while its collider and
// Transform follow the encounter. Draw the live tk2d mesh on a separate transform.
[DefaultExecutionOrder(10000)]
internal sealed class KelpReplicaMesh : MonoBehaviour
{
    private MeshFilter sourceMesh = null!, displayMesh = null!;
    private MeshRenderer source = null!, display = null!;
    private readonly MaterialPropertyBlock properties = new();
    private bool sourceWasHidden;
    private bool disposed;

    internal static KelpReplicaMesh? Create(GameObject actor)
    {
        if (actor.GetComponent<MeshFilter>() is not { } mesh || actor.GetComponent<MeshRenderer>() is not { } renderer) return null;
        var visual = new GameObject("SilkConnect Kelp Replica Mesh");
        SceneManager.MoveGameObjectToScene(visual, actor.scene);
        var driver = visual.AddComponent<KelpReplicaMesh>();
        driver.sourceMesh = mesh;
        driver.source = renderer;
        driver.sourceWasHidden = renderer.forceRenderingOff;
        driver.displayMesh = visual.AddComponent<MeshFilter>();
        driver.display = visual.AddComponent<MeshRenderer>();
        driver.display.shadowCastingMode = renderer.shadowCastingMode;
        driver.display.receiveShadows = renderer.receiveShadows;
        driver.LateUpdate();
        renderer.forceRenderingOff = true;
        return driver;
    }

    private void LateUpdate()
    {
        if (disposed) return;
        if (source == null) { Dispose(); return; }
        var pose = source.transform;
        transform.SetPositionAndRotation(pose.position, pose.rotation);
        transform.localScale = pose.lossyScale;
        gameObject.layer = source.gameObject.layer;
        display.sortingLayerID = source.sortingLayerID;
        display.sortingOrder = source.sortingOrder;
        display.renderingLayerMask = source.renderingLayerMask;
        if (displayMesh.sharedMesh != sourceMesh.sharedMesh) displayMesh.sharedMesh = sourceMesh.sharedMesh;
        if (display.sharedMaterial != source.sharedMaterial) display.sharedMaterial = source.sharedMaterial;
        source.GetPropertyBlock(properties);
        display.SetPropertyBlock(properties);
        display.enabled = !sourceWasHidden && source.enabled && source.gameObject.activeInHierarchy;
    }

    internal void Hide() { if (display != null) display.enabled = false; }

    internal void Dispose()
    {
        Hide();
        RestoreSource();
        if (this != null) Destroy(gameObject);
    }

    private void OnDestroy() => RestoreSource();

    private void RestoreSource()
    {
        if (disposed) return;
        disposed = true;
        if (source != null) source.forceRenderingOff = sourceWasHidden;
    }
}
#endif
