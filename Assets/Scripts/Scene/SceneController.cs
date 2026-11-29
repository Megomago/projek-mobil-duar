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

        if (SandstormTransition.Instance != null && SandstormTransition.Instance.IsBusy)
        {
            SandstormTransition.Instance.Abort("Garasi 2");
            return; // Abort yang akan load garasi setelah pending scene selesai
        }

        GoToGarasi();
    }

    // Fungsi ini dipanggil dari Button 1 di scene Garasi
    public void GoToBattlefield()
    {
        #if UNITY_EDITOR
        Debug.Log("Pindah ke scene: " + battlefieldSceneName);
        #endif
        SceneManager.LoadScene(battlefieldSceneName);
    }

    // Fungsi ini dipanggil untuk kembali ke Garasi (bisa dipanggil via UI Button custom)
    public void GoToGarasi()
    {
        #if UNITY_EDITOR
        Debug.Log("Kembali ke scene: " + garasiSceneName);
        #endif
        
        // Buka kembali kursor agar bisa klik UI di Garasi
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;

        // Bisa juga menggunakan SceneManager.LoadScene(0) jika Garasi ada di index 0 pada Build Settings
        SceneManager.LoadScene(garasiSceneName);
    }
}
