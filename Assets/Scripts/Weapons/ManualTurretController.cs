using UnityEngine;

namespace Weapons
{
    /// <summary>
    /// Controller mekanis turret. Tahap 2: hanya mengurus yaw/pitch, limitasi sudut,
    /// dan blind-spot fold. Titik bidik datang dari ITurretAimProvider (Player atau AI).
    /// Semua field lama tetap dipertahankan untuk kompatibilitas prefab/scene.
    /// </summary>
    public class ManualTurretController : MonoBehaviour
    {
        /// <summary>
        /// Player = bidik mengikuti crosshair kamera player (perilaku lama).
        /// AI     = bidik ke aiTarget tanpa menyentuh input/kamera player.
        /// </summary>
        public enum TurretControlMode
        {
            Player,
            AI
        }

        /// <summary>
        /// LEGACY. Dipakai hanya saat migrasi ke AITurretAimProvider.AimPriority.
        /// </summary>
        public enum AITargetPriority
        {
            Module,
            Wheel,
            Dumb
        }

        [Header("=== REFERENSI (BEBAS STRES SUMBU BLENDER) ===")]
        public Camera playerCamera;
        public Transform turretBase;
        public Transform gunBarrel;
        public Transform aimOrigin;

        [Header("=== SETTING AIMING ===")]
        public float aimingSpeed = 120f;
        public float maxAimDistance = 1000f;
        public LayerMask aimMask = ~0;

        [Header("=== DETEKSI OTOMATIS MOUNTING ===")]
        [Tooltip("Otomatis deteksi posisi pasang (atap vs samping) biar ga perlu bikin prefab berbeda")]
        public bool autoDetectSideMount = true;

        [Header("=== BATAS PITCH (ATAP / NATO STYLE) ===")]
        public float minPitch = -15f;
        public float maxPitch = 45f;

        [Header("=== BATAS PITCH (SAMPING / RUSSIAN STYLE) ===")]
        [Tooltip("Nilai negatif kecil (misal -3 atau 0) biar laras gak nyodok masuk ke bodi samping mobil")]
        public float minPitchSide = -3f;
        [Tooltip("Nilai positif (misal 45) biar laras bebas membidik ke arah luar")]
        public float maxPitchSide = 45f;

        [Header("=== BATAS YAW (OPSIONAL, DEFAULT FULL 360) ===")]
        [Tooltip("Centang kalau turret ini TIDAK boleh full 360. Default mati = yaw bebas penuh.")]
        public bool useYawLimit = false;
        [Tooltip("Yaw minimum relatif ke arah default pasang di garasi (negatif = ke kiri mount)")]
        public float minYaw = -30f;
        [Tooltip("Yaw maximum relatif ke arah default pasang di garasi (positif = ke kanan mount)")]
        public float maxYaw = 30f;

        [Header("=== FITUR ANTI-GEMETERAN (BLIND SPOT FOLD) ===")]
        [Tooltip("Jika target masuk ke bodi mobil/blind spot, senjata samping bakal melipat halus ke posisi lurus")]
        public bool foldInBlindSpot = true;

        [Header("=== INPUT SETTINGS (LEGACY → PlayerCrosshairAimProvider) ===")]
        public bool usePlayerInput = true;
        public KeyCode freeLookKey = KeyCode.C;

        [Header("=== MODE: PLAYER / AI ===")]
        [Tooltip("Player = bidik pakai crosshair kamera. AI = bidik lewat AITurretAimProvider.")]
        public TurretControlMode controlMode = TurretControlMode.Player;

        [Header("=== AI FIELD (LEGACY → AITurretAimProvider) ===")]
        public Transform aiTarget;
        [Min(0f)] public float aiActivationDistance = 150f;
        public bool aiReturnToNeutral = false;
        public AITargetPriority aiTargetPriority = AITargetPriority.Module;
        [Min(0f)] public float aiTargetRefreshInterval = 0.3f;

        [Header("=== PROVIDERS (Tahap 2) ===")]
        [Tooltip("Diisi otomatis kalau kosong. Jangan dihapus manual.")]
        public PlayerCrosshairAimProvider playerAimProvider;
        public AITurretAimProvider aiAimProvider;

