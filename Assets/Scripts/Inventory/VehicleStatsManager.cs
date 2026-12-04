using System.Collections.Generic;
using UnityEngine;
using Weapons;

[RequireComponent(typeof(Rigidbody))]
public class VehicleStatsManager : MonoBehaviour
{
    [Header("Base Vehicle Data")]
    public VehicleBaseData baseData;

    [Header("Grid System Reference (Auto)")]
    [HideInInspector]
    public VehicleGridSystem gridSystem;

    [Header("Current Calculated Stats (Read Only)")]
    public float currentTotalMass;
    public float currentPowerConsumption;
    public float currentPowerGeneration;
    public float totalLampPower;
    public float activePowerConsumption;

    [Tooltip("False kalau part Engine hancur — starter dikunci permanen (mesin mati total, audio & RPM free-rev ikut mati)")]
    public bool hasFunctionalEngine = true;

    private float _enginePowerGeneration;
    public float enginePowerGeneration => _enginePowerGeneration;

    public float currentBatteryCapacity;
    public float currentFuelCapacity;
    public float currentMaxOutput;
    public float currentCapacitorCapacity;
    public float currentCapacitorChargeRate;

    [Header("Ammo Pool (Read Only)")]
    [Tooltip("Total poin amunisi yang tersisa (diakumulasi dari semua modul ammo)")]
    public float totalAmmoPoints;

    [Header("Armor Stats (Read Only)")]
    [Tooltip("Total DEF sasis (Base + ArmorPlate terpasang) - melindungi critical parts")]
    public float currentChassisArmor;

    [Header("Runtime Health")]
    public float currentFuelAmount;
    public float currentBatteryAmount;

    [Header("Mode Settings")]
    [Tooltip("Centang ini kalau vehicle lagi di mode preview/garage")]
    public bool isPreviewMode = false;

    [Header("Grid Save State")]
    [Tooltip("Diset true setelah LoadGridAsync selesai. Menjaga ammo tidak ter-save saat grid masih loading (anti save parsial).")]
    [HideInInspector]
    public bool isGridFullyLoaded = false;

    [Tooltip("Biarkan ON untuk mobil player. MATIKAN untuk kendaraan bot/dekorasi: grid-nya jangan pernah ditimpa ke file save saat objek hancur / keluar Play mode.")]
    public bool persistGridOnDestroy = true;

    private Rigidbody rb;
    private VehicleController _vc;
    public Rigidbody VehicleRigidbody => rb;

    private bool _statsDirty = false;
    private Vector3 _initialCenterOfMass;

    [Header("UI Reference")]
    public VehicleHUD hud;

    // ── Grid Forwarding (delegated ke VehicleGridSystem) ──
    private static readonly List<GridZone> _emptyGridZones = new List<GridZone>(0);
    private static readonly List<PlacedModule> _emptyInstalledModules = new List<PlacedModule>(0);

    /// <summary>
    /// Ambil VehicleGridSystem secara LAZY.
    /// Penting untuk Edit / Prefab Mode: Awake() tidak jalan sebelum Play, jadi kalau
    /// cuma mengandalkan Awake, gridSystem tetap null dan GridVisualizer tidak bisa
    /// menggambar apa pun. GetComponent aman dipanggil berulang (hasilnya di-cache).
    /// </summary>
    private VehicleGridSystem ResolveGridSystem()
    {
        if (gridSystem == null)
            gridSystem = GetComponent<VehicleGridSystem>();
        return gridSystem;
    }

    public List<GridZone> gridZones
    {
        get
        {
            var gs = ResolveGridSystem();
            if (gs == null) return _emptyGridZones;
            return gs.gridZones;
        }
    }

    public List<PlacedModule> installedModules
    {
        get
        {
            var gs = ResolveGridSystem();
            if (gs == null) return _emptyInstalledModules;
            return gs.installedModules;
        }
    }

    private static readonly Dictionary<Collider, PlacedModule> _emptyColliderMap = new Dictionary<Collider, PlacedModule>(0);

    public Dictionary<Collider, PlacedModule> moduleColliderMap
    {
        get
        {
            var gs = ResolveGridSystem();
            if (gs == null) return _emptyColliderMap;
            return gs.moduleColliderMap;
        }
    }

    public void GetOccupiedCells(Vector2Int position, int width, int height, int angle, List<Vector2Int> dest)
    {
        var gs = ResolveGridSystem();
        if (gs == null) { dest.Clear(); return; }
        gs.GetOccupiedCells(position, width, height, angle, dest);
    }

