using System.Collections.Generic;
using UnityEngine;
using Weapons;

[System.Serializable]
public class GridZone
{
    [Tooltip("Nama unik zona ini (misal: 'Roof', 'Hood'). JANGAN ADA YANG SAMA!")]
    public string zoneName = "NewZone";

    [Tooltip("Titik awal grid zona ini")]
    public Transform origin;

    [Tooltip("Kapasitas grid zona ini (X, Y)")]
    public Vector2Int capacity = new Vector2Int(4, 4);

    [Tooltip("Ukuran 1 cell di zona ini")]
    public float cellSize = 0.25f;

    [Tooltip("Centang jika zona ini terkena angin (luar sasis)")]
    public bool affectDrag = true;

    [Tooltip("Zona INTERNAL (dalam bodi). Cuma modul yang centang Can Internal boleh masuk. Otomatis bebas drag.")]
    public bool isInternalGrid = false;
}

[System.Serializable]
public class PlacedModule
{
    public ModuleTemplate moduleTemplate;
    public string zoneName;

    [Tooltip("Posisi koordinat X, Y di grid")]
    public Vector2Int gridPosition;

    [Tooltip("Rotasi modul dalam derajat (0, 90, 180, 270)")]
    public int rotationAngle;

    [HideInInspector]
    public float currentHealth;

    [HideInInspector]
    public GameObject spawnedPrefab;

    [HideInInspector]
    public float currentAmmoPoint;

    [Tooltip("True = nilai currentAmmoPoint berasal dari file save (termasuk 0 = kosong). " +
             "Jangan di-refill otomatis saat Start.")]
    [HideInInspector]
    public bool ammoLoadedFromSave;

    public PlacedModule(ModuleTemplate template, string zone, Vector2Int position, int angle)
    {
        moduleTemplate = template;
        zoneName = zone;
        gridPosition = position;
        rotationAngle = angle;
        if (template != null)
        {
            currentHealth = template.maxHealth;
            currentAmmoPoint = template.ammoPoint;
        }
    }
}

[System.Serializable]
public class ModulePresetEntry
{
    public ModuleTemplate template;
    public string zoneName;
    public Vector2Int gridPosition;
    public int rotationAngle;
}

public class VehicleGridSystem : MonoBehaviour
{
    [Header("Modular Grid Setup")]
    [Tooltip("Daftar semua zona grid di kendaraan ini (Atap, Kap, dll)")]
    public List<GridZone> gridZones = new List<GridZone>();

    [Header("Default Module Presets (auto-install jika gak ada save)")]
    public List<ModulePresetEntry> defaultModulePresets = new List<ModulePresetEntry>();

    [Header("Installed Modules")]
    public List<PlacedModule> installedModules = new List<PlacedModule>();

    [HideInInspector]
    public Dictionary<Collider, PlacedModule> moduleColliderMap = new Dictionary<Collider, PlacedModule>();

    private VehicleStatsManager _statsManager;

    // Cache collection untuk IsAreaFree — zero allocation di grid edit
    private readonly List<Vector2Int> _tempBaseCellsA = new List<Vector2Int>();
    private readonly List<Vector2Int> _tempBaseCellsB = new List<Vector2Int>();
    private readonly List<Vector2Int> _tempClearanceCellsA = new List<Vector2Int>();
    private readonly List<Vector2Int> _tempClearanceCellsB = new List<Vector2Int>();
    private readonly HashSet<Vector2Int> _tempBaseSetA = new HashSet<Vector2Int>();
    private readonly HashSet<Vector2Int> _tempClearanceSetA = new HashSet<Vector2Int>();

    void Awake()
    {
        _statsManager = GetComponent<VehicleStatsManager>();
        ValidateZones();
    }

    private void OnValidate()
    {
        ValidateZones();
    }

