using UnityEngine;

/// <summary>
/// Pengemudi kendaraan musuh (Tahap 2/3).
/// Seluruh pergerakan disalurkan lewat VehicleController.SetAIInput — TIDAK membaca
/// Input.GetAxis / tombol player. Target diambil dari EnemyAIBrain di GameObject yang
/// sama / parent / child (patuh detectionRange). Fallback ke mobil/player aktif hanya
/// dipakai kalau tidak ada EnemyAIBrain (mis. test).
/// </summary>
public class EnemyVehicleDriver : MonoBehaviour
{
    #region --- REFERENCES ---

    [Header("=== REFERENCES ===")]
    [Tooltip("Diisi otomatis dari parent/root kalau dikosongkan.")]
    public VehicleController vehicleController;

    [Tooltip("Diisi otomatis dari GameObject yang sama, parent, atau child.")]
    public EnemyAIBrain brain;

    private Rigidbody _rb;
    private float _orbitSign = 1f;
    private float _smoothedSteer;
    private float _stuckTimer;
    private float _unstuckTimer;
    private bool _isUnstuck;
    private bool _isBackingUp;
    private float _unstuckSteer;
    private TimeOfDayController _timeOfDay;

    // Orbit hanya boleh aktif kalau kendaraan target benar-benar lambat.
    private Transform _currentTarget;
    private Transform _speedTarget;
    private Vector3 _lastTargetPosition;
    private float _targetSlowTimer;

    #endregion

    #region --- TUNING ---

    [Header("=== DRIVING ===")]
    [Tooltip("Jarak lebih dari ini → CHASE (gas penuh, belok ke target).")]
    [Min(0f)] public float chaseDistance = 45f;

    [Tooltip("Jarak kurang dari ini → BACKUP (mundur menjauh).")]
    [Min(0f)] public float minDistance = 18f;

    [Tooltip("Histeresis keluar dari BACKUP. Mobil baru kembali maju setelah jarak " +
             "melewati minDistance + nilai ini, supaya tidak flip-flop gigi di batas.")]
    [Min(0f)] public float backupExitMargin = 4f;

    [Range(0f, 1f)] public float chaseThrottle = 1f;
    [Range(0f, 1f)] public float orbitThrottle = 0.45f;
    [Range(0f, 1f)] public float backupThrottle = 0.6f;

    [Tooltip("Selisih sudut (derajat) yang menghasilkan setir penuh.")]
    [Min(1f)] public float fullSteerAngle = 45f;

    [Tooltip("Seberapa cepat setir berubah (unit/detik).")]
    [Min(0f)] public float steerRate = 3f;

    [Tooltip("Torsi bantu belok di sumbu Y agar WheelCollider tidak understeer di pasir.")]
    [Min(0f)] public float assistTorque = 600f;

    [Tooltip("Arah orbit: 1 atau -1 (sesuaikan kalau mobil memutar ke dalam).")]
    public float orbitDirection = 1f;

    [Header("=== ORBIT ACTIVATION (TARGET SLOW) ===")]
    [Tooltip("Orbit hanya aktif kalau kecepatan kendaraan target di bawah nilai ini (km/jam). " +
             "Di atas nilai ini musuh murni mengejar/menghimpit, tidak berbelok tangensial.")]
    [Min(0f)] public float orbitSpeedThreshold = 5f;

    [Tooltip("Target harus terus-menerus di bawah orbitSpeedThreshold selama ini (detik) " +
             "sebelum mode orbit diizinkan. Kalau target mengebut lagi, timer di-reset.")]
    [Min(0f)] public float orbitSlowDuration = 5f;

    [Header("=== WHISKER OBSTACLE SENSOR ===")]
    public bool useWhiskers = true;

    [Tooltip("Jangkauan raycast whisker (meter).")]
    [Min(1f)] public float whiskerLength = 10f;

    [Range(5f, 60f)] public float whiskerAngle = 30f;
    [Min(0f)] public float whiskerForwardOffset = 2.2f;
    [Min(0f)] public float whiskerHeight = 0.8f;
    public LayerMask whiskerMask = ~0;

