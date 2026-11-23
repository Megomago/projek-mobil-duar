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

        [Header("=== VELOCITY LEAD ===")]
        [Tooltip("Diisi dari weaponData.muzzleVelocity oleh EnemyWeaponFiring.")]
        [Min(1f)] public float projectileSpeed = 800f;
        [Tooltip("0 = tembak langsung, 1 = lead penuh. Laras fisik ikut mengarah ke depan target.")]
        [Range(0f, 1f)] public float leadFactor = 0.6f;

        public bool IsActive => isActive && aiTarget != null;

        /// <summary>
        /// Titik bidik SEBELUM velocity lead, sesuai priority aktif
        /// (Module / Wheel / Body). Dipakai EnemyWeaponFiring untuk LoS supaya
        /// mengecek modul/roda/bodi asli, bukan titik lead di udara.
        /// </summary>
        public Vector3 LastRawAimPoint { get; private set; }

        private Transform _cachedTarget;
        private float _nextRefresh;
        private TargetAimSnapshot _snapshot;
        private Rigidbody _targetRb;

        public TurretAimTarget GetAimTarget()
        {
            if (!IsActive) return TurretAimTarget.Invalid;

            Vector3 from = transform.position;
            float dist = Vector3.Distance(from, aiTarget.position);
            if (dist > activationDistance) return TurretAimTarget.Invalid;

            if (_cachedTarget != aiTarget || _snapshot == null || Time.time >= _nextRefresh)
            {
                _snapshot = TargetAimSnapshot.EnsureOn(aiTarget);
                _targetRb = aiTarget.GetComponentInParent<Rigidbody>();
                _cachedTarget = aiTarget;
                _nextRefresh = Time.time + Mathf.Max(0.05f, refreshInterval);
            }

            // Target belum punya snapshot (atau gagal di-attach): fallback aman
            // ke posisi target itu sendiri, bukan error / bukan diam.
            if (_snapshot == null)
            {
                LastRawAimPoint = aiTarget.position;
                return new TurretAimTarget(aiTarget.position, TurretAimKind.Body, dist);
            }

            TurretAimTarget aim;
            switch (priority)
            {
                case AimPriority.Module:
                    if (_snapshot.TryGetModulePoint(from, out TurretAimTarget modulePoint))
                        aim = modulePoint;
                    else if (_snapshot.TryGetWheelPoint(from, out TurretAimTarget wheelFromModule))
                        aim = wheelFromModule;
                    else
                        aim = _snapshot.GetBodyPoint(from);
                    break;

                case AimPriority.Wheel:
                    if (_snapshot.TryGetWheelPoint(from, out TurretAimTarget wheelPoint))
                        aim = wheelPoint;
                    else
                        aim = _snapshot.GetBodyPoint(from);
                    break;

                default:
                    aim = _snapshot.GetBodyPoint(from);
                    break;
            }

            // Simpan titik asli (Module/Wheel/Body) SEBELUM lead untuk keperluan LoS.
            LastRawAimPoint = aim.point;

            // Velocity lead HANYA untuk Module / Wheel. Mode Dumb sengaja bidik
            // chassis/bodi langsung — titik lead di depan mobil sering membuat
            // gate sudut menahan tembakan padahal laras sudah mengarah ke mobil.
            if (priority != AimPriority.Dumb
                && leadFactor > 0f && _targetRb != null && projectileSpeed > 0f)
            {
                float flightTime = Mathf.Clamp(dist / projectileSpeed, 0f, 1f);
                aim = new TurretAimTarget(
                    aim.point + _targetRb.velocity * (flightTime * leadFactor),
                    aim.kind,
                    aim.distance);
            }

            return aim;
        }
    }
}
