using UnityEngine;

/// <summary>
/// Pengemudi kendaraan musuh (Tahap 2/3).
/// Seluruh pergerakan disalurkan lewat VehicleController.SetAIInput — TIDAK membaca
/// Input.GetAxis / tombol player. Target diambil dari EnemyAIBrain di GameObject yang
/// sama / parent / child, dengan fallback ke mobil atau player aktif.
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

    #endregion

    #region --- TUNING ---

    [Header("=== DRIVING ===")]
    [Tooltip("Jarak lebih dari ini → CHASE (gas penuh, belok ke target).")]
    [Min(0f)] public float chaseDistance = 45f;

    [Tooltip("Jarak kurang dari ini → BACKUP (mundur menjauh).")]
    [Min(0f)] public float minDistance = 18f;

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

        float throttle = 0f;
        float brake = 0f;
        float handbrake = 0f;
        float targetSteer = 0f;
        bool reverse = false;

        Transform target = ResolveTarget();
        if (target != null)
        {
            Vector3 flat = Vector3.ProjectOnPlane(target.position - transform.position, Vector3.up);
            float distance = flat.magnitude;
            Vector3 toTarget = distance > 0.001f ? flat / distance : transform.forward;

            if (distance > chaseDistance)
            {
                // CHASE — gas penuh, hidung diarahkan ke target.
                throttle = chaseThrottle;
                targetSteer = SteerTowards(toTarget);
            }
            else if (distance >= minDistance)
            {
                // ORBIT/COMBAT — melaju menyamping mengitari target supaya turret leluasa.
                throttle = orbitThrottle;
                Vector3 tangent = Vector3.Cross(Vector3.up, toTarget) * _orbitSign;
                targetSteer = SteerTowards(tangent);
            }
            else
            {
                // BACKUP — hidung tetap ke target, gigi mundur menjauh.
                throttle = backupThrottle;
                reverse = true;
                targetSteer = SteerTowards(toTarget);
            }

            if (useWhiskers)
                ApplyWhiskers(ref throttle, ref targetSteer);
        }
        else
        {
            // Tanpa target: berhenti, jangan ngas sendiri.
            brake = 1f;
        }

        // --- Anti-stuck ---
        if (_isUnstuck)
        {
            _unstuckTimer -= Time.deltaTime;
            throttle = backupThrottle;
            brake = 0f;
            reverse = true;

            // Balik arah setir yang sebelumnya dipakai (langsung, bukan pelan-pelan).
            targetSteer = Mathf.Abs(_smoothedSteer) > 0.05f ? -_smoothedSteer : _orbitSign;
            _smoothedSteer = targetSteer;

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

        // Bantu WheelCollider berbelok di medan pasir (torsi mengikuti arah setir).
        _rb.AddTorque(Vector3.up * vehicleController.steerInput * assistTorque);
    }

    private void OnDisable()
    {
        if (vehicleController != null)
            vehicleController.SetAIInput(0f, 0f, 1f);
    }

    #endregion

    #region --- HELPERS ---

    private Transform ResolveTarget()
    {
        if (brain != null && brain.CurrentTarget != null && brain.CurrentTarget.gameObject.activeInHierarchy)
            return brain.CurrentTarget;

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
        Vector3 origin = transform.position
                         + transform.forward * whiskerForwardOffset
                         + Vector3.up * whiskerHeight;

        WhiskerHit center = CastWhisker(origin, transform.forward);
        WhiskerHit left = CastWhisker(
            origin, Quaternion.AngleAxis(-whiskerAngle, Vector3.up) * transform.forward);
        WhiskerHit right = CastWhisker(
            origin, Quaternion.AngleAxis(whiskerAngle, Vector3.up) * transform.forward);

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

    private void StopAndDisable()
    {
        if (vehicleController != null)
            vehicleController.SetAIInput(0f, 0f, 1f);
        enabled = false;
    }

    #endregion
}
