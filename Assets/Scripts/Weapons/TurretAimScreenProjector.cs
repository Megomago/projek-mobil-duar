using UnityEngine;

namespace Weapons
{
    /// <summary>
    /// Helper statis untuk UI ring. PENTING: ini memproyeksikan arah MONCONG LARAS
    /// (aimOrigin.position + aimOrigin.forward), BUKAN titik crosshair kamera.
    ///
    /// Dipakai WeaponAimIndicatorManager bersama ManualTurretController yang sedang
    /// memakai provider Player. Manager yang memutuskan kapan memanggil (turret AI
    /// tidak boleh digambari ring).
    /// </summary>
    public static class TurretAimScreenProjector
    {
        // Dipakai berurutan dari satu manager di LateUpdate, jadi aman dibagikan.
        private static readonly RaycastHit[] Buffer = new RaycastHit[32];

        /// <summary>
        /// Raycast dari moncong senjata, lalu proyeksikan titik hasilnya ke piksel layar.
        /// </summary>
        /// <param name="hitSomething">true kalau ray moncong kena objek selain diri sendiri.</param>
        public static bool TryProject(
            Camera cam,
            Transform aimOrigin,
            LayerMask mask,
            float maxDistance,
            Transform selfRoot,
            out Vector3 screenPoint,
            out bool hitSomething)
        {
            screenPoint = Vector3.zero;
            hitSomething = false;

            if (cam == null || aimOrigin == null) return false;

            Vector3 origin = aimOrigin.position;
            Vector3 direction = aimOrigin.forward;
            Vector3 worldPoint = origin + direction * maxDistance;

            int hitCount = Physics.RaycastNonAlloc(
                origin, direction, Buffer, maxDistance, mask, QueryTriggerInteraction.Ignore);

            float closest = float.MaxValue;
            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit hit = Buffer[i];
                if (hit.collider == null || hit.collider.isTrigger) continue;
                if (selfRoot != null && hit.transform.root == selfRoot) continue;

                if (hit.distance < closest)
                {
                    closest = hit.distance;
                    worldPoint = hit.point;
                    hitSomething = true;
                }
            }

            Vector3 viewport = cam.WorldToViewportPoint(worldPoint);

            // Di belakang kamera, proyeksi x/y kebalik arah — mirror biar ring
            // tetap menunjuk sisi yang benar (perilaku lama dipertahankan).
            if (viewport.z < 0f)
            {
                viewport.x = 1f - viewport.x;
                viewport.y = 1f - viewport.y;
            }

            screenPoint = new Vector3(
                viewport.x * Screen.width,
                viewport.y * Screen.height,
                viewport.z);
            return true;
        }
    }
}