        private Vector3 _currentTargetPoint;
        private Quaternion _aiNeutralBaseRot;
        private Quaternion _aiNeutralBarrelRot;

        // True kalau usePlayerInput dimatikan otomatis oleh mode AI (bukan oleh user).
        private bool _inputAutoDisabled;

        private bool _isFreeLooking;
        private float _activeMinPitch;
        private float _activeMaxPitch;
        private bool _isSideMounted;
        private Transform _vehicleTransform;
        private Vector3 _localMountForward;

        public static readonly System.Collections.Generic.List<ManualTurretController> ActiveTurrets
            = new System.Collections.Generic.List<ManualTurretController>();

        /// <summary>Titik bidik hasil provider (read-only). Dipakai gate sudut EnemyWeaponFiring.</summary>
        public Vector3 CurrentAimPoint => _currentTargetPoint;
        public bool HasValidAim => Application.isPlaying && _currentTargetPoint != Vector3.zero;

        private void OnEnable()
        {
            if (!ActiveTurrets.Contains(this))
                ActiveTurrets.Add(this);
        }

        private void OnDisable()
        {
            ActiveTurrets.Remove(this);
        }

        private void OnValidate()
        {
            SyncInputMode();
        }

        private void Awake()
        {
            EnsureProviders();
            SyncInputMode();
        }

        /// <summary>
        /// Pastikan provider ada. Kalau belum termigrasi, dibuat saat runtime dan
        /// nilai disalin dari field lama supaya tidak ada setting yang hilang.
        /// </summary>
        private void EnsureProviders()
        {
            if (playerAimProvider == null)
                playerAimProvider = GetComponent<PlayerCrosshairAimProvider>();
            if (aiAimProvider == null)
                aiAimProvider = GetComponent<AITurretAimProvider>();

            if (playerAimProvider == null)
            {
                playerAimProvider = gameObject.AddComponent<PlayerCrosshairAimProvider>();
                playerAimProvider.playerCamera = playerCamera;
                playerAimProvider.aimMask = aimMask;
                playerAimProvider.maxAimDistance = maxAimDistance;
                playerAimProvider.freeLookKey = freeLookKey;
                playerAimProvider.isActive = controlMode == TurretControlMode.Player && usePlayerInput;
            }

            if (aiAimProvider == null)
            {
                aiAimProvider = gameObject.AddComponent<AITurretAimProvider>();
                aiAimProvider.aiTarget = aiTarget;
                aiAimProvider.priority = MapLegacyPriority(aiTargetPriority);
                aiAimProvider.activationDistance = aiActivationDistance;
                aiAimProvider.refreshInterval = Mathf.Max(0.05f, aiTargetRefreshInterval);
                aiAimProvider.isActive = controlMode == TurretControlMode.AI;
            }
        }

        private static AITurretAimProvider.AimPriority MapLegacyPriority(AITargetPriority p)
        {
            switch (p)
            {
                case AITargetPriority.Module: return AITurretAimProvider.AimPriority.Module;
                case AITargetPriority.Wheel: return AITurretAimProvider.AimPriority.Wheel;
                default: return AITurretAimProvider.AimPriority.Dumb;
            }
        }

        /// <summary>
        /// Sinkronkan controlMode, usePlayerInput, dan provider aktif.
        /// - AI     → usePlayerInput false, AI provider aktif, player provider mati.
        /// - Player → usePlayerInput dikembalikan true HANYA kalau yang mematikan
        ///            adalah mode AI (_inputAutoDisabled). Setting manual user tetap dihormati.
        /// Dipanggil dari OnValidate, Start, Update, LateUpdate, dan SetControlMode supaya
        /// WeaponAimIndicatorManager (execution order 1000) melihat nilai yang sudah benar.
        /// </summary>
        private void SyncInputMode()
        {
            bool isAI = controlMode == TurretControlMode.AI;

            if (isAI)
            {
                if (usePlayerInput)
                {
                    usePlayerInput = false;
                    _inputAutoDisabled = true;
                }
            }
            else if (_inputAutoDisabled)
            {
                usePlayerInput = true;
                _inputAutoDisabled = false;
            }

            if (playerAimProvider != null)
                playerAimProvider.isActive = !isAI && usePlayerInput;
            if (aiAimProvider != null)
                aiAimProvider.isActive = isAI;
        }