    /// <summary>
    /// Validasi zona: nama duplikat = FATAL (install nyasar ke zona pertama + warna grid ketuker).
    /// Dipanggil di editor (langsung protes pas rename) + saat Play.
    /// </summary>
    public void ValidateZones()
    {
        if (gridZones == null) return;
        var seen = new System.Collections.Generic.HashSet<string>();
        for (int i = 0; i < gridZones.Count; i++)
        {
            var z = gridZones[i];
            if (z == null)
            {
                Debug.LogError($"[VehicleGridSystem] {name}: GridZone index {i} null! Hapus entry kosongnya.");
                continue;
            }
            if (string.IsNullOrEmpty(z.zoneName))
            {
                Debug.LogError($"[VehicleGridSystem] {name}: GridZone index {i} namanya kosong! Isi nama unik.");
                continue;
            }
            if (!seen.Add(z.zoneName))
            {
                Debug.LogError($"[VehicleGridSystem] {name}: NAMA ZONA KEMBAR '{z.zoneName}'! Tiap zona wajib unik — kalau kembar, modul nyasar ke zona pertama + grid merah ketuker zona. Rename salah satunya.");
            }
            if (z.origin == null)
                Debug.LogError($"[VehicleGridSystem] {name}: Zona '{z.zoneName}' origin-nya null! Modul zona ini bakal gagal install.");
            if (z.capacity.x <= 0 || z.capacity.y <= 0)
                Debug.LogError($"[VehicleGridSystem] {name}: Zona '{z.zoneName}' capacity {z.capacity} invalid! Minimal 1x1.");
        }
    }

    void Start()
    {
        // Priority 1: presets (kalau sudah ada, skip)
        if (defaultModulePresets.Count > 0 && installedModules.Count == 0)
        {
            InstallDefaultPresets();
        }

        // Priority 2: baked prefab — scan hierarchy untuk modul anak
        if (installedModules.Count == 0)
        {
            RebuildColliderMapFromHierarchy();
        }
        else
        {
            // Prefab "baked" menyimpan installedModules langsung di asset, tetapi
            // moduleColliderMap (Dictionary) TIDAK ikut terserialisasi. Tanpa
            // registrasi ulang, ledakan dari kendaraan LAIN tidak menemukan modul
            // di kendaraan ini: mobil hanya terdorong force, damage modul = 0.
            RebindInstalledModules();
        }

        // Modul internal yang sudah terdaftar di list (mis. baked prefab) tetap
        // harus disembunyikan sampai X-ray aktif.
        RegisterInternalModules();
    }

    /// <summary>
    /// Bangun ulang data modul hasil bake: satukan instance PlacedModule antara
    /// grid dan komponen, lalu daftarkan semua collider ke moduleColliderMap.
    ///
    /// Kenapa perlu: moduleColliderMap adalah Dictionary runtime yang selalu kosong
    /// saat prefab di-instantiate. Prefab kendaraan boleh menyimpan installedModules
    /// di asset, jadi tanpa langkah ini:
    /// - lookup collider -> modul selalu miss (modul kebal ledakan kendaraan lain),
    /// - komponen memegang salinan PlacedModule sendiri (damage tidak tercatat di
    ///   grid dan UninstallModule tidak pernah jalan saat modul hancur).
    /// </summary>
    public void RebindInstalledModules()
    {
        if (installedModules == null) return;

        for (int i = 0; i < installedModules.Count; i++)
        {
            PlacedModule pm = installedModules[i];
            if (pm == null || pm.moduleTemplate == null || pm.spawnedPrefab == null) continue;

            VehicleModuleComponent modComp = pm.spawnedPrefab.GetComponent<VehicleModuleComponent>();
            if (modComp == null)
                modComp = pm.spawnedPrefab.GetComponentInChildren<VehicleModuleComponent>(true);
            if (modComp == null)
                modComp = pm.spawnedPrefab.AddComponent<VehicleModuleComponent>();

            // Satu instance PlacedModule untuk grid & komponen.
            modComp.Initialize(pm, _statsManager);

            Collider[] cols = pm.spawnedPrefab.GetComponentsInChildren<Collider>(true);
            for (int c = 0; c < cols.Length; c++)
            {
                Collider col = cols[c];
                if (col == null) continue;

                moduleColliderMap[col] = pm;

                HitboxProxy proxy = col.gameObject.GetComponent<HitboxProxy>();
                if (proxy == null)
                    proxy = col.gameObject.AddComponent<HitboxProxy>();
                proxy.moduleComponent = modComp;
                proxy.statsManager = _statsManager;
            }
        }

        if (_statsManager != null)
            _statsManager.MarkStatsDirty();
    }