    [Tooltip("Terrain dengan kemiringan di bawah ini dianggap bisa dilalui.")]
    [Range(0f, 89f)] public float maxTerrainSlope = 40f;

    [Tooltip("Gas dikurangi seberapa banyak saat whisker depan tertahan.")]
    [Range(0f, 1f)] public float blockedThrottleFactor = 0.5f;

    [Header("=== ANTI STUCK ===")]
    [Min(0f)] public float stuckSpeedThreshold = 1.5f;
    [Min(0f)] public float stuckTimeThreshold = 1.5f;
    [Min(0f)] public float unstuckDuration = 1.8f;

    [Header("=== NIGHT LIGHTS ===")]
    [Tooltip("Kalau aktif, lampu kendaraan musuh menyala otomatis saat malam.")]
    public bool autoLightsAtNight = true;

    [Tooltip("Jam mulai menyalakan lampu (format 24 jam). 17.5 = 17:30.")]
    [Range(0f, 24f)] public float lightsOnTime = 17.5f;

    [Tooltip("Jam mematikan lampu di pagi hari (format 24 jam). 6 = 06:00.")]
    [Range(0f, 24f)] public float lightsOffTime = 6f;

    #endregion

    #region --- LIFECYCLE ---

    private void Awake()
    {
        if (vehicleController == null)
            vehicleController = GetComponentInParent<VehicleController>(true);

        if (brain == null)
        {
            brain = GetComponent<EnemyAIBrain>();
            if (brain == null) brain = GetComponentInParent<EnemyAIBrain>(true);
            if (brain == null) brain = GetComponentInChildren<EnemyAIBrain>(true);
        }

        _rb = vehicleController != null
            ? vehicleController.GetComponent<Rigidbody>()
            : GetComponent<Rigidbody>();

        _orbitSign = orbitDirection >= 0f ? 1f : -1f;
    }

    private void Start()
    {
        if (vehicleController == null)
        {
            Debug.LogError($"[EnemyVehicleDriver] VehicleController tidak ditemukan di {gameObject.name}.", this);
            enabled = false;
            return;
        }

        // Pastikan kendaraan benar-benar berstatus AI walau lupa centang di prefab.
        // Semua Awake sudah selesai saat Start jadi engine tidak akan di-reset lagi.
        if (!vehicleController.isAI) vehicleController.isAI = true;
        if (!vehicleController.engineRunning)
        {
            vehicleController.engineRunning = true;
            vehicleController.currentRPM = vehicleController.engine.idleRPM;
        }
        if (vehicleController.movementLocked)
            vehicleController.SetMovementLocked(false, false);

        _timeOfDay = TimeOfDayController.Instance;
        if (_timeOfDay == null)
            _timeOfDay = FindObjectOfType<TimeOfDayController>();
    }

