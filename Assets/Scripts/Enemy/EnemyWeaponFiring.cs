using UnityEngine;
using Weapons;

/// <summary>
/// Logika menembak musuh. TIDAK memutar turret — itu urusan ManualTurretController.
/// Dipasang di GameObject yang sama dengan turret + ModularWeapon milik musuh.
///
/// 5 gate sebelum TryFire(): jarak, sudut laras, LoS/anti-FF, timing fairness,
/// dan akurasi (lead sudah dihitung AITurretAimProvider, spread di ModularWeapon).
/// </summary>
public class EnemyWeaponFiring : MonoBehaviour
{
    public EnemyAIBrain brain;
    public ManualTurretController turret;
    public ModularWeapon weapon;

    [Header("=== GATE 1: JARAK ===")]
    [Tooltip("Samakan dengan detectionRange/aiActivationDistance supaya tidak ada band 'ngarah tapi tidak menembak'.")]
    [Min(1f)] public float fireRange = 150f;

    [Header("=== GATE 2: SUDUT LARAS ===")]
    [Tooltip("Toleransi untuk mode Module/Wheel (bidik bagian spesifik).")]
    [Min(0f)] public float maxFireAngle = 6f;
    [Tooltip("Toleransi untuk mode Dumb: cukup laras mengarah ke bodi mobil.")]
    [Min(0f)] public float dumbFireAngle = 30f;

    [Header("=== GATE 3: LINE OF SIGHT ===")]
    [Min(0.05f)] public float losInterval = 0.15f;
    public LayerMask losMask = ~0;

    [Header("=== GATE 4: FAIRNESS ===")]
    public float reactionDelayMin = 0.15f;
    public float reactionDelayMax = 0.45f;
    public float burstMin = 0.4f;
    public float burstMax = 0.9f;
    public float pauseMin = 0.5f;
    public float pauseMax = 1.2f;

    [Header("=== AMMO ===")]
    [Tooltip("Reload tetap memakai weaponData.reloadTime, hanya pool yang tidak dikuras.")]
    public bool infinitePool = true;

    [Header("=== DEBUG ===")]
    [Tooltip("Aktifkan sementara kalau perlu melihat gate mana yang menahan tembakan.")]
    public bool debugFiring = false;

    private enum FiringState
    {
        Idle,
        Acquiring,
        Burst,
        Pause
    }

    private FiringState _state = FiringState.Idle;
    private float _stateUntil;
    private Transform _trackedTarget;

    private readonly RaycastHit[] _losBuffer = new RaycastHit[32];
    private float _nextLosCheck;
    private bool _losClear;
    private float _nextDebugLog;

    private void LogBlock(string tag, string detail = "")
    {
        if (!debugFiring || Time.time < _nextDebugLog) return;
        _nextDebugLog = Time.time + 0.5f;

        string ammo = weapon != null
            ? $"ammo={weapon.currentAmmo} reload={weapon.IsReloading()}"
            : "weapon=null";
        Debug.Log(
            $"[EnemyFiring] {gameObject.name} {tag} | state={_state} los={_losClear} {ammo} {detail}");
    }

    private void Awake()
    {
        ResolveReferences();
    }

    private void OnEnable()
    {
        ResolveReferences();
    }

    private void OnDisable()
    {
        ForceStop();
    }

    private void ResolveReferences()
    {
        // Komponen ini dipasang di GameObject ModularWeapon (root Talon), sedangkan
        // ManualTurretController ada di anak. Cari dua-duanya secara eksplisit.
        if (weapon == null)
        {
            weapon = GetComponent<ModularWeapon>();
            if (weapon == null) weapon = GetComponentInParent<ModularWeapon>();
        }
        if (turret == null)
        {
            turret = GetComponentInChildren<ManualTurretController>(true);
            if (turret == null) turret = GetComponentInParent<ManualTurretController>();
        }
        if (brain == null) brain = GetComponentInParent<EnemyAIBrain>();

        if (weapon == null) return;

        // SetAIControlled sekaligus mengatur spatialBlend = 1 (anti race condition Awake).
        weapon.SetAIControlled(true);
        weapon.useInfinitePoolForAI = infinitePool;

        // Kecepatan peluru dipakai AITurretAimProvider untuk velocity lead.
        if (turret != null && turret.aiAimProvider != null && weapon.weaponData != null)
            turret.aiAimProvider.projectileSpeed = weapon.weaponData.muzzleVelocity;
    }