    /// <summary>
    /// Daftarkan ulang semua modul internal yang ada di installedModules.
    /// Dipakai untuk prefab yang installedModules-nya sudah terisi (baked) sehingga
    /// RebuildColliderMapFromHierarchy tidak jalan saat Start.
    /// </summary>
    public void RegisterInternalModules()
    {
        if (installedModules == null || gridZones == null) return;

        foreach (var pm in installedModules)
        {
            if (pm == null) continue;

            GridZone zone = null;
            for (int i = 0; i < gridZones.Count; i++)
            {
                if (gridZones[i] != null && gridZones[i].zoneName == pm.zoneName)
                {
                    zone = gridZones[i];
                    break;
                }
            }

            InternalModuleVisibility.Register(pm, zone != null && zone.isInternalGrid);
        }
    }

    [ContextMenu("Install Default Presets")]
    public void InstallDefaultPresets()
    {
        foreach (var entry in defaultModulePresets)
        {
            if (entry.template == null) continue;
            InstallModule(entry.template, entry.zoneName, entry.gridPosition, entry.rotationAngle);
        }
        if (_statsManager != null)
            _statsManager.MarkStatsDirty();
    }

    [ContextMenu("Rebuild Module Collider Map From Hierarchy (Baked Prefab)")]
    public void RebuildColliderMapFromHierarchy()
    {
        bool anyFound = false;

        foreach (var zone in gridZones)
        {
            if (zone == null || zone.origin == null) continue;

            // Scan semua child di zone origin
            for (int i = 0; i < zone.origin.childCount; i++)
            {
                Transform child = zone.origin.GetChild(i);
                var modComp = child.GetComponent<VehicleModuleComponent>();
                if (modComp == null) continue;

                ModuleTemplate template = modComp.moduleTemplate != null ? modComp.moduleTemplate :
                    (modComp.placedModuleData != null ? modComp.placedModuleData.moduleTemplate : null);
                if (template == null) continue;

                PlacedModule pm = new PlacedModule(template, zone.zoneName, modComp.bakedGridPosition, modComp.bakedRotationAngle);
                pm.spawnedPrefab = child.gameObject;
                pm.currentHealth = template.maxHealth;

                // Baked prefab juga dikunci fisikanya (sama kayak hasil InstallModule)
                SanitizeInstalledModule(child.gameObject);

                // Register colliders
                Collider[] cols = child.GetComponentsInChildren<Collider>(true);
                foreach (var col in cols)
                {
                    moduleColliderMap[col] = pm;

                    HitboxProxy proxy = col.gameObject.GetComponent<HitboxProxy>();
                    if (proxy == null)
                        proxy = col.gameObject.AddComponent<HitboxProxy>();
                    proxy.moduleComponent = modComp;
                    proxy.statsManager = _statsManager;
                }

                modComp.Initialize(pm, _statsManager);
                installedModules.Add(pm);

                // Zona internal: sembunyikan dari render kecuali saat X-ray aktif.
                InternalModuleVisibility.Register(pm, zone.isInternalGrid);

                anyFound = true;
            }
        }

        if (anyFound && _statsManager != null)
            _statsManager.MarkStatsDirty();

        #if UNITY_EDITOR
        Debug.Log($"[VehicleGridSystem] Rebuild selesai: {installedModules.Count} modul didaftarkan dari hierarchy.");
        #endif
    }

    public void GetOccupiedCells(Vector2Int position, int width, int height, int angle, List<Vector2Int> dest)
    {
        dest.Clear();
        int effectiveWidth = (angle == 90 || angle == 270) ? height : width;
        int effectiveHeight = (angle == 90 || angle == 270) ? width : height;

        for (int x = 0; x < effectiveWidth; x++)
        {
            for (int y = 0; y < effectiveHeight; y++)
            {
                dest.Add(new Vector2Int(position.x + x, position.y + y));
            }
        }
    }