    private void Update()
    {
        if (vehicleController == null) return;

        // Sama seperti EnemyAIBrain: kalau player masuk ke mobil ini, AI kalah kendali.
        VehicleEntry active = VehicleEntry.ActiveVehicle;
        if (active != null && active.transform.root == transform.root)
        {
            StopAndDisable();
            return;
        }

        UpdateNightLights();

        float throttle = 0f;
        float brake = 0f;
        float handbrake = 0f;
        float targetSteer = 0f;
        bool reverse = false;

        Transform target = ResolveTarget();
        _currentTarget = target;

        // Orbit hanya diizinkan kalau kendaraan target lambat (< orbitSpeedThreshold)
        // terus-menerus selama orbitSlowDuration. Kalau target mengebut, timer reset
        // dan musuh kembali murni mengejar (menghimpit), bukan belok tangensial.
        float targetSpeedKmh = GetTargetSpeedKmh(target);
        if (target != null && targetSpeedKmh < orbitSpeedThreshold)
            _targetSlowTimer += Time.deltaTime;
        else
            _targetSlowTimer = 0f;
        bool orbitAllowed = target != null && _targetSlowTimer >= orbitSlowDuration;

        if (target != null)
        {
            Vector3 flat = Vector3.ProjectOnPlane(target.position - transform.position, Vector3.up);
            float distance = flat.magnitude;
            Vector3 toTarget = distance > 0.001f ? flat / distance : transform.forward;

            // BACKUP hanya bagian dari mode orbit (target lambat). Saat target masih
            // bergerak, musuh tidak mundur menjauh — terus himpit dari belakang.
            bool wantBackup = orbitAllowed && (_isBackingUp
                ? distance < minDistance + backupExitMargin
                : distance < minDistance);
            _isBackingUp = wantBackup;

            if (wantBackup)
            {
                float forwardSpeed = _rb != null
                    ? Vector3.Dot(_rb.velocity, transform.forward)
                    : 0f;

                if (forwardSpeed > 1f)
                {
                    // Masih melaju maju → rem dulu. Jangan langsung lempar ke
                    // gigi R saat kecepatan masih tinggi (bikin mobil nyentak).
                    throttle = 0f;
                    brake = 1f;
                    targetSteer = SteerTowards(toTarget);
                }
                else
                {
                    // BACKUP — hidung tetap ke target, gigi mundur menjauh.
                    // Saat mundur arah yaw TERBALIK, jadi setir harus dibalik:
                    // kalau tidak, hidung malah berputar menjauhi target.
                    throttle = backupThrottle;
                    reverse = true;
                    targetSteer = -SteerTowards(toTarget);
                }
            }
            else if (orbitAllowed)
            {
                // CHASE ↔ ORBIT: blend halus, bukan saklar 90° di chaseDistance.
                // Di dalam orbitRadius = murni orbit; di chaseDistance = murni chase.
                float orbitRadius = (minDistance + chaseDistance) * 0.5f;
                float chaseWeight = Mathf.InverseLerp(orbitRadius, chaseDistance, distance);

                Vector3 tangent = Vector3.Cross(Vector3.up, toTarget) * _orbitSign;
                Vector3 desiredDir = Vector3.Lerp(tangent, toTarget, chaseWeight).normalized;

                throttle = Mathf.Lerp(orbitThrottle, chaseThrottle, chaseWeight);
                targetSteer = SteerTowards(desiredDir);
            }
            else
            {
                // PURSUIT: target masih bergerak → lurus ke target, gas penuh.
                // Tidak ada komponen tangensial supaya mobil tidak "belok patah".
                throttle = chaseThrottle;
                targetSteer = SteerTowards(toTarget);
            }

            if (useWhiskers)
                ApplyWhiskers(ref throttle, ref targetSteer);
        }
        else
        {
            // Tanpa target: berhenti, jangan ngas sendiri.
            brake = 1f;
            _isBackingUp = false;
            _targetSlowTimer = 0f;
        }

        // --- Anti-stuck ---
        if (_isUnstuck)
        {
            _unstuckTimer -= Time.deltaTime;
            throttle = backupThrottle;
            brake = 0f;
            reverse = true;

            // Pakai arah yang dihitung SEKALI saat trigger. Jangan dihitung dari
            // _smoothedSteer tiap frame — itu menyebabkan roda bergetar kiri-kanan.
            targetSteer = _unstuckSteer;

            if (_unstuckTimer <= 0f)
            {
                _isUnstuck = false;
                _stuckTimer = 0f;
            }
        }
        else
        {
            if (throttle > 0.1f && vehicleController.speedKmh < stuckSpeedThreshold)
                _stuckTimer += Time.deltaTime;
            else
                _stuckTimer = 0f;

            if (_stuckTimer >= stuckTimeThreshold)
            {
                _isUnstuck = true;
                _unstuckTimer = unstuckDuration;
                _stuckTimer = 0f;

                // Tentukan arah keluar SATU KALI di sini.
                _unstuckSteer = Mathf.Abs(_smoothedSteer) > 0.05f
                    ? -Mathf.Sign(_smoothedSteer)
                    : _orbitSign;
            }
        }

        _smoothedSteer = Mathf.MoveTowards(
            _smoothedSteer, Mathf.Clamp(targetSteer, -1f, 1f), steerRate * Time.deltaTime);

        vehicleController.SetAIInput(throttle, _smoothedSteer, brake, handbrake, reverse);
    }

