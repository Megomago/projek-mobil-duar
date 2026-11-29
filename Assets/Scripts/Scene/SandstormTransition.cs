using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Transisi seamless Battlefield -> Corpbattlefield pakai badai debu.
/// Badai = "loading screen": saat layar benar-benar tertutup debu, baru
/// LoadSceneAsync("Corpbattlefield"). Setelah scene aktif, badai diredakan.
///
/// Self-bootstrapping + DontDestroyOnLoad: partikel tidak ikut hancur saat
/// scene lama di-unload (sama polanya dengan BattlefieldXRay / AudioPool).
/// </summary>
[DisallowMultipleComponent]
public class SandstormTransition : MonoBehaviour
{
    public static SandstormTransition Instance { get; private set; }

    /// <summary>True saat badai sedang jalan / scene sedang pindah.</summary>
    public bool IsBusy { get { return _busy; } }

    [Header("=== SETTINGS ===")]
    [Tooltip("Nama scene tujuan. Perhatikan huruf kecil di 'battlefield'.")]
    public string targetScene = "Corpbattlefield";

    [Min(0.1f)] public float rampIn = 1.5f;
    [Min(0f)] public float holdAtPeak = 1f;
    [Min(0.1f)] public float rampOut = 2f;
    [Min(0f)] public float maxEmission = 900f;

