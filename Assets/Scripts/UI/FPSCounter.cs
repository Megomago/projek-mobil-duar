using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// FPSCounter - menampilkan FPS kecil di pojok kiri atas scene Battlefield/Corpbattlefield.
/// Self-bootstrapping: otomatis muncul tanpa perlu di-drag ke scene (jalan di editor & build).
///
/// PENTING: counter punya Canvas sendiri yang DontDestroyOnLoad, tidak menumpang
/// Canvas scene. Dulu label ditempel ke Canvas scene (atau Canvas badai yang punya
/// CanvasGroup alpha 0) sehingga ikut hancur/invisible saat pindah scene.
/// </summary>
public class FPSCounter : MonoBehaviour
{
    private static readonly string[] TARGET_SCENES = { "Battlefield", "Corpbattlefield" };

    [Header("=== SETTINGS ===")]
    [Tooltip("Interval refresh tampilan (detik) — kecil = responsif, besar = angka stabil")]
    public float updateInterval = 0.5f;
    [Tooltip("Ukuran font")]
    public float fontSize = 14f;
    [Tooltip("Sorting order Canvas FPS. 32100 = di atas veil badai (32000) supaya tetap kelihatan saat transisi.")]
    public int sortingOrder = 32100;

    private static FPSCounter _instance;
    private TextMeshProUGUI _text;
    private float _elapsed;
    private int _frames;
    private float _currentFps;

    // Domain reload bisa dimatikan lewat "Enter Play Mode Options". Tanpa reset ini,
    // static Instance bisa menunjuk objek mati dari sesi sebelumnya.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        _instance = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        // Anti dobel subscribe kalau domain reload dimatikan.
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
        RefreshForScene(SceneManager.GetActiveScene().name);
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        RefreshForScene(scene.name);
    }

    private static void RefreshForScene(string sceneName)
    {
        bool isTargetScene = System.Array.IndexOf(TARGET_SCENES, sceneName) >= 0;

        // Unity "fake null": objek yang sudah dihancurkan tetap terlihat bukan null
        // kalau diakses lewat field statis. Cek komponen + gameObject-nya.
        if (_instance != null && _instance.gameObject == null)
            _instance = null;

        if (isTargetScene)
        {
            if (_instance == null)
            {
                GameObject go = new GameObject("[FPSCounter]");
                // Ikut lintas scene supaya tidak hancur saat badai mengganti scene.
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<FPSCounter>();
            }
        }
        else if (_instance != null)
        {
            Destroy(_instance.gameObject);
            _instance = null;
        }
    }

    private void Awake()
    {
        _text = BuildLabel(CreateOverlayCanvas());
    }

    private TextMeshProUGUI BuildLabel(Canvas canvas)
    {
        GameObject labelObj = new GameObject("FPS_Label");
        labelObj.transform.SetParent(canvas.transform, false);

        RectTransform rect = labelObj.AddComponent<RectTransform>();
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(10f, -10f);
        rect.sizeDelta = new Vector2(120f, 24f);

        TextMeshProUGUI tmp = labelObj.AddComponent<TextMeshProUGUI>();
        tmp.fontSize = fontSize;
        tmp.alignment = TextAlignmentOptions.TopLeft;
        tmp.raycastTarget = false;
        tmp.outlineWidth = 0.15f;
        tmp.outlineColor = new Color(0f, 0f, 0f, 0.75f);
        tmp.text = "... FPS";
        return tmp;
    }

    private Canvas CreateOverlayCanvas()
    {
        GameObject canvasObj = new GameObject("FPS_Canvas", typeof(Canvas), typeof(CanvasScaler));
        canvasObj.transform.SetParent(transform, false);

        Canvas canvas = canvasObj.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = sortingOrder;

        CanvasScaler scaler = canvasObj.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        return canvas;
    }

    private void Update()
    {
        _frames++;
        _elapsed += Time.unscaledDeltaTime;

        if (_elapsed >= updateInterval)
        {
            _currentFps = _frames / Mathf.Max(_elapsed, 0.0001f);
            _frames = 0;
            _elapsed = 0f;
            RefreshLabel();
        }
    }

    private void RefreshLabel()
    {
        if (_text == null) return;

        int fps = Mathf.RoundToInt(_currentFps);
        _text.SetText("{0} FPS", fps);
        _text.color = fps >= 50
            ? new Color(0.5f, 1f, 0.5f)
            : (fps >= 30 ? new Color(1f, 0.9f, 0.4f) : new Color(1f, 0.45f, 0.45f));
    }
}
