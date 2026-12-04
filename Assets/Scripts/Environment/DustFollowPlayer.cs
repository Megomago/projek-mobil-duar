using UnityEngine;

/// <summary>
/// Debu ambient gurun: SUDAH ADA particle system-nya, yang diubah cuma posisi
/// root-nya supaya ngikutin player (atau mobil saat nyetir).
///
/// Ukuran emitter, emission rate, simulation space, warna, dan efek lain
/// SAMA SEKALI tidak disentuh — semuanya tetap pakai nilai dari scene.
///
/// Auto-nempel ke ParticleSystem yang punya ParticleDayNightTint, jadi tanpa
/// drag manual dan otomatis jalan juga di scene CorpBattlefield nanti.
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("NNTI/Environment/Dust Follow Player")]
public class DustFollowPlayer : MonoBehaviour
{
    [Header("=== TARGET ===")]
    [Tooltip("Saat player masuk mobil, root debu ikut mobil (VehicleEntry.ActiveVehicle).")]
    public bool followVehicle = true;

    [Header("=== POSISI ===")]
    [Tooltip("Offset root dari target. Default 0 = nempel persis di posisi target.")]
    public Vector3 offset = Vector3.zero;

    [Tooltip("Makin besar makin cepat ngejar. 0 = langsung nempel (kaku). Default 0 karena box emitter 500 m, smoothing nggak kelihatan tapi bikin ngaret saat ngebut.")]
    [Min(0f)] public float followSharpness = 0f;

    [Tooltip("Kalau jaraknya lebih dari ini, teleport langsung (anti ngaret saat mobil ngebut / respawn).")]
    [Min(0f)] public float snapDistance = 8f;

    [Tooltip("Interval cari ulang PlayerController (detik).")]
    [Min(0.1f)] public float searchInterval = 0.5f;

    Transform _playerCache;
    Vector3 _velocity;
    Vector3 _fallbackPosition;
    float _nextSearch;

    private void Awake()
    {
        // Di scene tujuan, Awake jalan sebelum BattlefieldManager.Start() yang
        // meng-clear SceneHandoff — jadi sempat ambil posisi mobil lama.
        _fallbackPosition = SceneHandoff.VehiclePosition;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        // ParticleDayNightTint cuma dipakai debu ambient gurun, jadi ini cara
        // paling aman nemu root-nya tanpa hardcode nama GameObject.
        ParticleDayNightTint[] tints = FindObjectsOfType<ParticleDayNightTint>(true);
        foreach (ParticleDayNightTint tint in tints)
        {
            if (tint == null) continue;
            if (tint.GetComponent<DustFollowPlayer>() == null)
                tint.gameObject.AddComponent<DustFollowPlayer>();
        }
    }

    private void LateUpdate()
    {
        Transform target = ResolveTarget();
        if (target == null)
        {
            // Belum ada target (misal ForceEnter gagal) → minimal taruh debu
            // di posisi mobil sebelum pindah scene, bukan di tengah peta.
            if (_fallbackPosition != Vector3.zero) transform.position = _fallbackPosition;
            return;
        }

        #if UNITY_EDITOR
        if (Time.frameCount % 120 == 0)
            Debug.Log("[Dust-DBG] target=" + (target != null ? target.name : "NULL")
                      + " root=" + transform.position.ToString("F1")
                      + " active=" + VehicleEntry.ActiveVehicle
                      + " camTarget=" + (VehicleCamera.Instance != null && VehicleCamera.Instance.target != null
                                          ? VehicleCamera.Instance.target.name : "NULL"));
        #endif

        Vector3 desired = target.position + offset;

        // Kaku, atau jaraknya jauh banget (teleport/respawn) → snap, jangan ngesot
        // lintas peta. Ini juga bikin root nggak ngaret saat kendaraan kencang.
        if (followSharpness <= 0f ||
            (transform.position - desired).sqrMagnitude > snapDistance * snapDistance)
        {
            transform.position = desired;
            _velocity = Vector3.zero;
        }
        else
        {
            transform.position = Vector3.SmoothDamp(transform.position, desired, ref _velocity,
                                                    1f / Mathf.Max(1f, followSharpness));
        }
    }

    private Transform ResolveTarget()
    {
        // Player di-set inactive saat naik mobil (VehicleEntry.EnterVehicle),
        // jadi prioritaskan mobil kalau lagi dikendarai.
        if (followVehicle && VehicleEntry.ActiveVehicle != null)
            return VehicleEntry.ActiveVehicle.transform;

        // Saat nyetir, kamera sudah dikunci ke mobil — ini fallback paling
        // reliable kalau ActiveVehicle belum ke-set (misal habis pindah scene).
        if (VehicleCamera.Instance != null && VehicleCamera.Instance.target != null)
            return VehicleCamera.Instance.target;

        if (_playerCache != null)
            return _playerCache;

        // Cari ulang berkala buat nangkep player yang di-spawn ulang.
        // includeInactive = true karena player di-nonaktifkan saat masuk mobil.
        if (Time.unscaledTime >= _nextSearch)
        {
            _nextSearch = Time.unscaledTime + searchInterval;
            PlayerController[] players = FindObjectsOfType<PlayerController>(true);
            if (players != null && players.Length > 0)
            {
                _playerCache = players[0].transform;
                return _playerCache;
            }
        }

        return null;
    }
}