    private void OnValidate()
    {
        if (turret != null && turret.aiAimProvider != null)
            fireRange = Mathf.Min(fireRange, turret.aiAimProvider.activationDistance);

        reactionDelayMax = Mathf.Max(reactionDelayMax, reactionDelayMin);
        burstMax = Mathf.Max(burstMax, burstMin);
        pauseMax = Mathf.Max(pauseMax, pauseMin);
        dumbFireAngle = Mathf.Max(dumbFireAngle, maxFireAngle);
    }

    private void Update()
    {
        if (brain == null || weapon == null || turret == null)
        {
            ForceStop();
            return;
        }

        Transform target = brain.CurrentTarget;
        if (target == null || !target.gameObject.activeInHierarchy)
        {
            LogBlock("no-target");
            _trackedTarget = null;
            _state = FiringState.Idle;
            ForceStop();
            return;
        }

        // Target baru → reaction delay dulu (tidak langsung menembak).
        if (_trackedTarget != target)
        {
            _trackedTarget = target;
            _state = FiringState.Acquiring;
            _stateUntil = Time.time + Random.Range(reactionDelayMin, reactionDelayMax);
            _losClear = false;
            _nextLosCheck = 0f;
            ForceStop();
            return;
        }

        Vector3 muzzle = weapon.muzzleTransform != null
            ? weapon.muzzleTransform.position
            : (turret.aimOrigin != null ? turret.aimOrigin.position : transform.position);
        Vector3 muzzleForward = weapon.muzzleTransform != null
            ? weapon.muzzleTransform.forward
            : (turret.aimOrigin != null ? turret.aimOrigin.forward : transform.forward);

        // LoS dicek ke PUSAT BODI target (bukan pivot tanah, bukan titik lead udara).
        Vector3 losTargetPos = GetLineOfSightPoint(target, muzzle);
        float targetDist = Vector3.Distance(muzzle, losTargetPos);

        // GATE 1
        if (targetDist > fireRange)
        {
            LogBlock("BLOCK:range", $"dist={targetDist:F1} limit={fireRange:F1}");
            ForceStop();
            return;
        }

        // GATE 2
        if (!turret.HasValidAim)
        {
            LogBlock("BLOCK:no-aim");
            ForceStop();
            return;
        }

        // Module/Wheel → pakai titik bidik presisi. Dumb → cukup arah ke bodi
        // (tanpa lead) dengan toleransi lebih longgar.
        Vector3 referencePoint = turret.CurrentAimPoint;
        float angleLimit = maxFireAngle;

        if (turret.aiAimProvider != null
            && turret.aiAimProvider.priority == AITurretAimProvider.AimPriority.Dumb)
        {
            Vector3 raw = turret.aiAimProvider.LastRawAimPoint;
            if (raw != Vector3.zero) referencePoint = raw;
            angleLimit = dumbFireAngle;
        }

        Vector3 toAim = referencePoint - muzzle;
        float angle = Vector3.Angle(muzzleForward, toAim);
        if (toAim.sqrMagnitude < 0.0001f || angle > angleLimit)
        {
            LogBlock("BLOCK:angle", $"angle={angle:F1} limit={angleLimit:F1}");
            ForceStop();
            return;
        }

        // GATE 3 (cache 0,15 dtk)
        if (Time.time >= _nextLosCheck)
        {
            _nextLosCheck = Time.time + Mathf.Max(0.05f, losInterval);
            _losClear = CheckLineOfSight(muzzle, losTargetPos, target, targetDist);
        }
        if (!_losClear)
        {
            LogBlock("BLOCK:los", $"dist={targetDist:F1}");
            ForceStop();
            return;
        }

        // GATE 4: Acquiring → Burst → Pause → Burst ...
        switch (_state)
        {
            case FiringState.Idle:
                _state = FiringState.Acquiring;
                _stateUntil = Time.time + Random.Range(reactionDelayMin, reactionDelayMax);
                ForceStop();
                break;

            case FiringState.Acquiring:
                LogBlock("ACQUIRE", $"left={(_stateUntil - Time.time):F1}");
                ForceStop();
                if (Time.time >= _stateUntil)
                {
                    _state = FiringState.Burst;
                    _stateUntil = Time.time + Random.Range(burstMin, burstMax);
                }
                break;

            case FiringState.Burst:
                if (Time.time >= _stateUntil)
                {
                    _state = FiringState.Pause;
                    _stateUntil = Time.time + Random.Range(pauseMin, pauseMax);
                    ForceStop();
                }
                else
                {
                    LogBlock("FIRE", $"dist={targetDist:F1}");
                    weapon.TryFire();
                }
                break;

            case FiringState.Pause:
                LogBlock("PAUSE", $"left={(_stateUntil - Time.time):F1}");
                ForceStop();
                if (Time.time >= _stateUntil)
                {
                    _state = FiringState.Burst;
                    _stateUntil = Time.time + Random.Range(burstMin, burstMax);
                }
                break;
        }
    }