    private void FixedUpdate()
    {
        if (vehicleController == null || !vehicleController.isAI || vehicleController.movementLocked) return;
        if (_rb == null || Mathf.Abs(vehicleController.steerInput) < 0.01f) return;

        // Torsi bantu hanya saat kendaraan benar-benar bergerak. Kalau tetap
        // dipaksa saat diam, mobil berputar di tempat; saat mundur arah yaw
        // terbalik sehingga torsinya juga harus ikut dibalik.
        float forwardSpeed = Vector3.Dot(_rb.velocity, transform.forward);
        float speedFactor = Mathf.Clamp01(Mathf.Abs(forwardSpeed) / 4f);
        if (speedFactor <= 0.01f) return;

        float assistDirection = forwardSpeed >= 0f ? 1f : -1f;
        _rb.AddTorque(Vector3.up
            * (vehicleController.steerInput * assistTorque * speedFactor * assistDirection));
    }

    private void OnDisable()
    {
        if (vehicleController != null)
            vehicleController.SetAIInput(0f, 0f, 1f, 0f, vehicleController.isReverse);
    }

    #endregion

    #region --- HELPERS ---

    private Transform ResolveTarget()
    {
        // Kalau punya otak, patuhi hasil scan EnemyAIBrain (detectionRange 150m).
        // Jangan fallback ke player global — itu membuat AI mengejar dari seberang map.
        if (brain != null)
        {
            return (brain.CurrentTarget != null && brain.CurrentTarget.gameObject.activeInHierarchy)
                ? brain.CurrentTarget
                : null;
        }

        // Tanpa otak (mis. test/prefab terpisah): fallback ke target global.
        if (VehicleEntry.ActiveVehicle != null)
            return VehicleEntry.ActiveVehicle.transform;

        if (PlayerController.ActivePlayer != null)
            return PlayerController.ActivePlayer.transform;

        return null;
    }

    private float SteerTowards(Vector3 desiredDirection)
    {
        float angle = Vector3.SignedAngle(transform.forward, desiredDirection.normalized, Vector3.up);
        return Mathf.Clamp(angle / fullSteerAngle, -1f, 1f);
    }

    /// <summary>
    /// Kecepatan horizontal target dalam km/jam. Dipakai untuk menentukan apakah
    /// musuh boleh orbit (target lambat) atau harus terus mengejar/menghimpit.
    /// </summary>
    private float GetTargetSpeedKmh(Transform target)
    {
        if (target == null)
        {
            _speedTarget = null;
            return 0f;
        }

        Vector3 currentPos = target.position;
        if (_speedTarget != target)
        {
            _speedTarget = target;
            _lastTargetPosition = currentPos;
        }

        float speedKmh;
        VehicleController targetVehicle = target.GetComponentInParent<VehicleController>();
        if (targetVehicle != null)
        {
            speedKmh = Mathf.Abs(targetVehicle.speedKmh);
        }
        else
        {
            Rigidbody targetRb = target.GetComponentInParent<Rigidbody>();
            if (targetRb != null)
            {
                speedKmh = Vector3.ProjectOnPlane(targetRb.velocity, Vector3.up).magnitude * 3.6f;
            }
            else
            {
                // Target jalan kaki / tanpa Rigidbody: pakai perpindahan posisi.
                Vector3 delta = currentPos - _lastTargetPosition;
                delta.y = 0f;
                speedKmh = Time.deltaTime > 0.0001f
                    ? delta.magnitude / Time.deltaTime * 3.6f
                    : 0f;
            }
        }

        _lastTargetPosition = currentPos;
        return speedKmh;
    }

    private struct WhiskerHit
    {
        public bool blocked;
        public float distance;
    }