    public void GetClearanceCells(Vector2Int position, ModuleTemplate template, int angle, List<Vector2Int> dest)
    {
        dest.Clear();
        if (template == null || !template.enableClearance) return;

        int effectiveWidth = (angle == 90 || angle == 270) ? template.height : template.width;
        int effectiveHeight = (angle == 90 || angle == 270) ? template.width : template.height;

        int up = 0, down = 0, left = 0, right = 0;
        if (angle == 0) { up = template.clearanceFront; down = template.clearanceBack; right = template.clearanceRight; left = template.clearanceLeft; }
        else if (angle == 90) { right = template.clearanceFront; left = template.clearanceBack; down = template.clearanceRight; up = template.clearanceLeft; }
        else if (angle == 180) { down = template.clearanceFront; up = template.clearanceBack; left = template.clearanceRight; right = template.clearanceLeft; }
        else if (angle == 270) { left = template.clearanceFront; right = template.clearanceBack; up = template.clearanceRight; down = template.clearanceLeft; }

        int minX = position.x - left;
        int maxX = position.x + effectiveWidth - 1 + right;
        int minY = position.y - down;
        int maxY = position.y + effectiveHeight - 1 + up;

        for (int x = minX; x <= maxX; x++)
        {
            for (int y = minY; y <= maxY; y++)
            {
                bool isBase = (x >= position.x && x < position.x + effectiveWidth) && (y >= position.y && y < position.y + effectiveHeight);
                if (!isBase)
                    dest.Add(new Vector2Int(x, y));
            }
        }
    }

    private bool HasIntersection(HashSet<Vector2Int> set, List<Vector2Int> list)
    {
        foreach (var a in list)
        {
            if (set.Contains(a)) return true;
        }
        return false;
    }

    public bool IsAreaFree(GridZone zone, Vector2Int position, ModuleTemplate templateToPlace, int angle, PlacedModule ignoreModule = null, bool bypassInternal = false)
    {
        if (zone == null || templateToPlace == null) return false;

        // Zona internal: cuma modul Can Internal yang boleh MASUK BARU.
        // Load save lama di-grandfather (bypass) supaya modul yang sudah terpasang
        // tidak lenyap + kapasitas tidak anjlok cuma gara-gara aturan baru.
        if (!bypassInternal && zone.isInternalGrid && !templateToPlace.canInternal) return false;

        GetOccupiedCells(position, templateToPlace.width, templateToPlace.height, angle, _tempBaseCellsA);
        GetClearanceCells(position, templateToPlace, angle, _tempClearanceCellsA);

        int baseCountA = _tempBaseCellsA.Count;
        for (int i = 0; i < baseCountA; i++)
        {
            var cell = _tempBaseCellsA[i];
            if (cell.x < 0 || cell.x >= zone.capacity.x || cell.y < 0 || cell.y >= zone.capacity.y)
                return false;
        }

        // Build HashSet for O(1) lookups
        _tempBaseSetA.Clear();
        foreach (var c in _tempBaseCellsA) _tempBaseSetA.Add(c);
        _tempClearanceSetA.Clear();
        foreach (var c in _tempClearanceCellsA) _tempClearanceSetA.Add(c);

        foreach (var mod in installedModules)
        {
            if (mod == ignoreModule) continue;
            if (mod.moduleTemplate == null) continue;
            if (mod.zoneName != zone.zoneName) continue;

            GetOccupiedCells(mod.gridPosition, mod.moduleTemplate.width, mod.moduleTemplate.height, mod.rotationAngle, _tempBaseCellsB);
            GetClearanceCells(mod.gridPosition, mod.moduleTemplate, mod.rotationAngle, _tempClearanceCellsB);

            if (HasIntersection(_tempBaseSetA, _tempBaseCellsB)) return false;

            if (HasIntersection(_tempBaseSetA, _tempClearanceCellsB))
            {
                if (!templateToPlace.isSmall || !mod.moduleTemplate.enableAccessClearance) return false;
            }

            if (HasIntersection(_tempClearanceSetA, _tempBaseCellsB))
            {
                if (!mod.moduleTemplate.isSmall || !templateToPlace.enableAccessClearance) return false;
            }
        }
        return true;
    }