        /// <summary>
        /// Cara aman mengganti mode saat runtime. Perilaku usePlayerInput:
        /// AI → false; kembali ke Player → true hanya jika sebelumnya dimatikan otomatis.
        /// </summary>
        public void SetControlMode(TurretControlMode mode)
        {
            controlMode = mode;
            SyncInputMode();
        }

        void Start()
        {
            SyncInputMode();

            if (controlMode == TurretControlMode.Player && playerCamera == null)
                playerCamera = Camera.main;
            if (playerAimProvider != null && playerCamera == null)
                playerCamera = playerAimProvider.playerCamera;

            if (aimOrigin == null) Debug.LogError("Tolong assign objek 'muz' ke aimOrigin!");

            _aiNeutralBaseRot = turretBase != null ? turretBase.localRotation : Quaternion.identity;
            _aiNeutralBarrelRot = gunBarrel != null ? gunBarrel.localRotation : Quaternion.identity;

            _activeMinPitch = minPitch;
            _activeMaxPitch = maxPitch;

            Rigidbody vehicleRB = GetComponentInParent<Rigidbody>();
            _vehicleTransform = (vehicleRB != null) ? vehicleRB.transform : transform.root;

            Vector3 upAxis = -transform.forward;

            if (aimOrigin != null)
            {
                Vector3 initialAimFlat = Vector3.ProjectOnPlane(aimOrigin.forward, upAxis).normalized;
                if (initialAimFlat.sqrMagnitude > 0.001f)
                    _localMountForward = _vehicleTransform.InverseTransformDirection(initialAimFlat);
                else
                    _localMountForward = _vehicleTransform.InverseTransformDirection(transform.up);
            }

            if (autoDetectSideMount)
            {
                Vector3 localTurretUp = _vehicleTransform.InverseTransformDirection(-transform.forward);
                if (Mathf.Abs(localTurretUp.y) < 0.5f)
                {
                    _isSideMounted = true;
                    _activeMinPitch = minPitchSide;
                    _activeMaxPitch = maxPitchSide;
                }
                else
                {
                    _isSideMounted = false;
                    _activeMinPitch = minPitch;
                    _activeMaxPitch = maxPitch;
                }
            }
        }

        void Update()
        {
            SyncInputMode();

            if (controlMode != TurretControlMode.Player)
            {
                _isFreeLooking = false;
                return;
            }

            // Free look: kamera boleh muter, tapi laras turret harus DIAM.
            // Dibaca tiap frame supaya lepas tombol langsung balik bidik.
            _isFreeLooking = usePlayerInput && Input.GetKey(freeLookKey);
        }

        void LateUpdate()
        {
            SyncInputMode();

            if (turretBase == null || gunBarrel == null || aimOrigin == null) return;

            // Sedang free look (C ditahan): jangan update target / putar turret
            // sama sekali, biar kamera bebas tanpa laras ikut crosshair.
            if (controlMode == TurretControlMode.Player && _isFreeLooking) return;

            ITurretAimProvider provider = controlMode == TurretControlMode.AI
                ? (ITurretAimProvider)aiAimProvider
                : playerAimProvider;

            TurretAimTarget aim = (provider != null && provider.IsActive)
                ? provider.GetAimTarget()
                : TurretAimTarget.Invalid;

            if (!aim.isValid)
            {
                if (controlMode == TurretControlMode.AI && aiReturnToNeutral)
                {
                    turretBase.localRotation = Quaternion.RotateTowards(
                        turretBase.localRotation, _aiNeutralBaseRot, aimingSpeed * Time.deltaTime);
                    gunBarrel.localRotation = Quaternion.RotateTowards(
                        gunBarrel.localRotation, _aiNeutralBarrelRot, aimingSpeed * Time.deltaTime);
                }
                return;
            }

            _currentTargetPoint = aim.point;

            float desiredPitch = CalculateOriginalDesiredPitch(_currentTargetPoint);
            bool targetInBlindSpot = _isSideMounted && (desiredPitch < _activeMinPitch);

            if (foldInBlindSpot && targetInBlindSpot)
            {
                turretBase.localRotation = Quaternion.RotateTowards(
                    turretBase.localRotation, _aiNeutralBaseRot, aimingSpeed * Time.deltaTime);
                gunBarrel.localRotation = Quaternion.RotateTowards(
                    gunBarrel.localRotation, _aiNeutralBarrelRot, aimingSpeed * Time.deltaTime);
                return;
            }

            AimTurretYaw(_currentTargetPoint);
            AimBarrelPitch(_currentTargetPoint);
        }

