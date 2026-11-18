using UnityEngine;
using Weapons;

/// <summary>
/// Script ini ditempelkan ke PREFAB 3D dari modul (misal model Tangki Bensin, Armor Plate, Generator, dll).
/// Pastikan prefab memiliki Collider (misal BoxCollider) agar bisa menerima tembakan/damage.
/// </summary>
public class VehicleModuleComponent : MonoBehaviour
{
    [Header("Module Data")]
    [Tooltip("Data runtime modul ini saat dipasang di grid. Untuk modul standalone (tidak dipasang di kendaraan), isi langsung Template-nya.")]
    public PlacedModule placedModuleData;

    [Tooltip("Template untuk modul standalone (tidak perlu placedModuleData). Prioritas: placedModuleData.moduleTemplate > moduleTemplate.")]
    public ModuleTemplate moduleTemplate;

    [Tooltip("Referensi ke manager kendaraan tempat modul ini dipasang.")]
    public VehicleStatsManager statsManager;

    [Header("Baked Prefab - Grid Position (isi manual di prefab)")]
    public Vector2Int bakedGridPosition;
    public int bakedRotationAngle;

    [Header("Status (Read Only)")]
    public float currentHealth;
    public bool isDestroyed = false;

    /// <summary>
    /// Dipanggil otomatis oleh VehicleStatsManager saat modul dipasang ke mobil.
    /// </summary>
    private ModuleTemplate EffectiveTemplate
    {
        get
        {
            if (placedModuleData != null && placedModuleData.moduleTemplate != null)
                return placedModuleData.moduleTemplate;
            return moduleTemplate;
        }
    }

    void Awake()
    {
        var t = EffectiveTemplate;
        currentHealth = t != null ? t.maxHealth : 100f;
    }

    public void Initialize(PlacedModule data, VehicleStatsManager manager)
    {
        placedModuleData = data;
        statsManager = manager;
        currentHealth = data.moduleTemplate.maxHealth;
        isDestroyed = false;
    }

    /// <summary>
    /// Mengurangi HP modul dan mengembalikan damage efektif (setelah clamp sisa HP)
    /// supaya ExplosionManager bisa melaporkan damage aktual.
    /// </summary>
    public float TakeDamage(float damageAmount)
    {
        if (damageAmount <= 0f) return 0f;
        if (isDestroyed) return 0f;

        float before = currentHealth;
        currentHealth = Mathf.Max(0f, currentHealth - damageAmount);

        if (placedModuleData != null)
            placedModuleData.currentHealth = currentHealth;

        if (currentHealth <= 0f)
        {
            DestroyModule();
        }

        return Mathf.Clamp(before - currentHealth, 0f, damageAmount);
    }

    private void DestroyModule()
    {
        if (isDestroyed) return;
        isDestroyed = true;

        var template = EffectiveTemplate;
        bool shouldExplode = template != null && template.volatileExplosive;

        #if UNITY_EDITOR
        Debug.Log($"Modul {(template != null ? template.moduleName : gameObject.name)} HANCUR!");
        #endif

        // Ledakan HARUS dipicu SEBELUM uninstall: saat Detonate jalan, modul ini
        // masih terdaftar di grid sehingga propagasi damage & chain explosion
        // punya konteks kendaraan yang benar.
        if (shouldExplode)
            Explode(template);

        bool uninstalled = false;
        if (statsManager != null && placedModuleData != null)
        {
            // UninstallModule juga menghancurkan spawnedPrefab (root modul ini).
            // Kalau modul sudah tidak terdaftar (mis. di-uninstall ledakan lain),
            // method itu no-op → jangan biarkan GameObject ini menggantung.
            uninstalled = statsManager.installedModules.Contains(placedModuleData);
            statsManager.UninstallModule(placedModuleData);
        }

        // Guard anti-leak: modul standalone / sudah lepas dari grid tetap harus hilang.
        if (!uninstalled)
            Destroy(gameObject);
    }

    private void Explode(ModuleTemplate template)
    {
        Vector3 pos = transform.position;
        float radiusMeters = template.ResolvedExplosionRadiusMeters;

        // VFX terpusat: skala seragam untuk semua ledakan + fallback despawn 5 detik
        // supaya VFX dari ObjectPool tidak bocor saat explosionVFXDespawnTime = 0.
        ExplosionVFX.Spawn(
            template.explosionVFXPrefab,
            pos,
            Quaternion.identity,
            radiusMeters,
            template.explosionVFXDespawnTime);

        if (template.explosionSFX != null)
            AudioPool.PlayClipAtPoint(template.explosionSFX, pos, 1f, Random.Range(0.92f, 1.08f), 1f, 150f);

        #if UNITY_EDITOR
        Debug.Log($"BOOM! {template.moduleName} MELEDAK dengan radius {radiusMeters:F2} m!");
        #endif

        // ownerVehicle null → kendaraan sendiri TETAP bisa kena damage (ledakan internal).
        // sourceVehicle = statsManager → bodi sendiri tidak memblokir garis blast,
        // tapi tidak men-skip damage ke kendaraan ini.
        // maxForce 0 → modul tidak mendorong fisika (perilaku lama dipertahankan).
        // Aman re-entrant: kalau dipanggil dari dalam loop ledakan, masuk queue.
        ExplosionManager.Detonate(
            pos,
            radiusMeters,
            template.explosionDamage,
            0f,
            statsManager,                       // targetVehicle: grid kendaraan sendiri
            ExplosionManager.DefaultHitMask,
            null,                               // ownerVehicle: bukan self-damage prevention
            template.explosionPenetration,
            1f,
            statsManager);                      // sourceVehicle: occlusion exemption
    }
}