    public PlacedModule InstallModule(ModuleTemplate template, string targetZoneName, Vector2Int position, int angle, bool bypassInternal = false)
    {
        if (template == null) return null;

        GridZone targetZone = null;
        foreach (var z in gridZones)
        {
            if (z == null) continue;
            if (z.zoneName == targetZoneName) { targetZone = z; break; }
        }

        if (targetZone == null || targetZone.origin == null)
        {
            Debug.LogError("[VehicleGridSystem] Zona grid tidak ditemukan atau origin-nya null!");
            return null;
        }

        if (!IsAreaFree(targetZone, position, template, angle, null, bypassInternal))
        {
            Debug.LogWarning($"[VehicleGridSystem] Gagal memasang {template.moduleName} di zona {targetZoneName} posisi {position} karena area penuh atau di luar batas.");
            return null;
        }

        PlacedModule newModule = new PlacedModule(template, targetZoneName, position, angle);

        GameObject prefabToSpawn = template.modulePrefab;
        if (template.moduleType == ModuleType.Weapon && template.weaponData != null && template.weaponData.weapon3DPrefab != null)
        {
            prefabToSpawn = template.weaponData.weapon3DPrefab;
        }

        if (prefabToSpawn != null && targetZone.origin != null)
        {
            int effectiveWidth = (angle == 90 || angle == 270) ? template.height : template.width;
            int effectiveHeight = (angle == 90 || angle == 270) ? template.width : template.height;

            float zoneCellSize = (targetZone.cellSize > 0f) ? targetZone.cellSize : 0.25f;
            float offsetX = (position.x + effectiveWidth / 2f) * zoneCellSize;
            float offsetZ = (position.y + effectiveHeight / 2f) * zoneCellSize;

            Vector3 localPos = new Vector3(offsetX, 0f, offsetZ);
            Vector3 worldPos = targetZone.origin.TransformPoint(localPos);

            Quaternion rotation = targetZone.origin.rotation * Quaternion.Euler(0f, angle, 0f);

            GameObject spawned = Instantiate(prefabToSpawn, worldPos, rotation, targetZone.origin);
            newModule.spawnedPrefab = spawned;

            int moduleLayer = LayerMask.NameToLayer("PlacedModule");
            if (moduleLayer != -1)
                SetLayerRecursively(spawned, moduleLayer);

            // Modul = las grid: kunci fisika SELALU (bukan cuma preview).
            // Rigidbody nyasar (mag/klip prefab) yang hidup di battlefield = bodi
            // dinamis di dalam mobil = solver ketendang = mobil terbang.
            // Collider jadi trigger = volume hit-detection saja: raycast/overlap
            // damage tetap kena, tapi nol gaya kontak + WheelCollider abaikan.
            SanitizeInstalledModule(spawned);

            VehicleModuleComponent moduleComp = spawned.GetComponent<VehicleModuleComponent>();
            if (moduleComp == null)
                moduleComp = spawned.GetComponentInChildren<VehicleModuleComponent>(true);
            if (moduleComp == null)
                moduleComp = spawned.AddComponent<VehicleModuleComponent>();

            Collider[] modColliders = spawned.GetComponentsInChildren<Collider>(true);
            foreach (var col in modColliders)
            {
                moduleColliderMap[col] = newModule;

                HitboxProxy proxy = col.gameObject.GetComponent<HitboxProxy>();
                if (proxy == null)
                    proxy = col.gameObject.AddComponent<HitboxProxy>();
                proxy.moduleComponent = moduleComp;
                proxy.statsManager = _statsManager;
            }
            moduleComp.Initialize(newModule, _statsManager);

            if (_statsManager != null && _statsManager.isPreviewMode)
            {
                ManualTurretController[] newTurrets = spawned.GetComponentsInChildren<ManualTurretController>(true);
                foreach (var turret in newTurrets)
                    turret.enabled = false;

                Animator[] newAnimators = spawned.GetComponentsInChildren<Animator>(true);
                foreach (var anim in newAnimators)
                    anim.enabled = false;
            }
        }

        installedModules.Add(newModule);

        // Zona internal: sembunyikan dari render kecuali saat X-ray aktif.
        InternalModuleVisibility.Register(newModule, targetZone.isInternalGrid);

        if (_statsManager != null)
            _statsManager.MarkStatsDirty();

        // Sinkronkan HUD senjata (kalau kendaraan sedang dikendarai)
        var weaponTrigger = GetComponent<VehicleGridWeaponTrigger>();
        if (weaponTrigger != null)
            weaponTrigger.RebuildWeaponHUDs();

        return newModule;
    }

