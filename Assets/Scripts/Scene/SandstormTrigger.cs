using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Trigger badai debu. Tempelkan di GameObject yang punya Collider dengan
/// centangan "Is Trigger" (di Battlefield, di ujung rute gurun).
///
/// Saat player / mobil masuk trigger → SandstormTransition yang menutup layar
/// dan memuat scene Corpbattlefield.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Collider))]
[AddComponentMenu("NNTI/Scene/Sandstorm Trigger")]
public class SandstormTrigger : MonoBehaviour
{
    [Tooltip("Nama scene tujuan. Huruf 'b' kecil: Corpbattlefield.")]
    public string targetScene = "Corpbattlefield";

    [Tooltip("Cuma fired sekali (disarankan).")]
    public bool triggerOnce = true;

    private bool _fired;

    // Jeda kecil sebelum trigger boleh mencoba lagi (mis. transisi masih
    // pending / baru di-abort). Nyegah spam Play tiap physics frame.
    private float _nextRetryTime;
    private float _lastErrorLogTime;

    private void Reset()
    {
        Collider c = GetComponent<Collider>();
        if (c != null) c.isTrigger = true;
    }

    private void Update()
    {
        // Kalau transisi batal (mis. di-abort watchdog / ESC) dan scene TETAP
        // sama, buka lagi trigger-nya. Dulu _fired tetap true → player yang
        // gagal ke-teleport tidak akan pernah bisa memicu badai lagi.
        if (!_fired) return;

        SandstormTransition storm = SandstormTransition.Instance;
        if (storm == null) return;
        if (storm.IsBusy || storm.HasPendingSceneLoad) return;

        if (SceneManager.GetActiveScene().name != targetScene)
            _fired = false;
    }

    private void OnTriggerEnter(Collider other)
    {
        TryTrigger(other);
    }

    // Jaring pengaman: kalau OnTriggerEnter kena saat transisi lain masih
    // sibuk (Play ditolak), coba lagi selama mobil masih di dalam trigger.
    private void OnTriggerStay(Collider other)
    {
        if (!_fired) TryTrigger(other);
    }

    private void TryTrigger(Collider other)
    {
        if (_fired && triggerOnce) return;
        if (Time.unscaledTime < _nextRetryTime) return;

        // Scene 3 sekarang kloningan Battlefield → trigger-nya ikut ke-copy.
        // Jangan sampai scene baru langsung memicu transisi ke dirinya sendiri.
        if (SceneManager.GetActiveScene().name == targetScene) return;

        // Saat nyetir yang masuk trigger biasanya collider mobil, bukan capsule player.
        // JANGAN pakai sembarang VehicleController: mobil AI/bot yang lewat juga
        // punya VehicleController dan bisa memicu pindah scene tanpa player.
        PlayerController player = other.GetComponent<PlayerController>();
        if (player == null) player = other.GetComponentInParent<PlayerController>();
        bool isPlayer = player != null && player.gameObject.activeInHierarchy;

        if (!isPlayer)
        {
            VehicleController vc = other.GetComponentInParent<VehicleController>();
            if (vc != null)
            {
                VehicleEntry entry = vc.GetComponent<VehicleEntry>();
                if (entry == null) entry = vc.GetComponentInParent<VehicleEntry>();
                isPlayer = entry != null && VehicleEntry.ActiveVehicle == entry;
            }
        }
        if (!isPlayer) return;

        SandstormTransition storm = SandstormTransition.Instance;
        if (storm == null)
        {
            if (Time.unscaledTime - _lastErrorLogTime > 2f)
            {
                _lastErrorLogTime = Time.unscaledTime;
                Debug.LogError("[SandstormTrigger] SandstormTransition tidak ditemukan!");
            }
            return;
        }

        // Jangan tandai _fired sebelum transisi benar-benar jalan. Kalau Play
        // ditolak (busy / scene belum siap), trigger harus tetap hidup.
        if (storm.IsBusy || storm.HasPendingSceneLoad)
        {
            _nextRetryTime = Time.unscaledTime + 0.25f;
            return;
        }

        // Rekam state mobil SEBELUM badai/scene berubah (kecepatan, RPM, gir, dll).
        SceneHandoff.CaptureFromScene();

        if (!storm.Play(targetScene))
        {
            // Play bisa menolak kalau scene target tidak ada di Build Settings.
            SceneHandoff.Reset();
            _nextRetryTime = Time.unscaledTime + 0.5f;
            return;
        }

        _fired = true;

        #if UNITY_EDITOR
        Debug.Log("[SandstormTrigger] Badai dipicu → " + targetScene);
        #endif
    }
}