    ParticleSystem _storm;
    Transform _emitterRoot;
    CanvasGroup _veil;
    bool _busy;
    Coroutine _transitionRoutine;
    AsyncOperation _pendingOp;
    string _afterAbortScene;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        if (Instance != null) return;
        GameObject go = new GameObject("[SandstormTransition]");
        DontDestroyOnLoad(go);
        go.AddComponent<SandstormTransition>();
    }

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
        DontDestroyOnLoad(gameObject);
        Build();
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        if (Instance == this) Instance = null;
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        // Kalau ESC menekan garasi saat load Corpbattlefield masih pending,
        // garasi diload SETELAH scene itu benar-benar aktif (anti di-override).
        if (!string.IsNullOrEmpty(_afterAbortScene))
        {
            string next = _afterAbortScene;
            _afterAbortScene = null;
            if (scene.name != next) SceneManager.LoadScene(next);
        }

        StartCoroutine(ReattachNextFrame()); // selalu, walaupun sedang abort
    }

    private IEnumerator ReattachNextFrame()
    {
        yield return null;
        AttachToCamera();
    }

    private void Build()
    {
        // --- lapis 1: debu yang lewat dekat kamera ---
        GameObject stormGo = new GameObject("StormParticles");
        stormGo.transform.SetParent(transform, false);
        _emitterRoot = stormGo.transform;
        _storm = stormGo.AddComponent<ParticleSystem>();
        Configure(_storm);

        ParticleSystemRenderer r = stormGo.GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.Billboard;
        Material src = Resources.Load<Material>("VehicleFX/DustParticle");
        Shader sh = src != null ? null : Shader.Find("Custom/DustParticleAlpha");
        r.sharedMaterial = src != null ? new Material(src)
                         : sh != null ? new Material(sh) : null;

        // --- lapis 2: jaminan gelap 100% saat puncak badai ---
        GameObject canvasGo = new GameObject("StormVeil", typeof(Canvas), typeof(CanvasScaler));
        canvasGo.transform.SetParent(transform, false);
        Canvas canvas = canvasGo.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32000;
        CanvasScaler scaler = canvasGo.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);

        GameObject imgGo = new GameObject("Sand", typeof(RectTransform), typeof(Image));
        imgGo.transform.SetParent(canvasGo.transform, false);
        RectTransform rt = imgGo.GetComponent<RectTransform>();
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        Image img = imgGo.GetComponent<Image>();
        img.color = new Color(0.72f, 0.62f, 0.45f, 1f);
        img.raycastTarget = false;

        _veil = canvasGo.AddComponent<CanvasGroup>();
        _veil.alpha = 0f;
        _veil.blocksRaycasts = false;

        AttachToCamera();
        StartCoroutine(BusyWatchdog());
    }

    private IEnumerator BusyWatchdog()
    {
        while (true)
        {
            yield return new WaitForSecondsRealtime(10f);
            if (_busy)
            {
                Debug.LogWarning("[SandstormTransition] Busy nyangkut >10 detik — di-reset otomatis.");
                Abort();
            }
        }
    }

    private void Configure(ParticleSystem ps)
    {
        ParticleSystem.MainModule main = ps.main;
        main.loop = true;
        main.simulationSpace = ParticleSystemSimulationSpace.Local;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.5f, 1.1f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.05f, 0.2f);
        main.startColor = new Color(0.82f, 0.73f, 0.56f, 0.9f);
        main.maxParticles = 900;

        ParticleSystem.ShapeModule shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Box;
        shape.scale = new Vector3(7f, 5f, 2f);
        shape.position = new Vector3(0f, -0.3f, 0.6f);

        ParticleSystem.VelocityOverLifetimeModule vel = ps.velocityOverLifetime;
        vel.enabled = true;
        vel.space = ParticleSystemSimulationSpace.Local;
        // Semua sumbu HARUS mode yang sama (constant), kalau tidak Unity
        // komplain "Particle Velocity curves must all be in the same mode".
        vel.x = new ParticleSystem.MinMaxCurve(9f);
        vel.y = new ParticleSystem.MinMaxCurve(0f);
        vel.z = new ParticleSystem.MinMaxCurve(-11f);

        ParticleSystem.EmissionModule em = ps.emission;
        em.rateOverTime = 0f;
    }

    private void AttachToCamera()
    {
        Camera cam = Camera.main;
        if (cam == null) return;
        _emitterRoot.SetParent(transform, false); // lepas dulu dari kamera lama
        _emitterRoot.SetParent(cam.transform, false);
        _emitterRoot.localPosition = new Vector3(0f, 0f, 0.35f);
        _emitterRoot.localRotation = Quaternion.identity;
    }

    public void Play(string scene)
    {
        if (_busy || string.IsNullOrEmpty(scene)) return;
        _transitionRoutine = StartCoroutine(Transition(scene));
    }

    /// <summary>
    /// Batalkan transisi (misal ESC ditekan saat badai). Tanpa ini, _busy bisa
    /// nyangkut true kalau coroutine mati di tengah → ESC selalu diblokir.
    /// </summary>
    /// <param name="nextScene">Kalau diisi, scene itu diload setelah possible pending load selesai.</param>
    public void Abort(string nextScene = null)
    {
        // Hentikan HANYA transisi — watchdog harus tetap hidup (M1).
        if (_transitionRoutine != null)
        {
            StopCoroutine(_transitionRoutine);
            _transitionRoutine = null;
        }
        _busy = false;
        if (_veil != null) _veil.alpha = 0f;
        if (_storm != null)
        {
            ParticleSystem.EmissionModule em = _storm.emission;
            em.rateOverTime = 0f;
        }

        if (!string.IsNullOrEmpty(nextScene))
        {
            if (_pendingOp != null)
            {
                // AsyncOperation yang pending tidak bisa dibatalkan — biarkan ia
                // aktif, lalu OnSceneLoaded yang memutar ke scene tujuan ESC.
                _afterAbortScene = nextScene;
                _pendingOp.allowSceneActivation = true;
            }
            else
            {
                SceneManager.LoadScene(nextScene);
            }
        }

        #if UNITY_EDITOR
        Debug.Log("[SandstormTransition] Abort / reset busy");
        #endif
    }

    private IEnumerator Transition(string scene)
    {
        _busy = true;

        // 1) badai masuk
        float t = 0f;
        while (t < rampIn)
        {
            t += Time.unscaledDeltaTime;
            SetStorm(Mathf.SmoothStep(0f, 1f, t / rampIn));
            yield return null;
        }
        SetStorm(1f);

        // 2) lepas partikel DULU sebelum scene lama hancur
        _emitterRoot.SetParent(transform, false);

        AsyncOperation op = SceneManager.LoadSceneAsync(scene);
        _pendingOp = op;
        if (op == null)
        {
            Debug.LogError("[SandstormTransition] Scene '" + scene + "' tidak ada di Build Settings!");
            SetStorm(0f);
            _busy = false;
            yield break;
        }
        op.allowSceneActivation = false;

        float hold = 0f;
        while (!op.isDone)
        {
            hold += Time.unscaledDeltaTime;
            if (op.progress >= 0.9f && hold >= holdAtPeak)
                op.allowSceneActivation = true;
            yield return null;
        }

        yield return null; // kasih Awake/Start scene baru jalan dulu
        AttachToCamera();

        // 3) badai reda → scene 3 kelihatan
        t = 0f;
        while (t < rampOut)
        {
            t += Time.unscaledDeltaTime;
            SetStorm(1f - Mathf.SmoothStep(0f, 1f, t / rampOut));
            yield return null;
        }
        SetStorm(0f);
        _busy = false;
        _pendingOp = null;
        _transitionRoutine = null;
        #if UNITY_EDITOR
        Debug.Log("[SandstormTransition] Selesai, busy=false");
        #endif
    }

    private void SetStorm(float k)
    {
        k = Mathf.Clamp01(k);
        if (_veil != null) _veil.alpha = k;
        if (_storm == null) return;
        ParticleSystem.EmissionModule em = _storm.emission;
        em.rateOverTime = Mathf.Lerp(0f, maxEmission, k);
        ParticleSystem.MainModule main = _storm.main;
        float s = Mathf.Lerp(0.05f, 0.75f, k);
        main.startSize = new ParticleSystem.MinMaxCurve(s * 0.6f, s);
    }
}