    public void UninstallModule(PlacedModule module, bool destroySpawnedPrefab = true)
    {
        if (installedModules.Contains(module))
        {
            InternalModuleVisibility.Unregister(module, restoreVisibility: !destroySpawnedPrefab);

            if (module.spawnedPrefab != null)
            {
                Collider[] modColliders = module.spawnedPrefab.GetComponentsInChildren<Collider>(true);
                foreach (var col in modColliders)
                    moduleColliderMap.Remove(col);
            }

            if (module.spawnedPrefab != null)
            {
                if (destroySpawnedPrefab)
                    Destroy(module.spawnedPrefab);
                else
                    module.spawnedPrefab = null;
            }

            installedModules.Remove(module);

            if (_statsManager != null)
                _statsManager.MarkStatsDirty();

            // HUD senjata yang di-uninstall ikut dibersihkan
            var weaponTrigger = GetComponent<VehicleGridWeaponTrigger>();
            if (weaponTrigger != null)
                weaponTrigger.RebuildWeaponHUDs();

            // G2: hanya garasi (preview) kendaraan player yang boleh menimpa save.
            // Modul hancur di battle TIDAK boleh menghapus loadout dari file save.
            // (_statsManager null = grid standalone → pertahankan perilaku lama.)
            if (_statsManager == null || (_statsManager.isPreviewMode && _statsManager.persistGridOnDestroy))
                GridSaveSystem.SaveGrid(gameObject.name, this);
        }
    }

    public void ClearAllModules()
    {
        for (int i = installedModules.Count - 1; i >= 0; i--)
        {
            PlacedModule pm = installedModules[i];
            InternalModuleVisibility.Unregister(pm);

            if (pm.spawnedPrefab != null)
            {
                // Lepaskan collider dari map dulu — jangan tinggalkan key mati
                Collider[] modColliders = pm.spawnedPrefab.GetComponentsInChildren<Collider>(true);
                foreach (var col in modColliders)
                    moduleColliderMap.Remove(col);

                Destroy(pm.spawnedPrefab);
            }
        }
        installedModules.Clear();

        if (_statsManager != null)
            _statsManager.MarkStatsDirty();

        var weaponTrigger = GetComponent<VehicleGridWeaponTrigger>();
        if (weaponTrigger != null)
            weaponTrigger.RebuildWeaponHUDs();
    }

    private void SetLayerRecursively(GameObject obj, int newLayer)
    {
        if (obj == null) return;
        obj.layer = newLayer;
        foreach (Transform child in obj.transform)
        {
            SetLayerRecursively(child.gameObject, newLayer);
        }
    }

    /// <summary>
    /// Kunci fisika modul terpasang: modul itu las grid, bukan bodi dinamis.
    /// - Rigidbody nyasar (mag/klip di prefab senjata) → kinematic + FreezeAll.
    /// - Collider (kecuali WheelCollider) → trigger: raycast/overlap damage tetap
    ///   kena, tapi nol gaya kontak (anti mobil terbang) + WheelCollider abaikan.
    /// </summary>
    private static void SanitizeInstalledModule(GameObject root)
    {
        if (root == null) return;
        foreach (var rb in root.GetComponentsInChildren<Rigidbody>(true))
        {
            rb.isKinematic = true;
            rb.constraints = RigidbodyConstraints.FreezeAll;
        }
        foreach (var col in root.GetComponentsInChildren<Collider>(true))
        {
            if (col is WheelCollider) continue;
            col.isTrigger = true;
        }
    }
}
