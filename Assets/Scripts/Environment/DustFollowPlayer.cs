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
    float _nextSearch;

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
        if (target == null) return; // belum ada target → biarkan posisi apa adanya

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

        if (_playerCache != null && _playerCache.gameObject.activeInHierarchy)
            return _playerCache;

        // Cari ulang berkala buat nangkep player yang di-spawn ulang
        // (BattlefieldManager / pindah scene).
        if (Time.unscaledTime >= _nextSearch)
        {
            _nextSearch = Time.unscaledTime + searchInterval;
            PlayerController pc = FindObjectOfType<PlayerController>();
            if (pc != null)
            {
                _playerCache = pc.transform;
                return _playerCache;
            }
        }

        return null;
    }
}
