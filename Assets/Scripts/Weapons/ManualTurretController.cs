using UnityEngine;

namespace Weapons
{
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
        /// Bagian mana dari kendaraan target yang dibidik saat mode AI.
        /// Module = cari modul terdekat masih hidup, Wheel = roda, Dumb = tengah mesh bodi.
        /// Kalau kategori pilihan tidak tersedia, otomatis turun ke kategori berikutnya.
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
        public float minPitch = -15f; // Depresi tangguh ala tank barat
        public float maxPitch = 45f;

        [Header("=== BATAS PITCH (SAMPING / RUSSIAN STYLE) ===")]
        [Tooltip("Nilai negatif kecil (misal -3 atau 0) biar laras gak nyodok masuk ke bodi samping mobil")]
        public float minPitchSide = -3f; 
        [Tooltip("Nilai positif (misal 45) biar laras bebas membidik ke arah luar")]
        public float maxPitchSide = 45f;

        [Header("=== BATAS YAW (OPSIONAL, DEFAULT FULL 360) ===")]
        [Tooltip("Centang kalau turret ini TIDAK boleh full 360. Default mati = yaw bebas penuh.")]
        public bool useYawLimit = false;
        [Tooltip("Yaw minimum relatif ke arah default pasang di garasi (negatif = ke kiri mount), rentang -180 s/d 180")]
        public float minYaw = -30f;
        [Tooltip("Yaw maximum relatif ke arah default pasang di garasi (positif = ke kanan mount), rentang -180 s/d 180")]
        public float maxYaw = 30f;

        [Header("=== FITUR ANTI-GEMETERAN (BLIND SPOT FOLD) ===")]
        [Tooltip("Jika target masuk ke bodi mobil/blind spot, senjata samping bakal melipat halus ke posisi lurus")]
        public bool foldInBlindSpot = true;

        [Header("=== INPUT SETTINGS ===")]
        public bool usePlayerInput = true;
        public KeyCode freeLookKey = KeyCode.C;

        [Header("=== MODE: PLAYER / AI ===")]
        [Tooltip("Player = bidik pakai crosshair kamera. AI = bidik ke aiTarget tanpa input player.")]
        public TurretControlMode controlMode = TurretControlMode.Player;

        [Tooltip("Target yang dibidik saat mode AI. Diisi manual atau oleh EnemyAIBrain.")]
        public Transform aiTarget;

        [Tooltip("Turret baru bergerak saat jarak ke target lebih dekat dari nilai ini (meter).")]
        [Min(0f)] public float aiActivationDistance = 150f;

        [Tooltip("Saat target di luar jarak, turret kembali ke rotasi netral alih-alih diam di posisi terakhir.")]
        public bool aiReturnToNeutral = false;

        [Header("=== AI TARGET PRIORITY ===")]
        [Tooltip("Modul = bidik modul terdekat, Roda = mobility kill, Dumb = tengah-tengah mesh mobil.")]
        public AITargetPriority aiTargetPriority = AITargetPriority.Module;

        [Tooltip("Seberapa sering bagian target di-scan ulang (detik). 0 = tiap frame.")]
        [Min(0f)] public float aiTargetRefreshInterval = 0.3f;

        private Vector3 _currentTargetPoint;
        private Quaternion _aiNeutralBaseRot;
        private Quaternion _aiNeutralBarrelRot;

        // True kalau usePlayerInput dimatikan otomatis oleh mode AI (bukan oleh user).
        private bool _inputAutoDisabled;

        // Cache titik bidik AI supaya tidak GetComponentsInChildren tiap frame.
        private Vector3 _aiAimPoint;
        private float _aiNextAimRefresh;
        private Transform _aiCachedTarget;
        private bool _isFreeLooking = false;

        private float _activeMinPitch;
        private float _activeMaxPitch;
        private bool _isSideMounted = false;
        private Transform _vehicleTransform;

        // Kuncian arah pasang dari garasi biar gak gila kiblat ke moncong mobil
        private Vector3 _localMountForward;

        private static readonly RaycastHit[] _turretRaycastBuffer = new RaycastHit[32];

        // Semua turret aktif mendaftar ke sini. WeaponAimIndicatorManager yang
        // menggambar indikator global untuk semuanya sekaligus.
        public static readonly System.Collections.Generic.List<ManualTurretController> ActiveTurrets
            = new System.Collections.Generic.List<ManualTurretController>();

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