        private float CalculateOriginalDesiredPitch(Vector3 targetPoint)
        {
            Vector3 upAxis = -transform.forward;
            Vector3 currentMuzFlat = Vector3.ProjectOnPlane(aimOrigin.forward, upAxis).normalized;
            if (currentMuzFlat.sqrMagnitude < 0.001f) return 0f;

            Vector3 pitchHingeAxis = Vector3.Cross(upAxis, currentMuzFlat).normalized;

            Vector3 dirToTarget = targetPoint - aimOrigin.position;
            Vector3 currentAimFlat = Vector3.ProjectOnPlane(aimOrigin.forward, pitchHingeAxis).normalized;
            Vector3 targetAimFlat = Vector3.ProjectOnPlane(dirToTarget, pitchHingeAxis).normalized;

            if (currentAimFlat.sqrMagnitude > 0.001f && targetAimFlat.sqrMagnitude > 0.001f)
            {
                float pitchError = Vector3.SignedAngle(currentAimFlat, targetAimFlat, pitchHingeAxis);
                float currentPitch = Vector3.SignedAngle(currentMuzFlat, currentAimFlat, pitchHingeAxis);
                return currentPitch + pitchError;
            }
            return 0f;
        }

        private void AimTurretYaw(Vector3 targetPoint)
        {
            Vector3 upAxis = -transform.forward;

            Vector3 currentMuzFlat = Vector3.ProjectOnPlane(aimOrigin.forward, upAxis).normalized;
            Vector3 dirToTarget = targetPoint - turretBase.position;
            Vector3 targetFlat = Vector3.ProjectOnPlane(dirToTarget, upAxis).normalized;

            if (currentMuzFlat.sqrMagnitude > 0.001f && targetFlat.sqrMagnitude > 0.001f)
            {
                float yawError = Vector3.SignedAngle(currentMuzFlat, targetFlat, upAxis);

                if (useYawLimit)
                    yawError = ClampYawError(targetFlat, currentMuzFlat, upAxis);

                // Quaternion.RotateTowards selalu memotong <= 180°, jadi tidak dipakai
                // untuk yaw: delta -230° harus benar-benar diputar -230°, bukan +130°.
                float maxStep = Mathf.Max(0f, aimingSpeed) * Time.deltaTime;
                float step = Mathf.Clamp(yawError, -maxStep, maxStep);
                turretBase.rotation = Quaternion.AngleAxis(step, upAxis) * turretBase.rotation;
            }
        }

        /// <summary>
        /// Koreksi yaw relatif terhadap arah pasang default. Bisa melebihi 180° untuk
        /// menandai rute legal lewat depan; AimTurretYaw yang memotong per frame.
        /// </summary>
        private float ClampYawError(Vector3 targetFlat, Vector3 currentMuzFlat, Vector3 upAxis)
        {
            float shortest = Vector3.SignedAngle(currentMuzFlat, targetFlat, upAxis);
            if (_vehicleTransform == null) return shortest;

            Vector3 worldMountFwd = _vehicleTransform.TransformDirection(_localMountForward);
            Vector3 mountFlatFwd = Vector3.ProjectOnPlane(worldMountFwd, upAxis).normalized;
            if (mountFlatFwd.sqrMagnitude < 0.001f) return shortest;

            float min = Mathf.Min(minYaw, maxYaw);
            float max = Mathf.Max(minYaw, maxYaw);
            const float eps = 0.001f;

            float targetYaw = Vector3.SignedAngle(mountFlatFwd, targetFlat, upAxis);
            float currentYaw = Vector3.SignedAngle(mountFlatFwd, currentMuzFlat, upAxis);

            if (currentYaw < min - eps || currentYaw > max + eps)
                return Mathf.Clamp(currentYaw, min, max) - currentYaw;

            float bestDelta = 0f;
            bool found = false;

            for (int k = -1; k <= 1; k++)
            {
                float t = targetYaw + 360f * k;
                if (t < min - eps || t > max + eps) continue;

                float d = t - currentYaw;
                if (!found || Mathf.Abs(d) < Mathf.Abs(bestDelta))
                {
                    bestDelta = d;
                    found = true;
                }
            }
            if (found) return bestDelta;

            float boundary = Mathf.Abs(Mathf.DeltaAngle(targetYaw, min)) <=
                             Mathf.Abs(Mathf.DeltaAngle(targetYaw, max)) ? min : max;

            for (int k = -1; k <= 1; k++)
            {
                float b = boundary + 360f * k;
                if (b < min - eps || b > max + eps) continue;

                float d = b - currentYaw;
                if (!found || Mathf.Abs(d) < Mathf.Abs(bestDelta))
                {
                    bestDelta = d;
                    found = true;
                }
            }
            if (found) return bestDelta;

            return Mathf.Clamp(currentYaw, min, max) - currentYaw;
        }

