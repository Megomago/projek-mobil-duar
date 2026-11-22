using System.Collections.Generic;
using UnityEngine;
using Weapons;

/// <summary>
/// Dipasang di KENDARAAN TARGET (atau objek target apa pun). Menyimpan REFERENSI
/// komponen modul/roda dan posisi bodi dalam LOCAL SPACE.
///
/// Koordinat world TIDAK disimpan: setiap kali provider meminta titik bidik,
/// posisi dihitung ulang secara live dari referensi yang ter-cache. Jadi target
/// yang melaju kencang tidak akan "tertinggal" di bidikan AI.
///
/// bodyCenterLocal dihitung SEKALI saat init. Refresh 0,5 detik / MarkDirty()
/// hanya menyegar daftar modul dan roda, bukan geometri bodi.
/// </summary>
public sealed class TargetAimSnapshot : MonoBehaviour
{
    private sealed class ModuleRef
    {
        public Collider collider;
        public VehicleModuleComponent component;
        public PlacedModule placed;
    }

    [Header("=== CACHE ===")]
    [Tooltip("Berapa sering referensi modul/roda/bounds di-refresh ulang (detik).")]
    [Min(0.05f)] public float refreshInterval = 0.5f;
    public bool autoRefresh = true;

    private Transform _target;
    private readonly List<ModuleRef> _modules = new List<ModuleRef>();
    private readonly List<WheelHealth> _wheels = new List<WheelHealth>();
    private Vector3 _bodyCenterLocal;
    private bool _hasBodyCenter;
    private bool _dirty = true;
    private float _nextRefresh;

    public Transform Target => _target != null ? _target : transform;

    /// <summary>
    /// Pastikan target punya snapshot. Auto-attach di root kalau belum ada.
    /// Mengembalikan null hanya kalau target null.
    /// </summary>
    public static TargetAimSnapshot EnsureOn(Transform target)
    {
        if (target == null) return null;

        Transform root = target.root;
        TargetAimSnapshot snap = root.GetComponentInChildren<TargetAimSnapshot>(true);
        if (snap == null)
        {
            GameObject host = root != null ? root.gameObject : target.gameObject;
            snap = host.AddComponent<TargetAimSnapshot>();
            snap.Initialize(root);
        }
        return snap;
    }

    private void Awake()
    {
        if (_target == null) _target = transform.root;
        ComputeBodyCenterOnce();
        MarkDirty();
    }

    /// <summary>Panggil ini saat modul atau roda berubah/hancur.</summary>
    public void MarkDirty()
    {
        _dirty = true;
    }

    public void Initialize(Transform target)
    {
        _target = target != null ? target : transform.root;
        ComputeBodyCenterOnce();
        MarkDirty();
    }

    private void Update()
    {
        if (autoRefresh && Time.time >= _nextRefresh)
        {
            _dirty = true;
            _nextRefresh = Time.time + Mathf.Max(0.05f, refreshInterval);
        }
    }

    private void EnsureFresh()
    {
        if (_dirty) Rebuild();
    }

    private void Rebuild()
    {
        _dirty = false;
        Transform root = Target;

        _modules.Clear();
        _wheels.Clear();

        VehicleGridSystem grid = root.GetComponentInChildren<VehicleGridSystem>(true);
        if (grid != null)
        {
            if (grid.moduleColliderMap != null)
            {
                foreach (var pair in grid.moduleColliderMap)
                {
                    AddModule(pair.Key, pair.Value);
                }
            }

            // Fallback kalau map belum terisi (prefab baked belum Start).
            if (_modules.Count == 0 && grid.installedModules != null)
            {
                foreach (PlacedModule pm in grid.installedModules)
                {
                    if (pm == null || pm.spawnedPrefab == null) continue;
                    Collider[] cols = pm.spawnedPrefab.GetComponentsInChildren<Collider>(true);
                    for (int i = 0; i < cols.Length; i++)
                        AddModule(cols[i], pm);
                }
            }
        }

        WheelHealth[] foundWheels = root.GetComponentsInChildren<WheelHealth>(true);
        for (int i = 0; i < foundWheels.Length; i++)
        {
            if (foundWheels[i] != null)
                _wheels.Add(foundWheels[i]);
        }

        // bodyCenterLocal sengaja TIDAK dihitung ulang di sini. MarkDirty() dan
        // timer 0,5 detik hanya menyegar daftar modul/roda, bukan geometri bodi.
    }

