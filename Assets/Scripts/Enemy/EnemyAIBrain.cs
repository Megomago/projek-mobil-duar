using System.Collections.Generic;
using UnityEngine;
using Weapons;

/// <summary>
/// Otak musuh tahap awal: hanya mencari target dan menempelkannya ke
/// ManualTurretController (mode AI). TIDAK memanggil TryFire / tidak menembak.
///
/// Prioritas target:
///   1. explicitTarget (kalau diisi — dipakai untuk testing)
///   2. Kendaraan yang sedang dikendarai player (VehicleEntry.ActiveVehicle)
///   3. Player jalan kaki (PlayerController aktif)
///
/// PlayerController di-disable saat player masuk mobil, jadi kandidat nomor 3
/// otomatis hilang saat kandidat nomor 2 muncul. Tidak perlu cek tag.
/// </summary>
public class EnemyAIBrain : MonoBehaviour
{
    [Header("=== TURRET ===")]
    [Tooltip("Diisi otomatis dari children kalau dikosongkan.")]
    public ManualTurretController[] turrets;

    [Tooltip("Paksa tiap turret ke mode AI tiap kali scan (disarankan ON).")]
    public bool forceAIMode = true;

    [Header("=== FIRING ===")]
    [Tooltip("Diisi otomatis dari children kalau dikosongkan.")]
    public EnemyWeaponFiring[] weaponFirings;

    [Header("=== TARGET ===")]
    [Tooltip("Target paksa untuk testing. Kalau diisi, scan otomatis dilewati.")]
    public Transform explicitTarget;

    [Tooltip("Jarak maksimal target masih dianggap valid (meter).")]
    [Min(0f)] public float detectionRange = 150f;

    [Tooltip("Berapa sering target dicari ulang (detik).")]
    [Min(0.05f)] public float retargetInterval = 0.4f;

    /// <summary>Target yang sedang dipakai (bisa null).</summary>
    public Transform CurrentTarget { get; private set; }

    private float _nextScan;

    private void Awake()
    {
        if (turrets == null || turrets.Length == 0)
            turrets = GetComponentsInChildren<ManualTurretController>(true);
        if (weaponFirings == null || weaponFirings.Length == 0)
            weaponFirings = GetComponentsInChildren<EnemyWeaponFiring>(true);

        // Fallback: pasang otomatis. Di Talon EXC, ManualTurretController ada di anak
        // "12.7 fiktif ani 2", sedangkan ModularWeapon ada di root — jadi komponen
        // firing HARUS dipasang di GameObject weapon, bukan di GameObject turret.
        if (weaponFirings == null || weaponFirings.Length == 0)
        {
            var installed = new List<EnemyWeaponFiring>();
            if (turrets != null)
            {
                for (int i = 0; i < turrets.Length; i++)
                {
                    ManualTurretController t = turrets[i];
                    if (t == null) continue;

                    ModularWeapon weapon = t.GetComponentInParent<ModularWeapon>();
                    if (weapon == null) weapon = t.GetComponentInChildren<ModularWeapon>(true);
                    if (weapon == null) continue;

                    EnemyWeaponFiring f = weapon.GetComponent<EnemyWeaponFiring>();
                    if (f == null) f = weapon.gameObject.AddComponent<EnemyWeaponFiring>();
                    f.turret = t;
                    f.weapon = weapon;
                    f.brain = this;
                    installed.Add(f);

                    #if UNITY_EDITOR
                    Debug.Log($"[EnemyWeaponFiring] attached: {weapon.gameObject.name} -> {gameObject.name}");
                    #endif
                }
            }
            weaponFirings = installed.ToArray();
        }

        if (weaponFirings != null)
        {
            for (int i = 0; i < weaponFirings.Length; i++)
                if (weaponFirings[i] != null) weaponFirings[i].brain = this;
        }

        ApplyModeOnly();
    }