    public void GetClearanceCells(Vector2Int position, ModuleTemplate template, int angle, List<Vector2Int> dest)
    {
        var gs = ResolveGridSystem();
        if (gs == null) { dest.Clear(); return; }
        gs.GetClearanceCells(position, template, angle, dest);
    }

    public bool IsAreaFree(GridZone zone, Vector2Int position, ModuleTemplate templateToPlace, int angle, PlacedModule ignoreModule = null)
    {
        var gs = ResolveGridSystem();
        if (gs == null) return false;
        return gs.IsAreaFree(zone, position, templateToPlace, angle, ignoreModule);
    }

    public PlacedModule InstallModule(ModuleTemplate template, string targetZoneName, Vector2Int position, int angle, bool bypassInternal = false)
    {
        var gs = ResolveGridSystem();
        if (gs == null) return null;
        return gs.InstallModule(template, targetZoneName, position, angle, bypassInternal);
    }

    public void UninstallModule(PlacedModule module, bool destroySpawnedPrefab = true)
    {
        var gs = ResolveGridSystem();
        if (gs != null)
            gs.UninstallModule(module, destroySpawnedPrefab);
    }

    public void ClearAllModules()
    {
        var gs = ResolveGridSystem();
        if (gs != null)
            gs.ClearAllModules();
    }

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        _vc = GetComponent<VehicleController>();
        gridSystem = GetComponent<VehicleGridSystem>();
        if (gridSystem == null)
            Debug.LogError("[VehicleStatsManager] VehicleGridSystem tidak ditemukan! Tambahkan component VehicleGridSystem ke kendaraan ini.");
            