    /// <summary>
    /// Hitung titik tengah bodi sekali saja saat inisialisasi. Sumbernya collider
    /// bodi non-trigger; fallback ke MeshRenderer/SkinnedMeshRenderer statis.
    /// Roda (WheelHealth), ParticleSystemRenderer (DustTrail_*), TrailRenderer,
    /// LineRenderer, dan child ManualTurretController sengaja dikecualikan —
    /// selain berubah tiap frame, collider roda juga menarik pusat bodi turun
    /// sampai sejajar roda (efek AI "Dumb" menembak roda Grandmax).
    /// </summary>
    private void ComputeBodyCenterOnce()
    {
        Transform root = Target;
        Bounds bounds = new Bounds(root.position, Vector3.zero);
        bool any = false;

        Collider[] colliders = root.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
        {
            Collider col = colliders[i];
            if (col == null || !col.enabled || col.isTrigger) continue;
            if (col is WheelCollider) continue;
            if (IsUnderDynamicSource(col.transform)) continue;

            if (!any) { bounds = col.bounds; any = true; }
            else bounds.Encapsulate(col.bounds);
        }

        if (!any)
        {
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || !r.enabled) continue;
                bool staticMesh = r is MeshRenderer || r is SkinnedMeshRenderer;
                if (!staticMesh) continue; // ParticleSystemRenderer / TrailRenderer / LineRenderer
                if (IsUnderDynamicSource(r.transform)) continue;

                if (!any) { bounds = r.bounds; any = true; }
                else bounds.Encapsulate(r.bounds);
            }
        }

        if (any)
        {
            _bodyCenterLocal = root.InverseTransformPoint(bounds.center);
            _hasBodyCenter = true;
        }
        else
        {
            _bodyCenterLocal = Vector3.zero;
            _hasBodyCenter = false;
        }
    }

    /// <summary>
    /// True kalau objek berada di bawah roda, efek roda, atau turret yang bergerak.
    /// Collider mesh roda (fl m / fr m / ...) mengikat pusat bodi ke bawah sampai
    /// sejajar roda — itu yang bulkan AI "Dumb" ikut menembak roda Grandmax.
    /// </summary>
    private static bool IsUnderDynamicSource(Transform t)
    {
        if (t == null) return false;
        if (t.GetComponentInParent<WheelHealth>() != null) return true;
        if (t.GetComponentInParent<WheelEffects>() != null) return true;
        return t.GetComponentInParent<Weapons.ManualTurretController>() != null;
    }

    private void AddModule(Collider col, PlacedModule placed)
    {
        if (col == null) return;

        VehicleModuleComponent comp = placed != null && placed.spawnedPrefab != null
            ? placed.spawnedPrefab.GetComponent<VehicleModuleComponent>()
            : null;

        for (int i = 0; i < _modules.Count; i++)
        {
            if (_modules[i].collider == col) return; // hindari duplikat
        }

        _modules.Add(new ModuleRef { collider = col, component = comp, placed = placed });
    }

    /// <summary>Modul terdekat masih hidup. Posisi dihitung LIVE dari collider.</summary>
    public bool TryGetModulePoint(Vector3 from, out TurretAimTarget target)
    {
        EnsureFresh();
        target = TurretAimTarget.Invalid;

        float bestSq = float.MaxValue;
        bool found = false;

        for (int i = 0; i < _modules.Count; i++)
        {
            ModuleRef m = _modules[i];
            if (m.collider == null || !m.collider.enabled || !m.collider.gameObject.activeInHierarchy) continue;

            float hp = m.component != null ? m.component.currentHealth
                     : (m.placed != null ? m.placed.currentHealth : 1f);
            if (hp <= 0f) continue;

            Vector3 point = m.collider.bounds.center;
            float sq = (point - from).sqrMagnitude;
            if (sq < bestSq)
            {
                bestSq = sq;
                target = new TurretAimTarget(point, TurretAimKind.Module, Mathf.Sqrt(sq));
                found = true;
            }
        }
        return found;
    }

    /// <summary>Roda terdekat belum hancur. Posisi dihitung LIVE.</summary>
    public bool TryGetWheelPoint(Vector3 from, out TurretAimTarget target)
    {
        EnsureFresh();
        target = TurretAimTarget.Invalid;

        float bestSq = float.MaxValue;
        bool found = false;

        for (int i = 0; i < _wheels.Count; i++)
        {
            WheelHealth w = _wheels[i];
            if (w == null || w.isDestroyed) continue;

            Vector3 point = (w.wheelCollider != null && w.wheelCollider.enabled)
                ? w.wheelCollider.bounds.center
                : w.transform.position;

            float sq = (point - from).sqrMagnitude;
            if (sq < bestSq)
            {
                bestSq = sq;
                target = new TurretAimTarget(point, TurretAimKind.Wheel, Mathf.Sqrt(sq));
                found = true;
            }
        }
        return found;
    }

    /// <summary>Tengah bodi, dihitung LIVE dari local space.</summary>
    public TurretAimTarget GetBodyPoint(Vector3 from)
    {
        EnsureFresh();
        Transform root = Target;
        Vector3 point = _hasBodyCenter ? root.TransformPoint(_bodyCenterLocal) : root.position;
        return new TurretAimTarget(point, TurretAimKind.Body, Vector3.Distance(from, point));
    }
}
