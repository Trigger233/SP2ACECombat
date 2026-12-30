using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Cameras;
using UnityEngine;

namespace SP2AC5Tunnel
{
    // 0.13.92: safety net for camera/terrain clipping in the arena.
    // The stock Orbit/Chase/Kill controllers call ForceCameraAboveTerrain,
    // but Fly-By has no collision clamp, and the stock check runs inside each
    // controller with slightly different target points. After every camera
    // controller has updated, clamp any non-first-person camera against
    // layer 20 (SP2's terrain layer) here as well. Runs only around the AC5
    // arena so the stock world's cameras are untouched.
    [DefaultExecutionOrder(10000)]
    internal sealed class Ac5CameraCollisionFix : MonoBehaviour
    {
        private string _loggedController = string.Empty;

        private void LateUpdate()
        {
            try
            {
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (scene == null || scene.LocalPlayer == null)
                    return;
                if (Ac5TunnelPlugin.DistanceToArena(scene.LocalPlayer.GlobalPosition) > 100f)
                    return;
                CameraManagerScript mgr = CameraManagerScript.Instance;
                if (mgr == null)
                    mgr = scene.CameraScript;
                if (mgr == null)
                    return;
                CameraController controller = mgr.Controller;
                if (controller == null)
                    return;
                // First-person/cockpit views and our own nose camera do not
                // push back; third-person and fly-by cameras do.
                if (controller is Ac5HudCameraController || controller.IsFirstPerson)
                    return;
                Transform cam = mgr.CameraTransform;
                Transform focal = mgr.CameraFocalPosition;
                if (cam == null || focal == null)
                    return;
                Vector3 target = focal.position;
                Vector3 camPos = cam.position;
                Vector3 delta = camPos - target;
                float dist = delta.magnitude;
                if (dist < 0.05f)
                    return;
                Vector3 dir = delta / dist;
                RaycastHit hit;
                if (Physics.Raycast(target, dir, out hit, dist, 1 << 20, QueryTriggerInteraction.Ignore))
                {
                    cam.position = hit.point - dir * 0.25f;
                    cam.LookAt(target, Vector3.up);
                    if (_loggedController != controller.Name)
                    {
                        _loggedController = controller.Name;
                        Ac5TunnelPlugin.Log.LogInfo(
                            "[AC5Tunnel] camera terrain collision applied: " +
                            controller.Name + " (layer 20)");
                    }
                }
            }
            catch { }
        }
    }
}