    /// <summary>
    /// Kalau player masuk kendaraan ini, AI kalah kendali. OnDisable yang
    /// memanggil ForceStop() + mengembalikan turret ke mode Player.
    /// </summary>
    private void Update()
    {
        VehicleEntry activeVehicle = VehicleEntry.ActiveVehicle;
        if (activeVehicle != null && activeVehicle.transform.root == transform.root)
        {
            enabled = false;
            return;
        }

        if (Time.time < _nextScan) return;
        _nextScan = Time.time + Mathf.Max(0.05f, retargetInterval);

        ScanTarget();
        AssignTarget();
    }

    private void ScanTarget()
    {
        Transform best = null;
        float bestSq = detectionRange * detectionRange;
        Vector3 origin = transform.position;

        if (explicitTarget != null)
        {
            if (!IsSelf(explicitTarget) && !IsAnotherAI(explicitTarget))
                best = explicitTarget;
        }
        else
        {
            // 1. Player sedang di dalam kendaraan.
            VehicleEntry active = VehicleEntry.ActiveVehicle;
            if (active != null && !IsSelf(active.transform) && !IsAnotherAI(active.transform))
            {
                float sq = (active.transform.position - origin).sqrMagnitude;
                if (sq <= bestSq)
                {
                    bestSq = sq;
                    best = active.transform;
                }
            }

            // 2. Player on-foot lewat static reference. GameObject player di-disable
            //    saat masuk mobil → OnDisable mengosongkan ActivePlayer.
            PlayerController onFoot = PlayerController.ActivePlayer;
            if (onFoot != null && !IsSelf(onFoot.transform))
            {
                float sq = (onFoot.transform.position - origin).sqrMagnitude;
                if (sq < bestSq)
                {
                    bestSq = sq;
                    best = onFoot.transform;
                }
            }
        }

        CurrentTarget = (best != null && best.gameObject.activeInHierarchy) ? best : null;
    }

    private void AssignTarget()
    {
        if (turrets == null) return;

        for (int i = 0; i < turrets.Length; i++)
        {
            ManualTurretController t = turrets[i];
            if (t == null) continue;

            if (forceAIMode)
                t.SetControlMode(ManualTurretController.TurretControlMode.AI);

            // Provider baru dipakai kalau sudah termigrasi. Field lama tetap ditulis
            // sebagai fallback untuk prefab yang belum punya provider.
            if (t.aiAimProvider != null)
            {
                t.aiAimProvider.aiTarget = CurrentTarget;
                t.aiAimProvider.isActive = true;
            }
            else
            {
                t.aiTarget = CurrentTarget;
            }
        }
    }

    /// <summary>Pastikan turret masuk mode AI sebelum Start()-nya jalan.</summary>
    private void ApplyModeOnly()
    {
        if (!forceAIMode || turrets == null) return;

        for (int i = 0; i < turrets.Length; i++)
        {
            ManualTurretController t = turrets[i];
            if (t != null)
                t.SetControlMode(ManualTurretController.TurretControlMode.AI);
        }
    }

    private void OnDisable()
    {
        CurrentTarget = null;

        if (weaponFirings != null)
        {
            for (int i = 0; i < weaponFirings.Length; i++)
                if (weaponFirings[i] != null) weaponFirings[i].ForceStop();
        }

        // Kembalikan turret ke mode Player supaya player yang hijack bisa mengarahkan.
        if (turrets != null)
        {
            for (int i = 0; i < turrets.Length; i++)
            {
                ManualTurretController t = turrets[i];
                if (t == null) continue;
                t.SetControlMode(ManualTurretController.TurretControlMode.Player);
                if (t.aiAimProvider != null) t.aiAimProvider.aiTarget = null;
            }
        }
    }

    private bool IsSelf(Transform t)
    {
        return t != null && t.root == transform.root;
    }

    private bool IsAnotherAI(Transform t)
    {
        return t != null && t.GetComponentInParent<EnemyAIBrain>() != null;
    }

    private void OnDrawGizmos()
    {
        if (!Application.isPlaying) return;
        if (CurrentTarget == null) return;

        Gizmos.color = Color.red;
        Gizmos.DrawLine(transform.position, CurrentTarget.position);
        Gizmos.DrawWireSphere(CurrentTarget.position, 1f);
    }
}
