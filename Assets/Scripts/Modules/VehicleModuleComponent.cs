using System.Collections.Generic;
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

    [Header("Destroyed Debris (Scrambler)")]
    [Tooltip("Saat modul hancur, lepas dari kendaraan dan jadikan debris fisik ringan.")]
    public bool spawnDebrisOnDestroyed = true;
    [Tooltip("Kecepatan lempar awal debris (m/s).")]
    public float debrisLaunchSpeed = 4f;
    [Tooltip("Bias dorongan ke atas saat debris dilempar.")]
    [Range(0f, 1.5f)] public float debrisUpwardBias = 0.35f;
    [Tooltip("Putaran acak awal debris.")]
    public float debrisRandomTorque = 6f;
    [Tooltip("Warisi sebagian velocity kendaraan agar transisi fisika mulus.")]
    [Range(0f, 1f)] public float inheritVehicleVelocity = 0.85f;
    [Tooltip("Hapus debris otomatis setelah X detik. 0 = biarkan permanen.")]
    public float debrisLifetime = 3f;
    [Tooltip("Batas jumlah part debris untuk menjaga performa.")]
    public int maxDebrisParts = 24;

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

        if (statsManager == null && GetComponentInParent<VehicleStatsManager>() == null)
            EnsureStandaloneHitboxProxies();
    }

    private void EnsureStandaloneHitboxProxies()
    {
        Collider[] cols = GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < cols.Length; i++)
        {
            Collider col = cols[i];
            if (col == null) continue;
            HitboxProxy proxy = col.gameObject.GetComponent<HitboxProxy>();
            if (proxy == null)
                proxy = col.gameObject.AddComponent<HitboxProxy>();
            if (proxy.moduleComponent == null)
                proxy.moduleComponent = this;
        }
    }

    public void Initialize(PlacedModule data, VehicleStatsManager manager)
    {
        placedModuleData = data;
        statsManager = manager;
        currentHealth = data.currentHealth > 0f ? data.currentHealth : data.moduleTemplate.maxHealth;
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
        else if (template != null)
            SpawnExplosionVisuals(template, transform.position, template.ResolvedExplosionRadiusMeters);

        if (statsManager != null && template != null && template.moduleType == ModuleType.FuelBarrel)
            statsManager.DrainFuelImmediately();

        if (statsManager != null && placedModuleData != null)
        {
            // Lepaskan modul dari grid & bersihkan moduleColliderMap + InternalModuleVisibility
            // SEBELUM part di-unparent (destroySpawnedPrefab: false agar mesh bisa jadi debris).
            if (statsManager.installedModules.Contains(placedModuleData))
                statsManager.UninstallModule(placedModuleData, destroySpawnedPrefab: false);

            TargetAimSnapshot aimSnapshot = statsManager.GetComponentInParent<TargetAimSnapshot>();
            if (aimSnapshot != null)
                aimSnapshot.MarkDirty();
        }

        bool detachedAsDebris = DetachAsScramblerDebris();

        // Guard anti-leak: kalau detach debris dimatikan atau tidak ada mesh part,
        // fallback ke destroy normal.
        if (!detachedAsDebris)
            Destroy(gameObject);
    }

    private bool DetachAsScramblerDebris()
    {
        if (!spawnDebrisOnDestroyed) return false;

        DisableBehavioursForDebris();

        Vector3 inheritedVelocity = Vector3.zero;
        if (statsManager != null && statsManager.VehicleRigidbody != null && inheritVehicleVelocity > 0f)
            inheritedVelocity = statsManager.VehicleRigidbody.velocity * Mathf.Clamp01(inheritVehicleVelocity);

        List<Transform> parts = new List<Transform>(16);
        Vector3 moduleCenter = CollectDebrisParts(parts);

        if (parts.Count == 0)
            return false;

        int launched = 0;
        bool rootLaunched = false;
        int cap = Mathf.Max(1, maxDebrisParts);
        int maxProcess = Mathf.Min(parts.Count, cap);

        for (int i = 0; i < maxProcess; i++)
        {
            Transform part = parts[i];
            if (part == null) continue;
            if (part == transform)
                rootLaunched = true;

            if (LaunchDetachedPart(part, moduleCenter, inheritedVelocity))
                launched++;
        }

        if (launched > 0)
        {
            if (rootLaunched)
                enabled = false;
            else
                Destroy(gameObject);
            return true;
        }

        return false;
    }

    private void DisableBehavioursForDebris()
    {
        MonoBehaviour[] behaviours = GetComponentsInChildren<MonoBehaviour>(true);
        for (int i = 0; i < behaviours.Length; i++)
        {
            MonoBehaviour behaviour = behaviours[i];
            if (behaviour == null || behaviour == this) continue;
            behaviour.enabled = false;
        }

        Animator[] animators = GetComponentsInChildren<Animator>(true);
        for (int i = 0; i < animators.Length; i++)
        {
            if (animators[i] != null)
                animators[i].enabled = false;
        }

        AudioSource[] audioSources = GetComponentsInChildren<AudioSource>(true);
        for (int i = 0; i < audioSources.Length; i++)
        {
            AudioSource src = audioSources[i];
            if (src == null) continue;
            src.Stop();
            src.enabled = false;
        }

        ParticleSystem[] particles = GetComponentsInChildren<ParticleSystem>(true);
        for (int i = 0; i < particles.Length; i++)
        {
            if (particles[i] != null)
                particles[i].Stop(true, ParticleSystemStopBehavior.StopEmitting);
        }
    }

    private Vector3 CollectDebrisParts(List<Transform> dest)
    {
        dest.Clear();

        Renderer[] renderers = GetComponentsInChildren<Renderer>(true);
        HashSet<Transform> unique = new HashSet<Transform>();
        Vector3 centerSum = Vector3.zero;
        int centerCount = 0;

        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer r = renderers[i];
            if (r == null || !r.enabled) continue;
            if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;
            if (!r.gameObject.activeInHierarchy) continue;

            if (unique.Add(r.transform))
            {
                centerSum += r.bounds.center;
                centerCount++;
            }
        }

        foreach (var t in unique)
            dest.Add(t);

        // Child dulu baru parent, supaya renderer kecil yang nested tetap sempat
        // jadi debris terpisah sebelum parent dilepas.
        dest.Sort((a, b) => GetDepth(b).CompareTo(GetDepth(a)));

        return centerCount > 0 ? centerSum / centerCount : transform.position;
    }

    private static int GetDepth(Transform t)
    {
        int depth = 0;
        Transform p = t;
        while (p != null)
        {
            depth++;
            p = p.parent;
        }
        return depth;
    }

    private bool LaunchDetachedPart(
        Transform part,
        Vector3 moduleCenter,
        Vector3 inheritedVelocity)
    {
        Renderer partRenderer = part.GetComponent<Renderer>();
        Vector3 partCenter = partRenderer != null ? partRenderer.bounds.center : part.position;

        part.SetParent(null, true);
        SetLayerRecursively(part.gameObject, 0);

        HitboxProxy[] proxies = part.GetComponentsInChildren<HitboxProxy>(true);
        for (int i = 0; i < proxies.Length; i++)
        {
            HitboxProxy proxy = proxies[i];
            if (proxy == null) continue;
            proxy.statsManager = null;
            proxy.moduleComponent = null;
            proxy.wheelHealth = null;
            proxy.criticalPart = null;
            proxy.simpleTarget = null;
            proxy.enabled = false;
        }

        // Bersihkan Rigidbody sisa di child non-part agar tidak bentrok dengan Rigidbody utama part.
        Rigidbody[] childRbs = part.GetComponentsInChildren<Rigidbody>(true);
        for (int i = 0; i < childRbs.Length; i++)
        {
            Rigidbody childRb = childRbs[i];
            if (childRb != null && childRb.transform != part)
                Destroy(childRb);
        }

        // Hapus semua collider agar remahan langsung jatuh menembus tanah tanpa tabrakan / melontarkan mobil.
        Collider[] colliders = part.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
        {
            Collider col = colliders[i];
            if (col == null) continue;
            col.enabled = false;
            Destroy(col);
        }

        Rigidbody rb = part.GetComponent<Rigidbody>();
        if (rb == null)
            rb = part.gameObject.AddComponent<Rigidbody>();

        rb.isKinematic = false;
        rb.detectCollisions = false;
        rb.useGravity = true;
        rb.constraints = RigidbodyConstraints.None;
        rb.interpolation = RigidbodyInterpolation.None;
        rb.collisionDetectionMode = CollisionDetectionMode.Discrete;
        rb.drag = 0.05f;
        rb.angularDrag = 0.05f;
        rb.velocity = inheritedVelocity;
        rb.angularVelocity = Vector3.zero;

        Vector3 radialDir = partCenter - moduleCenter;
        Vector3 launchDir = radialDir.sqrMagnitude > 0.0001f
            ? (radialDir.normalized * 0.65f + Random.onUnitSphere * 0.65f)
            : Random.onUnitSphere;
        launchDir.y = Mathf.Abs(launchDir.y) + debrisUpwardBias;
        if (launchDir.sqrMagnitude < 0.0001f)
            launchDir = Vector3.up;
        launchDir.Normalize();

        float launchSpeed = Mathf.Max(0f, debrisLaunchSpeed) * Random.Range(0.75f, 1.25f);
        rb.AddForce(launchDir * launchSpeed, ForceMode.VelocityChange);
        if (debrisRandomTorque > 0f)
            rb.AddTorque(Random.onUnitSphere * debrisRandomTorque, ForceMode.VelocityChange);

        if (debrisLifetime > 0f)
            Destroy(part.gameObject, debrisLifetime);

        return true;
    }

    private static void SetLayerRecursively(GameObject obj, int layer)
    {
        if (obj == null) return;
        obj.layer = layer;
        Transform t = obj.transform;
        for (int i = 0; i < t.childCount; i++)
            SetLayerRecursively(t.GetChild(i).gameObject, layer);
    }

    private static void SpawnExplosionVisuals(ModuleTemplate template, Vector3 pos, float radiusMeters)
    {
        // VFX terpusat: skala seragam untuk semua ledakan + fallback despawn 1 menit
        // supaya VFX dari ObjectPool tidak bocor saat explosionVFXDespawnTime = 0.
        if (template.explosionVFXPrefab != null)
        {
            ExplosionVFX.Spawn(
                template.explosionVFXPrefab,
                pos,
                Quaternion.identity,
                radiusMeters,
                template.explosionVFXDespawnTime);
        }

        if (template.explosionSFX != null)
            AudioPool.PlayClipAtPoint(template.explosionSFX, pos, 1f, Random.Range(0.92f, 1.08f), 1f, 150f);
    }

    private void Explode(ModuleTemplate template)
    {
        Vector3 pos = transform.position;
        float radiusMeters = template.ResolvedExplosionRadiusMeters;

        SpawnExplosionVisuals(template, pos, radiusMeters);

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
