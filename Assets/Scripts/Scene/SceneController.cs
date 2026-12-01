using UnityEngine;
using UnityEngine.SceneManagement;

[DisallowMultipleComponent]
public class SceneController : MonoBehaviour
{
    [Header("Scene Names")]
    public string battlefieldSceneName = "Battlefield";
    public string garasiSceneName = "Garasi 2";

    // Self-bootstrapping: scene Corpbattlefield tidak punya SceneController
    // di hierarchy, jadi dibuat otomatis. Scene lain sudah punya → tidak dobel.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        if (FindObjectOfType<SceneController>() != null) return;
        GameObject go = new GameObject("[SceneController]");
        SceneController sc = go.AddComponent<SceneController>();
        sc.garasiSceneName = "Garasi 2";
        #if UNITY_EDITOR
        Debug.Log("[SceneController] Auto-created di scene: "
                  + UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
        #endif
    }

    private int _lastEscFrame = -1;

    void Update()
    {
        // Cursor sedang di-lock Engine (VehicleCamera) sering "memakan" ESC di Editor.
        // OnGUI di bawah jadi jalur kedua kalau Input.GetKeyDown nggak nyampe.
        if (Input.GetKeyDown(KeyCode.Escape))
            HandleEsc();
    }

    private void OnGUI()
    {
        Event e = Event.current;
        if (e != null && e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            HandleEsc();
    }

    private void HandleEsc()
    {
        if (_lastEscFrame == Time.frameCount) return; //hindari double-call Update+OnGUI
        _lastEscFrame = Time.frameCount;

        #if UNITY_EDITOR
        Debug.Log("[SceneController] ESC @ " + UnityEngine.SceneManagement.SceneManager.GetActiveScene().name
                  + " busy=" + (SandstormTransition.Instance != null && SandstormTransition.Instance.IsBusy));
        #endif

        // Lepas cursor SEBELUM apa pun, supaya VehicleCamera nggak sempat
        // mengunci lagi di frame yang sama (jalur busy maupun normal).
        PrepareGarageCursor();

        SandstormTransition storm = SandstormTransition.Instance;
        if (storm != null && (storm.IsBusy || storm.HasPendingSceneLoad))
        {
            storm.Abort("Garasi 2");
            return; // Abort yang akan load garasi setelah pending scene selesai
        }

        GoToGarasi();
    }

    private static void PrepareGarageCursor()
    {
        // Ke Garasi = keluar dari sesi battle. Buang snapshot handoff supaya
        // entry Battlefield berikutnya selalu spawn normal, bukan seamless.
        SceneHandoff.Reset();

        VehicleCamera.SuppressCursorLock = true;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    // Fungsi ini dipanggil dari Button 1 di scene Garasi
    public void GoToBattlefield()
    {
        // ESC/UI yang dobel jangan sampai mengantri load scene yang sama.
        if (SceneManager.GetActiveScene().name == battlefieldSceneName) return;

        #if UNITY_EDITOR
        Debug.Log("Pindah ke scene: " + battlefieldSceneName);
        #endif
        SceneManager.LoadScene(battlefieldSceneName);
    }

    // Fungsi ini dipanggil untuk kembali ke Garasi (bisa dipanggil via UI Button custom)
    public void GoToGarasi()
    {
        // Kalau sudah di garasi, cukup lepas cursor — jangan reload scene yang
        // sama (source load dobel inilah yang bikin ESC mati setelah beberapa
        // kali pindah scene).
        if (SceneManager.GetActiveScene().name == garasiSceneName)
        {
            PrepareGarageCursor();
            return;
        }

        #if UNITY_EDITOR
        Debug.Log("Kembali ke scene: " + garasiSceneName);
        #endif
        
        // Buka kembali kursor agar bisa klik UI di Garasi
        PrepareGarageCursor();

        // Bisa juga menggunakan SceneManager.LoadScene(0) jika Garasi ada di index 0 pada Build Settings
        SceneManager.LoadScene(garasiSceneName);
    }
}