    /// <summary>
    /// Titik tujuan LoS = titik bidik asli sesuai priority aktif (Module/Wheel/Body)
    /// dari AITurretAimProvider, SEBELUM velocity lead. Fallback ke pusat bodi
    /// TargetAimSnapshot, lalu ke pivot + 0.8m kalau snapshot belum ada.
    /// </summary>
    private Vector3 GetLineOfSightPoint(Transform target, Vector3 from)
    {
        if (turret.aiAimProvider != null && turret.aiAimProvider.aiTarget == target)
        {
            Vector3 raw = turret.aiAimProvider.LastRawAimPoint;
            if (raw != Vector3.zero) return raw;
        }

        TargetAimSnapshot snapshot = target.GetComponentInParent<TargetAimSnapshot>();
        if (snapshot != null)
        {
            TurretAimTarget body = snapshot.GetBodyPoint(from);
            if (body.isValid) return body.point;
        }
        return target.position + Vector3.up * 0.8f;
    }

    /// <summary>
    /// Kompromi antara 1 titik (terlalu sensitif) dan 3 titik (terlalu longgar):
    /// cek titik bidik asli dulu, lalu satu titik cadangan di bodi + 0,8 m.
    /// Pivot kendaraan (di permukaan tanah) sengaja tidak dipakai supaya AI tetap
    /// menembak ke bodi, bukan ke kolong.
    /// </summary>
    private bool CheckLineOfSight(Vector3 origin, Vector3 targetPos, Transform target, float targetDist)
    {
        if (HasClearRay(origin, targetPos, target)) return true;
        if (HasClearRay(origin, target.position + Vector3.up * 0.8f, target)) return true;

        return false;
    }

    private bool HasClearRay(Vector3 origin, Vector3 targetPos, Transform target)
    {
        Vector3 dir = targetPos - origin;
        if (dir.sqrMagnitude < 0.0001f) return true;
        float dist = dir.magnitude;
        dir /= dist;

        int hitCount = Physics.RaycastNonAlloc(
            origin, dir, _losBuffer, dist, losMask, QueryTriggerInteraction.Ignore);

        RaycastHit closest = default;
        bool hasClosest = false;
        float bestDistance = float.MaxValue;

        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit hit = _losBuffer[i];
            if (hit.collider == null) continue;
            Transform hitTransform = hit.transform;

            // Collider laras/senjata sendiri tidak boleh memblokir.
            if (turret != null && turret.turretBase != null && hitTransform.IsChildOf(turret.turretBase)) continue;
            if (turret != null && turret.gunBarrel != null && hitTransform.IsChildOf(turret.gunBarrel)) continue;

            // Muzzle sering berada di dalam bodi sendiri — jangan anggap sebagai
            // penghalang kalau jaraknya sangat dekat.
            if (hitTransform.root == transform.root && hit.distance < 0.5f) continue;

            if (hit.distance < bestDistance)
            {
                bestDistance = hit.distance;
                closest = hit;
                hasClosest = true;
            }
        }

        if (!hasClosest) return true;

        Transform closestRoot = closest.transform.root;

        // Target kena duluan → jelas terlihat.
        if (closestRoot == target.root) return true;

        // Bodi kendaraan sendiri tetap memblokir (kecuali sudah dilewati di atas).
        if (closestRoot == transform.root) return false;

        // Sesama AI tidak boleh ditembak.
        if (closest.transform.GetComponentInParent<EnemyAIBrain>() != null) return false;

        // Obstacle sebelum target memblokir.
        if (closest.distance < dist - 0.5f) return false;

        return true;
    }

    /// <summary>Panggil dari mana pun supaya trigger/minigun/overheat tidak nyangkut.</summary>
    public void ForceStop()
    {
        if (weapon != null)
            weapon.StopFiring();
    }
}
