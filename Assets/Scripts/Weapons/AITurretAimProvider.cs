using UnityEngine;

namespace Weapons
{
    /// <summary>
    /// Provider bidik untuk musuh. TIDAK melakukan GetComponentsInChildren sendiri —
    /// semua data modul/roda/bodi diambil dari TargetAimSnapshot milik target.
    ///
    /// Passive: tidak punya Update/LateUpdate. ManualTurretController yang memanggil.
    /// </summary>
    public sealed class AITurretAimProvider : MonoBehaviour, ITurretAimProvider
    {
        public enum AimPriority
        {
            Module,
            Wheel,
            Dumb
        }

        [Header("=== MODE AI ===")]
        public AimPriority priority = AimPriority.Module;
        [Tooltip("Aktif hanya saat turret memakai jalur AI. Diatur oleh SetControlMode().")]
        public bool isActive = true;

        [Header("=== TARGET ===")]
        public Transform aiTarget;
        [Min(0f)] public float activationDistance = 150f;
        [Min(0.05f)] public float refreshInterval = 0.3f;

        public bool IsActive => isActive && aiTarget != null;

        private Transform _cachedTarget;
        private float _nextRefresh;
        private TargetAimSnapshot _snapshot;

        public TurretAimTarget GetAimTarget()
        {
            if (!IsActive) return TurretAimTarget.Invalid;

            Vector3 from = transform.position;
            float dist = Vector3.Distance(from, aiTarget.position);
            if (dist > activationDistance) return TurretAimTarget.Invalid;

            if (_cachedTarget != aiTarget || _snapshot == null || Time.time >= _nextRefresh)
            {
                _snapshot = TargetAimSnapshot.EnsureOn(aiTarget);
                _cachedTarget = aiTarget;
                _nextRefresh = Time.time + Mathf.Max(0.05f, refreshInterval);
            }

            // Target belum punya snapshot (atau gagal di-attach): fallback aman
            // ke posisi target itu sendiri, bukan error / bukan diam.
            if (_snapshot == null)
                return new TurretAimTarget(aiTarget.position, TurretAimKind.Body, dist);

            switch (priority)
            {
                case AimPriority.Module:
                    if (_snapshot.TryGetModulePoint(from, out TurretAimTarget modulePoint))
                        return modulePoint;
                    if (_snapshot.TryGetWheelPoint(from, out TurretAimTarget wheelFromModule))
                        return wheelFromModule;
                    return _snapshot.GetBodyPoint(from);

                case AimPriority.Wheel:
                    if (_snapshot.TryGetWheelPoint(from, out TurretAimTarget wheelPoint))
                        return wheelPoint;
                    return _snapshot.GetBodyPoint(from);

                default:
                    return _snapshot.GetBodyPoint(from);
            }
        }
    }
}
