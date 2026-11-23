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
    [Min(1f)] public float fireRange = 120f;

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
    [Tooltip("Sementara true supaya log gate langsung keluar untuk debugging.")]
    public bool debugFiring = true;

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

    private void LogBlock(string gate)
    {
        if (!debugFiring || Time.time < _nextDebugLog) return;
        _nextDebugLog = Time.time + 0.5f;
        Debug.Log($"[EnemyFiring] {gameObject.name} BLOCK:{gate}");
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
            LogBlock("range");
            ForceStop();
            return;
        }

        // GATE 2
        if (!turret.HasValidAim)
        {
            LogBlock("no-aim");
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
        if (toAim.sqrMagnitude < 0.0001f || Vector3.Angle(muzzleForward, toAim) > angleLimit)
        {
            LogBlock("angle");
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
            LogBlock("los");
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
                    weapon.TryFire();
                }
                break;

            case FiringState.Pause:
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
    /// Raycast moncong → pusat bodi target. Cari HIT TERDEKAT yang valid setelah
    /// melewati collider laras/turret sendiri. Hit target = clear; hit bodi sendiri,
    /// AI lain, atau obstacle = blocked. Tidak lagi mengabaikan hit target lalu
    /// memeriksa tanah/kolong di belakangnya.
    /// </summary>
    private bool CheckLineOfSight(Vector3 origin, Vector3 targetPos, Transform target, float targetDist)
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
            if (turret.turretBase != null && hitTransform.IsChildOf(turret.turretBase)) continue;
            if (turret.gunBarrel != null && hitTransform.IsChildOf(turret.gunBarrel)) continue;

            if (hit.distance < bestDistance)
            {
                bestDistance = hit.distance;
                closest = hit;
                hasClosest = true;
            }
        }

        // Tidak ada hit apa pun → jalan bersih.
        if (!hasClosest) return true;

        Transform closestRoot = closest.transform.root;

        // Hit terdekat adalah target → target terlihat jelas, jangan cek objek di belakangnya.
        if (closestRoot == target.root) return true;

        // Bodi kendaraan sendiri tetap memblokir.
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