        /// <summary>
        /// Sinkronkan usePlayerInput dengan controlMode.
        /// - Mode AI  → paksa usePlayerInput = false (aim ring tidak muncul di layar player).
        /// - Mode Player → pulihkan true HANYA kalau yang mematikan adalah mode AI
        ///   (_inputAutoDisabled). Kalau user sengaja set false di Inspector, tetap dihormati.
        ///
        /// Dipanggil dari OnValidate, Start, Update, LateUpdate, dan SetControlMode supaya
        /// perubahan mode saat runtime langsung terlihat oleh WeaponAimIndicatorManager
        /// (manager jalan di execution order 1000, setelah LateUpdate turret).
        /// </summary>
        private void SyncInputMode()
        {
            if (controlMode == TurretControlMode.AI)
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
        }

        /// <summary>
        /// Cara aman mengganti mode saat runtime. Memanggil ini juga menyinkronkan
        /// usePlayerInput sesuai aturan di SyncInputMode (lihat dokumentasi tersebut).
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

            if (aimOrigin == null) Debug.LogError("Tolong assign objek 'muz' ke aimOrigin!");

            // Simpan rotasi netral asli (bukan selalu identity) untuk aiReturnToNeutral.
            _aiNeutralBaseRot = turretBase != null ? turretBase.localRotation : Quaternion.identity;
            _aiNeutralBarrelRot = gunBarrel != null ? gunBarrel.localRotation : Quaternion.identity;

            // Default pake batas atap/datar
            _activeMinPitch = minPitch;
            _activeMaxPitch = maxPitch;

            // Cari Rigidbody di parent (pasti bodi utama mobil/tank)
            Rigidbody vehicleRB = GetComponentInParent<Rigidbody>();
            _vehicleTransform = (vehicleRB != null) ? vehicleRB.transform : transform.root;

            Vector3 upAxis = -transform.forward;

            // CATAT ARAH PASANG DARI GARASI
            // Kita rekam arah laras awal yang udah diproyeksikan ke upAxis, lalu simpen dalam koordinat lokal mobil
            if (aimOrigin != null)
            {
                Vector3 initialAimFlat = Vector3.ProjectOnPlane(aimOrigin.forward, upAxis).normalized;
                if (initialAimFlat.sqrMagnitude > 0.001f)
                {
                    _localMountForward = _vehicleTransform.InverseTransformDirection(initialAimFlat);
                }
                else
                {
                    _localMountForward = _vehicleTransform.InverseTransformDirection(transform.up);
                }
            }