    private WhiskerHit CastWhisker(Vector3 origin, Vector3 direction)
    {
        WhiskerHit result = new WhiskerHit { blocked = false, distance = whiskerLength };

        if (!Physics.Raycast(origin, direction, out RaycastHit hit,
                whiskerLength, whiskerMask, QueryTriggerInteraction.Ignore))
            return result;

        // Bagian mobil sendiri dan sesama AI bukan halangan.
        if (hit.transform.root == transform.root) return result;
        if (hit.transform.GetComponentInParent<EnemyAIBrain>() != null) return result;

        // Target yang sedang dikejar BUKAN obstacle. Kalau dianggap halangan,
        // whisker akan menyuruh musuh menghindar/mengurangi gas saat hampir
        // menabrak — padahal mode pursuit harus terus menghimpit.
        if (_currentTarget != null && hit.transform.root == _currentTarget.root) return result;

        // Terrain landai bisa dilalui; terrain curam dianggap tembok.
        if (hit.collider is TerrainCollider
            && Vector3.Angle(hit.normal, Vector3.up) <= maxTerrainSlope)
            return result;

        result.blocked = true;
        result.distance = hit.distance;
        return result;
    }

    private void ApplyWhiskers(ref float throttle, ref float steer)
    {
        // Proyeksikan forward ke bidang horizontal supaya whisker tidak menembak
        // tanah saat hidung/suspensi mobil menunduk (pitch).
        Vector3 flatForward = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
        if (flatForward.sqrMagnitude < 0.0001f)
            flatForward = transform.forward;
        else
            flatForward.Normalize();

        Vector3 origin = transform.position
                         + flatForward * whiskerForwardOffset
                         + Vector3.up * whiskerHeight;

        WhiskerHit center = CastWhisker(origin, flatForward);
        WhiskerHit left = CastWhisker(
            origin, Quaternion.AngleAxis(-whiskerAngle, Vector3.up) * flatForward);
        WhiskerHit right = CastWhisker(
            origin, Quaternion.AngleAxis(whiskerAngle, Vector3.up) * flatForward);

        float avoid = 0f;
        if (center.blocked)
        {
            float leftFree = left.blocked ? left.distance : whiskerLength;
            float rightFree = right.blocked ? right.distance : whiskerLength;

            if (Mathf.Abs(leftFree - rightFree) < 0.5f)
                avoid = _orbitSign; // tie-break mengikuti arah orbit
            else
                avoid = leftFree > rightFree ? -1f : 1f; // belok ke sisi yang lebih kosong

            throttle *= blockedThrottleFactor;
        }
        else if (left.blocked && !right.blocked)
        {
            avoid = 1f;
        }
        else if (right.blocked && !left.blocked)
        {
            avoid = -1f;
        }

        if (avoid != 0f)
            steer = avoid; // penghindaran diprioritaskan di atas steering state machine
    }

    /// <summary>
    /// Nyalakan lampu kendaraan musuh otomatis saat jam in-game masuk malam.
    /// Jendela waktu bisa lewat tengah malam (mis. 17:30 → 06:00).
    /// </summary>
    private void UpdateNightLights()
    {
        if (!autoLightsAtNight || vehicleController == null) return;

        if (_timeOfDay == null)
        {
            _timeOfDay = TimeOfDayController.Instance;
            if (_timeOfDay == null) return;
        }

        float t = _timeOfDay.timeOfDay;
        bool shouldBeOn = lightsOnTime <= lightsOffTime
            ? (t >= lightsOnTime && t < lightsOffTime)   // jendela di hari yang sama
            : (t >= lightsOnTime || t < lightsOffTime);  // jendela lewat tengah malam

        vehicleController.lightsOn = shouldBeOn;
    }

    private void StopAndDisable()
    {
        if (vehicleController != null)
        {
            // Rem dulu sambil mempertahankan gigi saat ini, BARU lepas status AI.
            // Kalau isAI tetap true, GatherInput() player tidak akan pernah
            // dijalankan → mobil yang dibajak tidak bisa disetir.
            vehicleController.SetAIInput(0f, 0f, 1f, 0f, vehicleController.isReverse);
            vehicleController.isAI = false;
        }
        enabled = false;
    }

    #endregion
}