        if (rb != null)
        {
            _initialCenterOfMass = rb.centerOfMass;
        }
    }

    void LateUpdate()
    {
        if (_statsDirty)
        {
            _statsDirty = false;
            CalculateAndApplyStats();
        }
    }

    public void MarkStatsDirty()
    {
        _statsDirty = true;
    }

    public void DrainFuelImmediately()
    {
        currentFuelAmount = 0f;
        if (_vc != null)
            _vc.engineRunning = false;
    }

    void Start()
    {
        currentFuelAmount = 0f;

        // Auto-init HitboxProxy pada base vehicle colliders (wheels, critical parts, dll)
        if (GetComponent<VehicleHitboxInitializer>() == null)
            gameObject.AddComponent<VehicleHitboxInitializer>();

        CalculateAndApplyStats();

        if (gridSystem != null)
        {
            foreach (var mod in gridSystem.installedModules)
            {
                if (mod == null || mod.moduleTemplate == null) continue;
                // Modul hasil load save sudah membawa nilai ammo aslinya (termasuk 0
                // = kotak benar-benar kosong). Jangan di-refill.
                if (mod.ammoLoadedFromSave) continue;
                if (mod.moduleTemplate.ammoPoint > 0 && mod.currentAmmoPoint <= 0f)
                    mod.currentAmmoPoint = mod.moduleTemplate.ammoPoint;
            }
        }
        VehicleCriticalPart[] allCrit = GetComponentsInChildren<VehicleCriticalPart>(true);
        foreach (var cp in allCrit)
        {
            if (cp.ammoPoint > 0 && cp.currentAmmoPoint <= 0f)
                cp.currentAmmoPoint = cp.ammoPoint;
        }

        if (!isPreviewMode)
        {
            currentFuelAmount = currentFuelCapacity;
            currentBatteryAmount = currentBatteryCapacity;
        }

        // Matikan mesin saat spawn HANYA untuk kendaraan player (biar distarter
        // manual). Kendaraan AI tidak punya tombol starter — kalau ikut dimatikan
        // di sini, EnemyVehicleDriver tidak bisa menghidupkannya lagi.
        if (!isPreviewMode && _vc != null && !_vc.isAI)
            _vc.engineRunning = false;
    }

    void Update()
    {
        if (isPreviewMode) return;

        if (_vc != null && _vc.engineRunning)
        {
            currentFuelAmount -= _vc.currentFuelConsumptionRate * Time.deltaTime;
            currentFuelAmount = Mathf.Max(0f, currentFuelAmount);

            if (currentFuelAmount <= 0f)
            {
                _vc.engineRunning = false;
            }
        }

        float totalPowerGen = currentPowerGeneration;
        if (_vc != null && _vc.engineRunning)
            totalPowerGen += _enginePowerGeneration;
        bool lightsOn = _vc != null && _vc.lightsOn;
        float aktifConsumption = currentPowerConsumption;
        if (!lightsOn) aktifConsumption -= totalLampPower;
        activePowerConsumption = aktifConsumption;
        float netPower = totalPowerGen - aktifConsumption;
        currentBatteryAmount += netPower * Time.deltaTime / 3600f;
        currentBatteryAmount = Mathf.Clamp(currentBatteryAmount, 0f, currentBatteryCapacity);

        _lampTimer -= Time.deltaTime;
        if (_lampTimer <= 0f)
        {
            _lampTimer = 0.1f;
            int count = _cachedCriticalParts.Count;
            for (int i = 0; i < count; i++)
            {
                _cachedCriticalParts[i].UpdateLampState(currentBatteryAmount, lightsOn);
            }
        }
    }

    private List<PlacedModule> _ammoModuleCache;
    private List<VehicleCriticalPart> _ammoCriticalCache;
    private List<VehicleCriticalPart> _cachedCriticalParts = new List<VehicleCriticalPart>();
    private int _ammoCacheIndex;
    private float _lampTimer;

    public bool TryConsumeAmmo(float points)
    {
        if (points <= 0f) return true;
        if (totalAmmoPoints < points) return false;

        float remaining = points;

        // Konsumsi dari modul grid dulu (sequential)
        int modCount = _ammoModuleCache.Count;
        for (int i = 0; i < modCount; i++)
        {
            var mod = _ammoModuleCache[i];
            if (mod.currentAmmoPoint <= 0f) continue;

            if (mod.currentAmmoPoint >= remaining)
            {
                mod.currentAmmoPoint -= remaining;
                remaining = 0f;
                break;
            }
            else
            {
                remaining -= mod.currentAmmoPoint;
                mod.currentAmmoPoint = 0f;
            }
        }

        // Kalau masih kurang, ambil dari critical parts
        if (remaining > 0f)
        {
            int critCount = _ammoCriticalCache.Count;
            for (int i = 0; i < critCount; i++)
            {
                var crit = _ammoCriticalCache[i];
                if (crit.currentAmmoPoint <= 0f) continue;

                if (crit.currentAmmoPoint >= remaining)
                {
                    crit.currentAmmoPoint -= remaining;
                    remaining = 0f;
                    break;
                }
                else
                {
                    remaining -= crit.currentAmmoPoint;
                    crit.currentAmmoPoint = 0f;
                }
            }
        }

        totalAmmoPoints -= points;
        return true;
    }

    /// <summary>
    /// Isi ulang amunisi SEMUA ammo box (grid) + critical part ke kapasitas penuh (GRATIS).
    /// Nanti bisa ditambah biaya resource tanpa mengubah struktur ini.
    /// </summary>
    public void RefillAmmo()
    {
        if (gridSystem != null)
        {
            foreach (var mod in gridSystem.installedModules)
            {
                if (mod.moduleTemplate != null && mod.moduleTemplate.ammoPoint > 0f)
                    mod.currentAmmoPoint = mod.moduleTemplate.ammoPoint;
            }
        }

        VehicleCriticalPart[] allCrit = GetComponentsInChildren<VehicleCriticalPart>(true);
        foreach (var cp in allCrit)
        {
            if (cp.ammoPoint > 0f)
                cp.currentAmmoPoint = cp.ammoPoint;
        }

        RebuildAmmoCache();
        MarkStatsDirty();
        PersistAmmo();
    }

    /// <summary>
    /// Simpan sisa amunisi ke file grid. Di-skip kalau grid belum selesai di-load
    /// (mencegah save parsial menimpa data utuh saat kendaraan hilang di tengah loading).
    /// </summary>
    public void PersistAmmo()
    {
        if (gridSystem == null || !isGridFullyLoaded) return;

        // G2: amunisi hanya disimpan di garasi (preview) untuk kendaraan player.
        // Sisa amunisi setelah battle TIDAK boleh menimpa save loadout garasi
        // (permadeath belum aktif; kerusakan battle biarkan tidak mengganggu save).
        if (!isPreviewMode || !persistGridOnDestroy) return;

        GridSaveSystem.SaveGrid(gameObject.name, gridSystem);
    }

    private void OnDestroy()
    {
        // G2: amunisi TIDAK lagi disimpan saat kendaraan hilang di battle.
        // PersistAmmo() sekarang hanya menulis saat garasi (preview) kendaraan player
        // (isPreviewMode && persistGridOnDestroy), jadi mobil meledak / transisi scene /
        // bot hancur tidak menimpa save loadout garasi.
        PersistAmmo();
    }

    private void RebuildAmmoCache()
    {
        if (_ammoModuleCache == null)
            _ammoModuleCache = new List<PlacedModule>();
        _ammoModuleCache.Clear();

        if (_ammoCriticalCache == null)
            _ammoCriticalCache = new List<VehicleCriticalPart>();
        _ammoCriticalCache.Clear();

        _ammoCacheIndex = 0;

        if (gridSystem != null)
        {
            foreach (var mod in gridSystem.installedModules)
            {
                if (mod.moduleTemplate != null && mod.moduleTemplate.ammoPoint > 0f && mod.currentAmmoPoint > 0f)
                    _ammoModuleCache.Add(mod);
            }
        }

        VehicleCriticalPart[] critParts = GetComponentsInChildren<VehicleCriticalPart>(true);
        foreach (var cp in critParts)
        {
            if (cp.ammoPoint > 0f && cp.currentAmmoPoint > 0f)
                _ammoCriticalCache.Add(cp);
        }
    }

    [ContextMenu("Calculate Stats")]
    public void CalculateAndApplyStats()
    {
        if (baseData == null) 
        {
            Debug.LogWarning("Base Data belum dimasukkan ke VehicleStatsManager!");
            return;
        }

        // Reset nilai ke basis kendaraan
        currentTotalMass = baseData.baseMass;
        currentChassisArmor = baseData.chassisArmor;
        currentPowerConsumption = 0f;
        currentPowerGeneration = 0f;
        currentMaxOutput = 0f;
        _enginePowerGeneration = 0f;
        totalLampPower = 0f;
        float oldBatteryCapacity = currentBatteryCapacity;
        float oldFuelCapacity = currentFuelCapacity;
        currentBatteryCapacity = 0f;
        currentFuelCapacity = 0f;
        currentCapacitorCapacity = 0f;
        currentCapacitorChargeRate = 0f;

        // Deteksi kehadiran Engine + accumulasi stats dari semua critical part
        bool hasEngineModule = false;

        VehicleCriticalPart[] criticalParts = GetComponentsInChildren<VehicleCriticalPart>();
        foreach (var part in criticalParts)
        {
            if (!part.gameObject.activeInHierarchy) continue;

            currentPowerConsumption   += part.powerConsumption;
            if (part.isLamp) totalLampPower += part.powerConsumption;
            currentBatteryCapacity    += part.extraBatteryCapacity;
            currentFuelCapacity       += part.extraFuelCapacity;
            currentMaxOutput          += part.extraMaxOutput;
            currentCapacitorCapacity  += part.capacitorCapacity;
            currentCapacitorChargeRate+= part.chargeRate;

            if (part.partType == VehicleCriticalPart.CriticalPartType.Engine)
                hasEngineModule = true;

            if (part.partType == VehicleCriticalPart.CriticalPartType.Engine ||
                part.partType == VehicleCriticalPart.CriticalPartType.Alternator)
                _enginePowerGeneration += part.powerGeneration;
            else
                currentPowerGeneration += part.powerGeneration;
        }

        // Part Engine hancur/hilang → kunci starter. Dipakai VehicleController buat nolak
        // ignition: tanpa ini mesin bisa "nyala tanpa tenaga" (audio + RPM free-rev jalan,
        // speed/gear diam, charging mati).
        hasFunctionalEngine = hasEngineModule;

        // Cache critical parts untuk Update() — zero hierarchy traversal per frame
        _cachedCriticalParts.Clear();
        _cachedCriticalParts.AddRange(criticalParts);

        // Akumulasi drag dari modul
        float totalDragArea = baseData.baseFrontalArea;

        // Siapkan variabel untuk menghitung weighted center of mass
        Vector3 weightedCenterOfMass = _initialCenterOfMass * baseData.baseMass;

        // Hitung stats tambahan dari setiap modul di grid
        if (gridSystem != null)
        {
            foreach (var module in gridSystem.installedModules)
            {
                if (module != null && module.moduleTemplate != null)
                {
                    ModuleTemplate template = module.moduleTemplate;

                    currentTotalMass += template.weight;
                    currentPowerConsumption += template.powerConsumption;
                    currentPowerGeneration += template.powerGeneration;
                    currentBatteryCapacity += template.extraBatteryCapacity;

                    if (template.moduleType == ModuleType.FuelBarrel)
                        currentFuelCapacity += template.extraFuelCapacity;

                    currentMaxOutput           += template.extraMaxOutput;
                    currentCapacitorCapacity   += template.capacitorCapacity;
                    currentCapacitorChargeRate += template.chargeRate;

                    Vector3 localPos = Vector3.zero;
                    if (module.spawnedPrefab != null)
                    {
                        localPos = transform.InverseTransformPoint(module.spawnedPrefab.transform.position);
                    }
                    else
                    {
                        GridZone moduleZone = gridSystem.gridZones.Find(z => z.zoneName == module.zoneName);
                        if (moduleZone != null && moduleZone.origin != null)
                        {
                            int effectiveWidth = (module.rotationAngle == 90 || module.rotationAngle == 270) ? template.height : template.width;
                            int effectiveHeight = (module.rotationAngle == 90 || module.rotationAngle == 270) ? template.width : template.height;
                            float zoneCellSize = (moduleZone.cellSize > 0f) ? moduleZone.cellSize : 0.25f;
                            float offsetX = (module.gridPosition.x + effectiveWidth / 2f) * zoneCellSize;
                            float offsetZ = (module.gridPosition.y + effectiveHeight / 2f) * zoneCellSize;
                            Vector3 gridLocalPos = new Vector3(offsetX, 0f, offsetZ);
                            Vector3 worldPos = moduleZone.origin.TransformPoint(gridLocalPos);
                            localPos = transform.InverseTransformPoint(worldPos);
                        }
                    }
                    weightedCenterOfMass += localPos * template.weight;

                    GridZone moduleZoneForDrag = gridSystem.gridZones.Find(z => z.zoneName == module.zoneName);
                    // Zona internal otomatis bebas drag (gabung dengan isInternalGrid)
                    if (moduleZoneForDrag != null && moduleZoneForDrag.affectDrag && !moduleZoneForDrag.isInternalGrid)
                        totalDragArea += template.dragModifier;
                }
            }
        }

        // Jika ada kapasitas batre/fuel baru (termasuk dari modul grid), isi proportional (modul baru datang dengan isi)
        if (currentBatteryCapacity > oldBatteryCapacity)
            currentBatteryAmount += currentBatteryCapacity - oldBatteryCapacity;
        if (currentFuelCapacity > oldFuelCapacity)
            currentFuelAmount += currentFuelCapacity - oldFuelCapacity;
        currentBatteryAmount = Mathf.Clamp(currentBatteryAmount, 0f, currentBatteryCapacity);
        currentFuelAmount = Mathf.Clamp(currentFuelAmount, 0f, currentFuelCapacity);

        // Hitung total ammo pool & rebuild cache
        totalAmmoPoints = 0f;
        if (gridSystem != null)
        {
            foreach (var mod in gridSystem.installedModules)
            {
                if (mod.moduleTemplate != null && mod.moduleTemplate.ammoPoint > 0f)
                    totalAmmoPoints += mod.currentAmmoPoint;
            }
        }
        foreach (var cp in criticalParts)
        {
            if (cp.ammoPoint > 0f)
                totalAmmoPoints += cp.currentAmmoPoint;
        }
        RebuildAmmoCache();

        // Terapkan ke VehicleController — jangan auto-start engine!
        // Hanya matikan mesin kalau part Engine hancur/tidak ada.
        if (_vc != null)
        {
            if (!hasEngineModule)
            {
                _vc.engineRunning = false;
                _vc.engine.maxTorqueNm = 0f;
                _vc.engine.maxFuelConsumptionRate = 0f;
            }
        }

        // Terapkan berat total dan pusat massa ke Rigidbody
        if (rb != null)
        {
            rb.mass = currentTotalMass;
            if (currentTotalMass > 0f)
            {
                rb.centerOfMass = weightedCenterOfMass / currentTotalMass;
            }
        }

        // Terapkan aerodynamics ke VehicleController
        if (_vc != null)
        {
            _vc.airDragCd = baseData.baseDragCd;
            _vc.frontalArea = totalDragArea;
        }

        // Update HUD
        if (hud != null)
        {
            hud.UpdateHUD(this);
        }

        // Refresh module list UI
        VehicleModuleListUI moduleList = GetComponentInChildren<VehicleModuleListUI>();
        if (moduleList != null)
            moduleList.Refresh();
    }
}
