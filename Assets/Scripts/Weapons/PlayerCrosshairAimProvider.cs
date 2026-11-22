using UnityEngine;

namespace Weapons
{
    /// <summary>
    /// Provider bidik untuk mode Player: raycast dari crosshair kamera player.
    /// TIDAK tahu apa-apa tentang AI, modul, roda, atau bounds kendaraan.
    ///
    /// Passive: tidak punya Update/LateUpdate. ManualTurretController memanggil
    /// GetAimTarget() langsung. RaycastNonAlloc memakai buffer sendiri per provider.
    /// </summary>
    public sealed class PlayerCrosshairAimProvider : MonoBehaviour, ITurretAimProvider
    {
        [Header("=== REFERENSI (migrasi dari ManualTurretController) ===")]
        public Camera playerCamera;
        public LayerMask aimMask = ~0;
        [Min(1f)] public float maxAimDistance = 1000f;
        public KeyCode freeLookKey = KeyCode.C;

        [Tooltip("Aktif hanya saat turret memakai jalur Player. Diatur oleh SetControlMode().")]
        public bool isActive = true;

        private readonly RaycastHit[] _raycastBuffer = new RaycastHit[32];

        public bool IsActive => isActive;

        private void Awake()
        {
            if (playerCamera == null)
                playerCamera = Camera.main;
        }

        public TurretAimTarget GetAimTarget()
        {
            if (!isActive) return TurretAimTarget.Invalid;

            if (playerCamera == null)
                playerCamera = Camera.main;
            if (playerCamera == null) return TurretAimTarget.Invalid;

            Ray ray = playerCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));

            // Trigger modul tidak boleh mengisi buffer 32 sebelum filter jalan.
            int hitCount = Physics.RaycastNonAlloc(
                ray, _raycastBuffer, maxAimDistance, aimMask, QueryTriggerInteraction.Ignore);

            float closest = float.MaxValue;
            Vector3 point = ray.GetPoint(maxAimDistance);
            Transform selfRoot = transform.root;

            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit hit = _raycastBuffer[i];
                if (hit.collider == null || hit.collider.isTrigger) continue;
                if (hit.transform.root == selfRoot) continue;

                if (hit.distance < closest)
                {
                    closest = hit.distance;
                    point = hit.point;
                }
            }

            float dist = closest == float.MaxValue ? maxAimDistance : closest;
            return new TurretAimTarget(point, TurretAimKind.Crosshair, dist);
        }
    }
}
