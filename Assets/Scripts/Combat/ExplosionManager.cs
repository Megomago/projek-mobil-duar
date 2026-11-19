using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Ringkasan hasil SATU ledakan (tidak termasuk ledakan berantai turunannya).
/// </summary>
public struct ExplosionResult
{
    /// <summary>Jumlah target unik yang benar-benar menerima damage efektif &gt; 0.</summary>
    public int hitCount;

    /// <summary>Total damage efektif (setelah armor + clamp sisa HP target).</summary>
    public float totalDamageDealt;

    /// <summary>True jika ada target yang hancur karena ledakan ini.</summary>
    public bool anyDestroyed;

    /// <summary>Kendaraan dengan akumulasi damage efektif terbesar (null jika tidak ada).</summary>
    public VehicleStatsManager primaryHitVehicle;
}

public static class ExplosionManager
{
    // ── Konstanta ────────────────────────────────────────────────────────────
    // Buffer overlap harus muat semua collider dalam radius C4 (35 m) yang bisa
    // berisi beberapa kendaraan (masing-masing puluhan collider) + props. Kalau
    // penuh, sebagian target (mis. modul mobil kedua) tidak pernah ikut diproses.
    private const int MaxOverlapColliders = 512;
    private const int MaxChainExplosions = 64;
    private const int MaxQueuedExplosions = 256;

    // Armor menyerap blast sebagai persentase terhadap besarnya tekanan ledakan.
    // Makin besar damage mentah, makin kecil porsi yang bisa ditahan pelat baja.
    private const float BlastArmorScale = 0.15f;

    // Kurva rasio PEN/armor (kontinu & monotonik):
    //   ratio 0.0 → 10% (spalling minimum)
    //   ratio 0.5 → 40%
    //   ratio 1.0 → 100%
    //   ratio >1  → bonus hingga +50%
    private const float MinPenFactor = 0.10f;
    private const float MidPenFactor = 0.40f;
    private const float MaxPenBonus = 0.50f;

    private const float WarningThrottleSeconds = 5f;

    /// <summary>
    /// Mask default untuk ledakan yang tidak punya LayerMask sendiri (modul / critical part).
    /// Caller yang mengirim LayerMask 0 akan otomatis memakai mask ini.
    /// </summary>
    public static readonly LayerMask DefaultHitMask = ~0;

    // ── Buffer Zero-GC ───────────────────────────────────────────────────────
    private static Collider[] _overlapCache = new Collider[MaxOverlapColliders];

    private static readonly List<PlacedModule> _tempSnapshot = new List<PlacedModule>();
    private static readonly List<Collider> _tempColliders = new List<Collider>();
    private static readonly HashSet<PlacedModule> _damagedModulesCache = new HashSet<PlacedModule>();
    // Dedupe lapis kedua: satu modul bisa punya beberapa collider, dan jalur grid
    // (installedModules) maupun jalur world (HitboxProxy) bisa menunjuk komponen
    // yang sama. Tanpa ini damage bisa dihitung dua kali.
    private static readonly HashSet<VehicleModuleComponent> _damagedModuleComponents = new HashSet<VehicleModuleComponent>();
    private static readonly HashSet<WheelHealth> _damagedWheels = new HashSet<WheelHealth>();
    private static readonly HashSet<VehicleCriticalPart> _damagedCriticalParts = new HashSet<VehicleCriticalPart>();
    private static readonly HashSet<SimpleTarget> _damagedSimpleTargets = new HashSet<SimpleTarget>();
    private static readonly HashSet<Rigidbody> _uniqueRigidbodies = new HashSet<Rigidbody>();

    private struct VehicleDamageEntry
    {
        public VehicleStatsManager vehicle;
        public float damage;
    }

    private static readonly List<VehicleDamageEntry> _vehicleDamage = new List<VehicleDamageEntry>(8);

    // ── Re-entrancy guard (ledakan berantai) ─────────────────────────────────
    private struct PendingExplosion
    {
        public Vector3 point;
        public float radius;
        public float maxDamage;
        public float maxForce;
        public VehicleStatsManager targetVehicle;
        public LayerMask hitMask;
        public VehicleStatsManager ownerVehicle;
        public float penetration;
        public float upwardsModifier;
        public VehicleStatsManager sourceVehicle;
    }