        private void AimBarrelPitch(Vector3 targetPoint)
        {
            Vector3 upAxis = -transform.forward;

            Vector3 currentMuzFlat = Vector3.ProjectOnPlane(aimOrigin.forward, upAxis).normalized;
            if (currentMuzFlat.sqrMagnitude < 0.001f) return;

            Vector3 pitchHingeAxis = Vector3.Cross(upAxis, currentMuzFlat).normalized;

            Vector3 dirToTarget = targetPoint - aimOrigin.position;
            Vector3 currentAimFlat = Vector3.ProjectOnPlane(aimOrigin.forward, pitchHingeAxis).normalized;
            Vector3 targetAimFlat = Vector3.ProjectOnPlane(dirToTarget, pitchHingeAxis).normalized;

            if (currentAimFlat.sqrMagnitude > 0.001f && targetAimFlat.sqrMagnitude > 0.001f)
            {
                float pitchError = Vector3.SignedAngle(currentAimFlat, targetAimFlat, pitchHingeAxis);
                float currentPitch = Vector3.SignedAngle(currentMuzFlat, currentAimFlat, pitchHingeAxis);
                float desiredPitch = currentPitch + pitchError;

                float clampedPitch = Mathf.Clamp(desiredPitch, _activeMinPitch, _activeMaxPitch);
                float allowedError = clampedPitch - currentPitch;

                Quaternion targetPitchRot = Quaternion.AngleAxis(allowedError, pitchHingeAxis) * gunBarrel.rotation;
                gunBarrel.rotation = Quaternion.RotateTowards(gunBarrel.rotation, targetPitchRot, aimingSpeed * Time.deltaTime);
            }
        }

        /// <summary>
        /// Kompatibilitas dengan WeaponAimIndicatorManager. Proyeksi sekarang
        /// dilakukan TurretAimScreenProjector dari moncong laras (bukan crosshair).
        /// </summary>
        public bool TryGetMuzzleAimScreenPoint(out Vector3 screenPoint)
        {
            bool hit;
            Camera cam = playerCamera != null
                ? playerCamera
                : (playerAimProvider != null ? playerAimProvider.playerCamera : null);
            LayerMask mask = playerAimProvider != null ? playerAimProvider.aimMask : aimMask;
            float dist = playerAimProvider != null ? playerAimProvider.maxAimDistance : maxAimDistance;

            return TurretAimScreenProjector.TryProject(
                cam, aimOrigin, mask, dist, transform.root, out screenPoint, out hit);
        }

        void OnDrawGizmos()
        {
            if (aimOrigin == null) return;

            Vector3 targetPt = _currentTargetPoint;
            bool valid = Application.isPlaying && _currentTargetPoint != Vector3.zero;

            Gizmos.color = valid ? Color.green : Color.yellow;
            Gizmos.DrawWireSphere(targetPt, Application.isPlaying ? 0.25f : 0.4f);

            Gizmos.color = Color.blue;
            float dist = Mathf.Max(1f, Vector3.Distance(aimOrigin.position, targetPt));
            Gizmos.DrawWireSphere(aimOrigin.position + aimOrigin.forward * dist, 0.2f);
        }
    }
}
