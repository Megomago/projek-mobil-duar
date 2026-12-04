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

    private void Reset()
    {
        Collider c = GetComponent<Collider>();
        if (c != null) c.isTrigger = true;
    }

    private void OnTriggerEnter(Collider other)
    {
        if (_fired && triggerOnce) return;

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

        if (SandstormTransition.Instance == null)
        {
            Debug.LogError("[SandstormTrigger] SandstormTransition tidak ditemukan!");
            return;
        }

        _fired = true;

        // Rekam state mobil SEBELUM badai/scene berubah (kecepatan, RPM, gir, dll).
        SceneHandoff.CaptureFromScene();

        SandstormTransition.Instance.Play(targetScene);

        #if UNITY_EDITOR
        Debug.Log("[SandstormTrigger] Badai dipicu → " + targetScene);
        #endif
    }
}
