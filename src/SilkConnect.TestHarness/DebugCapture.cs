using System.Linq;
using UnityEngine;

namespace SilkConnect;

internal static class DebugCapture
{
    // Render the active display cameras into a shared texture at the current window size.
    internal static byte[]? Render()
    {
        var cameras = Camera.allCameras.Where(camera => camera.targetTexture == null && camera.targetDisplay == 0)
            .OrderBy(camera => camera.depth).ToArray();
        if (cameras.Length == 0)
            return null;

        int width = Screen.width >= 640 ? Screen.width : 1280;
        int height = Screen.height >= 360 ? Screen.height : 720;
        var previousTarget = RenderTexture.active;
        var target = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
        Texture2D? image = null;
        try
        {
            RenderTexture.active = target;
            GL.Clear(true, true, Color.black);
            foreach (var camera in cameras)
            {
                camera.targetTexture = target;
                try
                {
                    camera.Render();
                }
                finally
                {
                    camera.targetTexture = null;
                }
            }

#if WITH_SSMP
            if (Room.RoomPlugin.Client is { } client && Room.RoomPlugin.Hud is { } hud)
            {
                hud.Refresh(client);
                hud.Capture(target);
            }
#endif
            RenderTexture.active = target;
            image = new Texture2D(width, height, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
            var pixels = image.GetPixels32();
            var first = pixels[0];
            for (int i = 1; i < pixels.Length; ++i)
            {
                var color = pixels[i];
                if (color.r != first.r || color.g != first.g || color.b != first.b)
                    return image.EncodeToPNG();
            }
            return null;
        }
        finally
        {
            RenderTexture.active = previousTarget;
            RenderTexture.ReleaseTemporary(target);
            if (image != null)
                Object.Destroy(image);
        }
    }
}