    private static readonly Queue<PendingExplosion> _pendingExplosions = new Queue<PendingExplosion>();
    private static bool _isDetonating;

    private static float _nextOverflowWarningTime;
    private static float _nextQueueWarningTime;

    /// <summary>
    /// Reset seluruh state static saat masuk Play Mode. Penting kalau opsi
    /// "Enter Play Mode Options" mematikan domain reload: queue/flag bisa
    /// tertinggal dari sesi sebelumnya.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        _isDetonating = false;
        _pendingExplosions.Clear();
        _nextOverflowWarningTime = 0f;
        _nextQueueWarningTime = 0f;
        ClearDamageCaches();
        ClearScratchBuffers();

        if (_overlapCache == null || _overlapCache.Length != MaxOverlapColliders)
            _overlapCache = new Collider[MaxOverlapColliders];
    }

    // ── Damage ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Menghitung damage ledakan setelah mitigasi armor.
    /// Kurva PEN/armor kontinu dan monotonik: pen = 0 TIDAK boleh lebih sakit
    /// daripada pen &gt; 0 (dulu bug: pen 0 melewati seluruh blok penalti).
    /// </summary>
    public static float CalculateExplosionDamage(float rawDamage, float armor, float pen = 0f)
    {
        if (rawDamage <= 0f) return 0f;
        if (armor <= 0f) return rawDamage;

        float ratio = Mathf.Max(0f, pen) / armor;
        float penFactor;

        if (ratio <= 0.5f)
        {
            // Spalling minimum 10% → naik halus ke 40% di ratio 0.5.
            penFactor = Mathf.Lerp(MinPenFactor, MidPenFactor, ratio / 0.5f);
        }
        else if (ratio <= 1f)
        {
            // Penetrasi parsial: 40% → 100% di ratio 1.0 (tanpa lonjakan).
            penFactor = Mathf.Lerp(MidPenFactor, 1f, (ratio - 0.5f) / 0.5f);
        }
        else
        {
            // Menembus armor: damage penuh + bonus maksimum +50%.
            penFactor = 1f + Mathf.Clamp(ratio - 1f, 0f, MaxPenBonus);
        }

        // Mitigasi armor berbasis tekanan: armor / (armor + rawDamage * 0.15).
        float mitigation = armor / (armor + rawDamage * BlastArmorScale);
        return rawDamage * penFactor * Mathf.Clamp01(1f - mitigation);
    }

    /// <summary>
    /// Kurva falloff ledakan tunggal (linear). Jarak selalu Euclidean.
    /// </summary>
    private static float CalculateBlastDamage(float distance, float radius, float maxDamage)
    {
        if (radius <= 0f || distance > radius) return 0f;
        return maxDamage * Mathf.Clamp01(1f - (distance / radius));
    }

    // ── Detonate ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Memicu ledakan. Aman terhadap re-entrancy: kalau dipanggil dari dalam
    /// TakeDamage (ledakan berantai), ledakan baru diantrekan dan diproses
    /// berurutan setelah loop saat ini selesai.
    /// </summary>
    /// <param name="ownerVehicle">Kendaraan yang TIDAK boleh menerima damage (penembak).</param>
    /// <param name="sourceVehicle">
    /// Kendaraan asal ledakan. Hanya dipakai untuk mengecualikan collider-nya sendiri
    /// dari occlusion Linecast (blast yang lahir di dalam bodi tetap bisa keluar),
    /// TIDAK men-skip damage ke kendaraan tersebut.
    /// </param>
    public static ExplosionResult Detonate(
        Vector3 point,
        float radius,
        float maxDamage,
        float maxForce,
        VehicleStatsManager targetVehicle,
        LayerMask hitMask,
        VehicleStatsManager ownerVehicle = null,
        float penetration = 0f,
        float upwardsModifier = 1f,
        VehicleStatsManager sourceVehicle = null
    )
    {
        PendingExplosion pending = new PendingExplosion
        {
            point = point,
            radius = Mathf.Max(0f, radius),
            maxDamage = Mathf.Max(0f, maxDamage),
            maxForce = Mathf.Max(0f, maxForce),
            targetVehicle = targetVehicle,
            hitMask = hitMask.value == 0 ? DefaultHitMask : hitMask,
            ownerVehicle = ownerVehicle,
            penetration = penetration,
            upwardsModifier = upwardsModifier,
            sourceVehicle = sourceVehicle
        };

        // Re-entrant: antrekan, jangan sentuh buffer yang sedang dipakai.
        if (_isDetonating)
        {
            if (_pendingExplosions.Count >= MaxQueuedExplosions)
            {
                WarnThrottled(ref _nextQueueWarningTime,
                    $"[ExplosionManager] Queue ledakan penuh ({MaxQueuedExplosions}); ledakan dibuang untuk mencegah loop tak terbatas.");
                return default;
            }

            _pendingExplosions.Enqueue(pending);
            return default;
        }

        _isDetonating = true;
        ExplosionResult primaryResult;

        try
        {
            primaryResult = ProcessExplosion(pending);

            int processed = 1;
            while (_pendingExplosions.Count > 0)
            {
                if (processed >= MaxChainExplosions)
                {
                    int dropped = _pendingExplosions.Count;
                    _pendingExplosions.Clear();
                    Debug.LogWarning($"[ExplosionManager] Chain explosion melewati batas {MaxChainExplosions}; {dropped} ledakan dibatalkan.");
                    break;
                }

                ProcessExplosion(_pendingExplosions.Dequeue());
                processed++;
            }
        }
        finally
        {
            // Selalu bersihkan, termasuk kalau ada exception di tengah chain.
            _pendingExplosions.Clear();
            _isDetonating = false;
            ClearDamageCaches();
            ClearScratchBuffers();
        }

        return primaryResult;
    }

    private static ExplosionResult ProcessExplosion(PendingExplosion e)
    {
        ExplosionResult result = default;
        ClearDamageCaches();

        int count = Physics.OverlapSphereNonAlloc(
            e.point, e.radius, _overlapCache, e.hitMask, QueryTriggerInteraction.Collide);

        if (count >= _overlapCache.Length)
        {
            WarnThrottled(ref _nextOverflowWarningTime,
                $"[ExplosionManager] OverlapSphereNonAlloc menyentuh batas buffer {_overlapCache.Length} collider di {e.point}. Sebagian target mungkin terlewat.");
        }

        // Auto-detect target vehicle jika null (misal roket meledak di tanah/near-miss).
        VehicleStatsManager targetVehicle = e.targetVehicle;
        if (targetVehicle == null)
            targetVehicle = FindClosestVehicle(e.point, count, e.ownerVehicle);

        // 1. Grid propagation — damage modul internal via jarak Euclidean & air shockwave.
        if (targetVehicle != null)
            PropagateGridExplosion(ref result, targetVehicle, e);

        // 2. World overlap — non-modul & modul kendaraan sekunder.
        ApplyWorldDamage(ref result, count, targetVehicle, e);

        // 3. Explosion force ke semua Rigidbody unik di radius.
        ApplyForce(count, e);

        FinalizePrimaryVehicle(ref result);
        return result;
    }

    // ── Grid propagation ─────────────────────────────────────────────────────

    private static void PropagateGridExplosion(ref ExplosionResult result, VehicleStatsManager mgr, PendingExplosion e)
    {
        if (mgr == null || mgr.installedModules.Count == 0) return;

        // Snapshot dulu — damage bisa memicu uninstall/ledakan berantai yang
        // memodifikasi installedModules di tengah iterasi.
        _tempSnapshot.Clear();
        _tempSnapshot.AddRange(mgr.installedModules);

        int snapshotCount = _tempSnapshot.Count;
        for (int i = 0; i < snapshotCount; i++)
        {
            PlacedModule mod = _tempSnapshot[i];
            if (mod == null || mod.moduleTemplate == null) continue;

            // Modul bisa sudah di-uninstall oleh ledakan sebelumnya.
            if (!mgr.installedModules.Contains(mod)) continue;

            float distance = GetClosestModuleDistance(mod, e.point, out Vector3 closestPoint, out Collider closestCollider);
            if (distance > e.radius) continue;

            float rawDamage = CalculateBlastDamage(distance, e.radius, e.maxDamage);
            if (rawDamage <= 0f) continue;

            if (!_damagedModulesCache.Add(mod)) continue;

            // Occlusion per-modul: modul di balik tembok tidak ikut kena,
            // modul yang terekspos tetap kena walau kendaraannya setengah terlindung.
            if (IsOccluded(e.point, closestPoint, closestCollider, mgr, e.sourceVehicle, e.hitMask))
                continue;

            float actualDamage = CalculateExplosionDamage(rawDamage, mod.moduleTemplate.armor, e.penetration);
            float applied = ApplyModuleDamage(mod, mgr, actualDamage, out bool destroyed);
            RegisterDamage(ref result, mgr, applied, destroyed);
        }
    }

    /// <summary>
    /// Jarak Euclidean terdekat dari titik ledakan ke salah satu collider modul,
    /// sekaligus mengembalikan titik & collider terdekat untuk uji occlusion.
    /// </summary>
    private static float GetClosestModuleDistance(
        PlacedModule mod, Vector3 point, out Vector3 closestPoint, out Collider closestCollider)
    {
        closestCollider = null;

        if (mod.spawnedPrefab == null)
        {
            closestPoint = point;
            return float.MaxValue;
        }

        closestPoint = mod.spawnedPrefab.transform.position;

        _tempColliders.Clear();
        mod.spawnedPrefab.GetComponentsInChildren(true, _tempColliders);

        float closest = float.MaxValue;
        for (int i = 0; i < _tempColliders.Count; i++)
        {
            Collider col = _tempColliders[i];
            if (!IsColliderUsable(col)) continue;

            Vector3 candidate = GetSafeClosestPoint(col, point);
            float d = Vector3.Distance(point, candidate);
            if (d < closest)
            {
                closest = d;
                closestPoint = candidate;
                closestCollider = col;
            }
        }

        // Fallback modul tanpa collider aktif: pakai pivot prefab.
        if (closest == float.MaxValue)
            closest = Vector3.Distance(point, closestPoint);

        return closest;
    }

    private static float ApplyModuleDamage(
        PlacedModule mod, VehicleStatsManager mgr, float damage, out bool destroyed)
    {
        destroyed = false;
        if (mod == null || damage <= 0f) return 0f;

        VehicleModuleComponent comp = mod.spawnedPrefab != null
            ? mod.spawnedPrefab.GetComponent<VehicleModuleComponent>()
            : null;
        if (comp == null && mod.spawnedPrefab != null)
            comp = mod.spawnedPrefab.GetComponentInChildren<VehicleModuleComponent>(true);

        if (comp != null)
            return ApplyModuleComponentDamage(comp, damage, out destroyed);

        float before = mod.currentHealth;
        mod.currentHealth = Mathf.Max(0f, before - damage);
        destroyed = before > 0f && mod.currentHealth <= 0f;

        // Modul tanpa VehicleModuleComponent: samakan perilaku dengan jalur komponen
        // (modul volatile meledak lalu lepas dari grid) supaya tidak jadi "zombie"
        // HP 0 yang tetap menempel dan tidak pernah meledak.
        if (destroyed)
        {
            if (mod.moduleTemplate != null && mod.moduleTemplate.volatileExplosive)
            {
                Vector3 pos = mod.spawnedPrefab != null
                    ? mod.spawnedPrefab.transform.position
                    : mgr != null ? mgr.transform.position : Vector3.zero;

                // Re-entrant → otomatis masuk queue, aman dipanggil dari dalam loop.
                Detonate(
                    pos,
                    mod.moduleTemplate.ResolvedExplosionRadiusMeters,
                    mod.moduleTemplate.explosionDamage,
                    0f,
                    mgr,
                    DefaultHitMask,
                    null,
                    mod.moduleTemplate.explosionPenetration,
                    1f,
                    mgr);
            }

            if (mgr != null)
                mgr.UninstallModule(mod);
        }

        return Mathf.Clamp(before - mod.currentHealth, 0f, damage);
    }

    /// <summary>
    /// Damage langsung ke komponen modul (dipakai jalur grid maupun fallback world).
    /// Dedupe per komponen supaya modul multi-collider / yang tersentuh dua jalur
    /// tidak menerima damage dobel dalam satu ledakan.
    /// </summary>
    private static float ApplyModuleComponentDamage(
        VehicleModuleComponent comp, float damage, out bool destroyed)
    {
        destroyed = false;
        if (comp == null || damage <= 0f) return 0f;
        if (!_damagedModuleComponents.Add(comp)) return 0f;

        bool wasDestroyed = comp.isDestroyed;
        float applied = comp.TakeDamage(damage);
        destroyed = !wasDestroyed && comp.isDestroyed;
        return applied;
    }

    // ── World pass ───────────────────────────────────────────────────────────

    private static void ApplyWorldDamage(
        ref ExplosionResult result, int count, VehicleStatsManager targetVehicle, PendingExplosion e)
    {
        for (int i = 0; i < count; i++)
        {
            Collider col = _overlapCache[i];
            if (!IsColliderUsable(col)) continue;

            // HitboxProxy lookup — flat GetComponent, zero hierarchy traversal.
            HitboxProxy proxy = col.GetComponent<HitboxProxy>();
            VehicleStatsManager colVehicle = ResolveVehicle(col, proxy);

            // Skip kendaraan penembak (self-damage prevention).
            if (colVehicle != null && e.ownerVehicle != null && colVehicle == e.ownerVehicle)
                continue;

            // Skip modul dari targetVehicle (sudah di-handle grid propagation).
            if (targetVehicle != null && colVehicle != null && colVehicle == targetVehicle
                && targetVehicle.moduleColliderMap.ContainsKey(col))
                continue;

            WheelHealth wheel = proxy != null ? proxy.wheelHealth : col.GetComponentInParent<WheelHealth>();
            VehicleCriticalPart critPart = proxy != null ? proxy.criticalPart : col.GetComponentInParent<VehicleCriticalPart>();
            SimpleTarget simpleTarget = proxy != null ? proxy.simpleTarget : col.GetComponentInParent<SimpleTarget>();

            // Bukan kendaraan / target yang bisa dirusak — skip.
            if (proxy == null && colVehicle == null && simpleTarget == null) continue;

            Vector3 targetPoint = GetSafeClosestPoint(col, e.point);
            float distance = Vector3.Distance(e.point, targetPoint);
            if (distance > e.radius) continue;

            // Occlusion per-target, termasuk untuk targetVehicle (dulu grid pass
            // menembus tembok). Bandingkan kendaraan, bukan transform.root.
            if (IsOccluded(e.point, targetPoint, col, colVehicle, e.sourceVehicle, e.hitMask))
                continue;

            float rawDamage = CalculateBlastDamage(distance, e.radius, e.maxDamage);
            if (rawDamage <= 0f) continue;

            // Modul pada kendaraan sekunder (atau saat targetVehicle null).
            if (colVehicle != null && colVehicle.moduleColliderMap.TryGetValue(col, out PlacedModule placedMod))
            {
                if (placedMod != null && placedMod.moduleTemplate != null && _damagedModulesCache.Add(placedMod))
                {
                    float modDamage = CalculateExplosionDamage(rawDamage, placedMod.moduleTemplate.armor, e.penetration);
                    float applied = ApplyModuleDamage(placedMod, colVehicle, modDamage, out bool destroyed);
                    RegisterDamage(ref result, colVehicle, applied, destroyed);
                }
                continue;
            }

            // Fallback: modul yang tidak terdaftar di moduleColliderMap (mis. prefab
            // "baked" yang map-nya belum terbangun, atau modul di luar grid) tetap
            // harus bisa kena blast. Tanpa ini modul diam-diam kebal ledakan —
            // mobil hanya terdorong force, tetapi tidak menerima damage.
            VehicleModuleComponent moduleComp = proxy != null
                ? proxy.moduleComponent
                : col.GetComponentInParent<VehicleModuleComponent>();

            if (moduleComp != null)
            {
                PlacedModule modData = moduleComp.placedModuleData;
                ModuleTemplate modTpl = modData != null && modData.moduleTemplate != null
                    ? modData.moduleTemplate
                    : moduleComp.moduleTemplate;

                if (modTpl != null)
                {
                    float modDamage = CalculateExplosionDamage(rawDamage, modTpl.armor, e.penetration);
                    float applied = ApplyModuleComponentDamage(moduleComp, modDamage, out bool destroyed);
                    RegisterDamage(ref result, colVehicle, applied, destroyed);
                }

                continue;
            }

            // Wheel (mitigasi armor roda) — dedupe multi-collider.
            if (wheel != null)
            {
                if (!_damagedWheels.Add(wheel)) continue;

                float wheelDamage = CalculateExplosionDamage(rawDamage, wheel.armor, e.penetration);
                bool wasDestroyed = wheel.isDestroyed;
                float applied = wheel.TakeDamage(wheelDamage);
                RegisterDamage(ref result, colVehicle, applied, !wasDestroyed && wheel.isDestroyed);
                continue;
            }

            // Critical part (engine, fuel tank, dll) — dedupe multi-collider.
            if (critPart != null)
            {
                if (!_damagedCriticalParts.Add(critPart)) continue;

                float critDamage = CalculateExplosionDamage(rawDamage, critPart.armor, e.penetration);
                float before = critPart.currentHealth;
                float applied = critPart.TakeDamage(critDamage);
                RegisterDamage(ref result, colVehicle, applied, before > 0f && critPart.currentHealth <= 0f);
                continue;
            }

            // SimpleTarget (test dummy, environment) — dedupe multi-collider.
            if (simpleTarget != null)
            {
                if (!_damagedSimpleTargets.Add(simpleTarget)) continue;

                // Explosion bypass OptFormula: pen kinetik tidak relevan untuk blast.
                float simpleDamage = CalculateExplosionDamage(rawDamage, simpleTarget.defense, e.penetration);
                float before = simpleTarget.currentHealth;
                float applied = simpleTarget.TakeExplosionDamage(simpleDamage);
                RegisterDamage(ref result, colVehicle, applied, before > 0f && simpleTarget.currentHealth <= 0f);
            }
        }
    }

    private static void ApplyForce(int count, PendingExplosion e)
    {
        if (e.maxForce <= 0f) return;

        _uniqueRigidbodies.Clear();
        for (int i = 0; i < count; i++)
        {
            Collider col = _overlapCache[i];
            if (col == null || col.attachedRigidbody == null) continue;

            if (_uniqueRigidbodies.Add(col.attachedRigidbody))
                col.attachedRigidbody.AddExplosionForce(
                    e.maxForce, e.point, e.radius, e.upwardsModifier, ForceMode.Impulse);
        }
    }

    // ── Hasil / akuntansi ────────────────────────────────────────────────────

    private static void RegisterDamage(
        ref ExplosionResult result, VehicleStatsManager vehicle, float appliedDamage, bool destroyed)
    {
        if (appliedDamage > 0f)
        {
            result.hitCount++;
            result.totalDamageDealt += appliedDamage;
            AccumulateVehicleDamage(vehicle, appliedDamage);
        }

        if (destroyed)
            result.anyDestroyed = true;
    }

    private static void AccumulateVehicleDamage(VehicleStatsManager vehicle, float damage)
    {
        if (vehicle == null) return;

        for (int i = 0; i < _vehicleDamage.Count; i++)
        {
            if (_vehicleDamage[i].vehicle == vehicle)
            {
                VehicleDamageEntry entry = _vehicleDamage[i];
                entry.damage += damage;
                _vehicleDamage[i] = entry;
                return;
            }
        }

        _vehicleDamage.Add(new VehicleDamageEntry { vehicle = vehicle, damage = damage });
    }

    private static void FinalizePrimaryVehicle(ref ExplosionResult result)
    {
        float best = 0f;
        for (int i = 0; i < _vehicleDamage.Count; i++)
        {
            VehicleDamageEntry entry = _vehicleDamage[i];
            if (entry.vehicle == null || entry.damage <= best) continue;

            best = entry.damage;
            result.primaryHitVehicle = entry.vehicle;
        }
    }

    // ── Helper collider / occlusion ──────────────────────────────────────────

    private static bool IsColliderUsable(Collider col)
    {
        // GetComponentsInChildren(true, ...) menyertakan GameObject nonaktif;
        // collider di hierarchy nonaktif tidak boleh ikut dihitung (ClosestPoint
        // pada collider disabled mengembalikan input position → jarak 0).
        return col != null && col.enabled && col.gameObject.activeInHierarchy;
    }

    private static Vector3 GetSafeClosestPoint(Collider col, Vector3 point)
    {
        // ClosestPoint hanya valid untuk Box/Sphere/Capsule/convex Mesh.
        if (col is BoxCollider || col is SphereCollider || col is CapsuleCollider)
            return col.ClosestPoint(point);

        if (col is MeshCollider mesh && mesh.convex)
            return col.ClosestPoint(point);

        // Non-convex MeshCollider, WheelCollider, TerrainCollider, dll.
        return col.bounds.ClosestPoint(point);
    }

    private static VehicleStatsManager ResolveVehicle(Collider col)
    {
        if (col == null) return null;
        return ResolveVehicle(col, col.GetComponent<HitboxProxy>());
    }

    private static VehicleStatsManager ResolveVehicle(Collider col, HitboxProxy proxy)
    {
        if (proxy != null && proxy.statsManager != null)
            return proxy.statsManager;

        return col != null ? col.GetComponentInParent<VehicleStatsManager>() : null;
    }

    /// <summary>
    /// True jika garis dari titik ledakan ke target terhalang objek luar.
    /// Collider milik kendaraan target maupun kendaraan asal (sourceVehicle)
    /// dianggap TIDAK memblokir — hanya tembok/prop/kendaraan lain.
    /// </summary>
    private static bool IsOccluded(
        Vector3 origin,
        Vector3 target,
        Collider targetCollider,
        VehicleStatsManager targetVehicle,
        VehicleStatsManager sourceVehicle,
        LayerMask hitMask)
    {
        if ((target - origin).sqrMagnitude <= 0.0001f) return false;

        if (!Physics.Linecast(origin, target, out RaycastHit hit, hitMask, QueryTriggerInteraction.Collide))
            return false;

        if (targetCollider != null && hit.collider == targetCollider)
            return false;

        VehicleStatsManager blockerVehicle = ResolveVehicle(hit.collider);
        if (blockerVehicle != null && (blockerVehicle == targetVehicle || blockerVehicle == sourceVehicle))
            return false;

        return true;
    }

    private static VehicleStatsManager FindClosestVehicle(Vector3 point, int count, VehicleStatsManager ownerVehicle)
    {
        VehicleStatsManager closestVehicle = null;
        float closestDist = float.MaxValue;

        for (int i = 0; i < count; i++)
        {
            Collider c = _overlapCache[i];
            if (!IsColliderUsable(c)) continue;

            VehicleStatsManager v = ResolveVehicle(c);
            if (v == null || (ownerVehicle != null && v == ownerVehicle)) continue;

            float d = Vector3.Distance(point, GetSafeClosestPoint(c, point));
            if (d < closestDist)
            {
                closestDist = d;
                closestVehicle = v;
            }
        }

        return closestVehicle;
    }

    // ── Utilitas ─────────────────────────────────────────────────────────────

    private static void ClearDamageCaches()
    {
        _damagedModulesCache.Clear();
        _damagedModuleComponents.Clear();
        _damagedWheels.Clear();
        _damagedCriticalParts.Clear();
        _damagedSimpleTargets.Clear();
        _uniqueRigidbodies.Clear();
        _vehicleDamage.Clear();
    }

    private static void ClearScratchBuffers()
    {
        _tempSnapshot.Clear();
        _tempColliders.Clear();
    }

    private static void WarnThrottled(ref float nextWarningTime, string message)
    {
        if (Time.unscaledTime < nextWarningTime) return;

        nextWarningTime = Time.unscaledTime + WarningThrottleSeconds;
        Debug.LogWarning(message);
    }
}