            if (autoDetectSideMount)
            {
                Vector3 localTurretUp = _vehicleTransform.InverseTransformDirection(-transform.forward);

                if (Mathf.Abs(localTurretUp.y) < 0.5f)
                {
                    _isSideMounted = true;
                    _activeMinPitch = minPitchSide;
                    _activeMaxPitch = maxPitchSide;
                    #if UNITY_EDITOR
                    Debug.Log($"{gameObject.name} terdeteksi di SAMPING mobil. Limit samping: {_activeMinPitch} s/d {_activeMaxPitch}");
                    #endif
                }
                else
                {
                    _isSideMounted = false;
                    _activeMinPitch = minPitch;
                    _activeMaxPitch = maxPitch;
                    #if UNITY_EDITOR
                    Debug.Log($"{gameObject.name} terdeteksi di ATAP mobil. Limit atap: {_activeMinPitch} s/d {_activeMaxPitch}");
                    #endif
                }
            }
        }

        void Update() 
        {
            SyncInputMode();

            if (controlMode != TurretControlMode.Player) return;

            if (usePlayerInput && playerCamera != null)
            {
                _isFreeLooking = Input.GetKey(freeLookKey);
            }
        }

        void LateUpdate()
        {
            SyncInputMode();

            if (turretBase == null || gunBarrel == null || aimOrigin == null) return;

            if (controlMode == TurretControlMode.AI)
            {
                UpdateAIAim();
                return;
            }

            // Turret non-player tetap bisa dibidik oleh AI/script lain.
            if (!usePlayerInput) return;

            if (playerCamera != null && !_isFreeLooking)
            {
                _currentTargetPoint = GetCrosshairTarget();
            }

            if (!_isFreeLooking)
            {
                float desiredPitch = CalculateOriginalDesiredPitch(_currentTargetPoint);

                bool targetInBlindSpot = _isSideMounted && (desiredPitch < _activeMinPitch);

                if (foldInBlindSpot && targetInBlindSpot)
                {
                    turretBase.localRotation = Quaternion.RotateTowards(turretBase.localRotation, _aiNeutralBaseRot, aimingSpeed * Time.deltaTime);
                    gunBarrel.localRotation = Quaternion.RotateTowards(gunBarrel.localRotation, _aiNeutralBarrelRot, aimingSpeed * Time.deltaTime);
                }
                else
                {
                    AimTurretYaw(_currentTargetPoint);
                    AimBarrelPitch(_currentTargetPoint);
                }
            }
        }

        /// <summary>
        /// Mode AI: bidik ke aiTarget, tapi hanya saat target masuk aiActivationDistance.
        /// Tidak ada input keyboard/kamera di jalur ini. Menembak sengaja tidak dipanggil
        /// di sini — tetap lewat controller senjata musuh.
        /// </summary>
        private void UpdateAIAim()
        {
            if (aiTarget == null) return;

            float dist = Vector3.Distance(turretBase.position, aiTarget.position);
            if (dist > aiActivationDistance)
            {
                if (aiReturnToNeutral)
                {
                    turretBase.localRotation = Quaternion.RotateTowards(
                        turretBase.localRotation, _aiNeutralBaseRot, aimingSpeed * Time.deltaTime);
                    gunBarrel.localRotation = Quaternion.RotateTowards(
                        gunBarrel.localRotation, _aiNeutralBarrelRot, aimingSpeed * Time.deltaTime);
                }
                return;
            }

            _currentTargetPoint = ResolveAIAimPoint();

            // Sama persis dengan jalur Player: turret samping yang targetnya masuk
            // blind spot dilipat ke rotasi netral, bukan dipaksa mengarah.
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

        /// <summary>Ambil titik bidik sesuai prioritas, dengan cache 0.3 detik default.</summary>
        private Vector3 ResolveAIAimPoint()
        {
            if (aiTarget == null) return Vector3.zero;

            if (_aiCachedTarget != aiTarget || Time.time >= _aiNextAimRefresh)
            {
                _aiAimPoint = ComputeAIAimPoint(aiTarget);
                _aiCachedTarget = aiTarget;
                _aiNextAimRefresh = Time.time + Mathf.Max(0f, aiTargetRefreshInterval);
            }
            return _aiAimPoint;
        }

        private Vector3 ComputeAIAimPoint(Transform target)
        {
            switch (aiTargetPriority)
            {
                case AITargetPriority.Module:
                    if (TryModuleAimPoint(target, out Vector3 modulePoint)) return modulePoint;
                    if (TryWheelAimPoint(target, out Vector3 wheelFromModule)) return wheelFromModule;
                    return DumbAimPoint(target);

                case AITargetPriority.Wheel:
                    if (TryWheelAimPoint(target, out Vector3 wheelPoint)) return wheelPoint;
                    return DumbAimPoint(target);

                default:
                    return DumbAimPoint(target);
            }
        }

        /// <summary>Modul terdekat yang masih hidup (collider trigger di moduleColliderMap).</summary>
        private bool TryModuleAimPoint(Transform target, out Vector3 point)
        {
            point = Vector3.zero;

            VehicleGridSystem grid = target.GetComponentInChildren<VehicleGridSystem>(true);
            if (grid == null) return false;

            float bestSq = float.MaxValue;
            bool found = false;

            foreach (var pair in grid.moduleColliderMap)
            {
                Collider col = pair.Key;
                PlacedModule pm = pair.Value;
                if (col == null || !col.enabled || !col.gameObject.activeInHierarchy) continue;
                if (pm == null || pm.moduleTemplate == null) continue;

                VehicleModuleComponent modComp = pm.spawnedPrefab != null
                    ? pm.spawnedPrefab.GetComponent<VehicleModuleComponent>() : null;
                float hp = modComp != null ? modComp.currentHealth : pm.currentHealth;
                if (hp <= 0f) continue;

                float sq = (col.bounds.center - turretBase.position).sqrMagnitude;
                if (sq < bestSq) { bestSq = sq; point = col.bounds.center; found = true; }
            }

            if (found) return true;

            // Fallback: map masih kosong (prefab baked belum sempat Start) tapi list terisi.
            if (grid.installedModules != null)
            {
                foreach (var pm in grid.installedModules)
                {
                    if (pm == null || pm.moduleTemplate == null || pm.spawnedPrefab == null) continue;
                    VehicleModuleComponent modComp = pm.spawnedPrefab.GetComponent<VehicleModuleComponent>();
                    float hp = modComp != null ? modComp.currentHealth : pm.currentHealth;
                    if (hp <= 0f) continue;

                    Collider[] cols = pm.spawnedPrefab.GetComponentsInChildren<Collider>(true);
                    for (int i = 0; i < cols.Length; i++)
                    {
                        Collider col = cols[i];
                        if (col == null || !col.enabled) continue;
                        float sq = (col.bounds.center - turretBase.position).sqrMagnitude;
                        if (sq < bestSq) { bestSq = sq; point = col.bounds.center; found = true; }
                    }
                }
            }
            return found;
        }

        /// <summary>Roda terdekat yang belum hancur (mobility kill).</summary>
        private bool TryWheelAimPoint(Transform target, out Vector3 point)
        {
            point = Vector3.zero;
            WheelHealth[] wheels = target.GetComponentsInChildren<WheelHealth>(true);

            float bestSq = float.MaxValue;
            bool found = false;
            for (int i = 0; i < wheels.Length; i++)
            {
                WheelHealth w = wheels[i];
                if (w == null || w.isDestroyed) continue;

                Vector3 p = (w.wheelCollider != null && w.wheelCollider.enabled)
                    ? w.wheelCollider.bounds.center
                    : w.transform.position;

                float sq = (p - turretBase.position).sqrMagnitude;
                if (sq < bestSq) { bestSq = sq; point = p; found = true; }
            }
            return found;
        }

        /// <summary>Titik tengah mesh bodi. Renderer yang disembunyikan tidak ikut dihitung.</summary>
        private Vector3 DumbAimPoint(Transform target)
        {
            Renderer[] renderers = target.GetComponentsInChildren<Renderer>(true);
            Bounds b = new Bounds(target.position, Vector3.zero);
            bool any = false;

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || !r.enabled) continue;
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }
            if (any) return b.center;

            // Fallback kalau target tidak punya renderer aktif.
            Collider[] cols = target.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                Collider c = cols[i];
                if (c == null || !c.enabled || c.isTrigger) continue;
                if (!any) { b = c.bounds; any = true; }
                else b.Encapsulate(c.bounds);
            }
            return any ? b.center : target.position;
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

        private Vector3 GetCrosshairTarget()
        {
            Ray ray = playerCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));

            // Trigger modul (collider grid) tidak boleh mengisi buffer 32 sampai penuh
            // sebelum filter isTrigger di bawah sempat jalan.
            int hitCount = Physics.RaycastNonAlloc(
                ray, _turretRaycastBuffer, maxAimDistance, aimMask, QueryTriggerInteraction.Ignore);

            float closestDistance = float.MaxValue;
            Vector3 targetPoint = ray.GetPoint(maxAimDistance);

            for (int i = 0; i < hitCount; i++)
            {
                var hit = _turretRaycastBuffer[i];
                if (hit.transform.root == transform.root) continue;
                if (hit.collider != null && hit.collider.isTrigger) continue;

                if (hit.distance < closestDistance)
                {
                    closestDistance = hit.distance;
                    targetPoint = hit.point;
                }
            }
            return targetPoint;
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
                {
                    // Hasil bisa melebihi 180° bila rute legal harus lewat depan.
                    yawError = ClampYawError(targetFlat, currentMuzFlat, upAxis);
                }

                // PENTING: Quaternion.RotateTowards selalu memotong <= 180°, sehingga
                // delta -230° akan dibaca sebagai +130° dan menembus zona terlarang.
                // Maka langkah di-clamp sebagai SCALAR dulu, baru dikonversi ke quaternion.
                float maxStep = Mathf.Max(0f, aimingSpeed) * Time.deltaTime;
                float step = Mathf.Clamp(yawError, -maxStep, maxStep);
                turretBase.rotation = Quaternion.AngleAxis(step, upAxis) * turretBase.rotation;
            }
        }

        /// <summary>
        /// Hitung koreksi yaw relatif terhadap ARAH PASANG DEFAULT DI GARASI
        /// (_localMountForward), bukan dari yawError shortest-path yang bisa menjebak
        /// turret di batas saat target ada di seberang blind spot.
        ///
        /// Hasil bisa melebihi 180° — itu disengaja untuk menandai rute legal lewat
        /// depan. AimTurretYaw yang memotong besarnya per frame (scalar clamp).
        /// </summary>
        private float ClampYawError(Vector3 targetFlat, Vector3 currentMuzFlat, Vector3 upAxis)
        {
            float shortest = Vector3.SignedAngle(currentMuzFlat, targetFlat, upAxis);
            if (_vehicleTransform == null) return shortest;

            // Balikin arah mount lokal ke world space saat kendaraan jalan/manuver
            Vector3 worldMountFwd = _vehicleTransform.TransformDirection(_localMountForward);
            Vector3 mountFlatFwd = Vector3.ProjectOnPlane(worldMountFwd, upAxis).normalized;

            if (mountFlatFwd.sqrMagnitude < 0.001f) return shortest;

            float min = Mathf.Min(minYaw, maxYaw);
            float max = Mathf.Max(minYaw, maxYaw);
            const float eps = 0.001f;

            float targetYaw = Vector3.SignedAngle(mountFlatFwd, targetFlat, upAxis);
            float currentYaw = Vector3.SignedAngle(mountFlatFwd, currentMuzFlat, upAxis);

            // Kalau posisi sekarang sudah di luar arc (misal batas diubah runtime),
            // kembali ke batas terdekat dulu sebelum mempertimbangkan target.
            if (currentYaw < min - eps || currentYaw > max + eps)
                return Mathf.Clamp(currentYaw, min, max) - currentYaw;

            float bestDelta = 0f;
            bool found = false;

            // 1. Target bisa dicapai tepat? Coba representasi ±360° dan pilih
            //    rute dengan |delta| terkecil yang tetap berada di dalam arc.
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

            // 2. Target di luar arc → arahkan ke batas legal yang paling dekat target.
            //    Contoh: current +110°, target -150°, batas -120..120
            //    → boundary -120°, delta -230° (diputar perlahan lewat depan).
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
        /// Titik layar (piksel) yang dituju moncong senjata. Selalu mengembalikan
        /// true selama referensinya ada — termasuk saat titik bidik berada di
        /// belakang kamera. Dulu kasus itu yang bikin ring "hilang-hilangan".
        /// Yang menggambar ring adalah WeaponAimIndicatorManager (global).
        /// </summary>
        public bool TryGetMuzzleAimScreenPoint(out Vector3 screenPoint)
        {
            screenPoint = Vector3.zero;

            if (aimOrigin == null) return false;
            if (playerCamera == null) playerCamera = Camera.main;
            if (playerCamera == null) return false;

            Vector3 worldPoint = GetMuzzleAimPoint();
            Vector3 viewport = playerCamera.WorldToViewportPoint(worldPoint);

            // Di belakang kamera, proyeksi x/y kebalik arah. Mirror biar ring
            // tetap menunjuk sisi yang benar, bukan malah disembunyikan.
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

        /// <summary>
        /// Titik dunia yang dituju moncong: raycast dari aimOrigin searah forward.
        /// Kalau tidak kena apa-apa, pakai titik jauh di ujung maxAimDistance.
        /// </summary>
        private Vector3 GetMuzzleAimPoint()
        {
            Vector3 origin = aimOrigin.position;
            Vector3 direction = aimOrigin.forward;
            Vector3 point = origin + direction * maxAimDistance;

            int hitCount = Physics.RaycastNonAlloc(
                origin, direction, _turretRaycastBuffer,
                maxAimDistance, aimMask, QueryTriggerInteraction.Ignore);

            float closestDistance = float.MaxValue;
            for (int i = 0; i < hitCount; i++)
            {
                var hit = _turretRaycastBuffer[i];
                if (hit.collider == null || hit.collider.isTrigger) continue;
                if (hit.transform.root == transform.root) continue;

                if (hit.distance < closestDistance)
                {
                    closestDistance = hit.distance;
                    point = hit.point;
                }
            }

            return point;
        }

        void OnDrawGizmos()
        {
            if (aimOrigin == null) return;

            Vector3 targetPt = _currentTargetPoint;
            bool hasTarget = false;
            bool hitValid = false;

            if (usePlayerInput && playerCamera != null)
            {
                Ray ray = playerCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
                targetPt = ray.GetPoint(maxAimDistance);
                hasTarget = true;

                int hitCount = Physics.RaycastNonAlloc(
                    ray, _turretRaycastBuffer, maxAimDistance, aimMask, QueryTriggerInteraction.Ignore);
                float closestDistance = float.MaxValue;

                for (int i = 0; i < hitCount; i++)
                {
                    var hit = _turretRaycastBuffer[i];
                    if (hit.transform.root == transform.root) continue;
                    if (hit.collider != null && hit.collider.isTrigger) continue;

                    if (hit.distance < closestDistance)
                    {
                        closestDistance = hit.distance;
                        targetPt = hit.point;
                        hitValid = true;
                    }
                }
            }
            else if (targetPt == Vector3.zero)
            {
                targetPt = aimOrigin.position + aimOrigin.forward * 20f;
            }

            // Gizmo editor: bulat saja, tanpa garis sambung.
            Gizmos.color = hasTarget ? (hitValid ? Color.green : Color.red) : Color.yellow;
            Gizmos.DrawWireSphere(targetPt, Application.isPlaying ? 0.25f : 0.4f);

            Gizmos.color = Color.blue;
            float dist = Mathf.Max(1f, Vector3.Distance(aimOrigin.position, targetPt));
            Gizmos.DrawWireSphere(aimOrigin.position + aimOrigin.forward * dist, 0.2f);
        }
    }
}