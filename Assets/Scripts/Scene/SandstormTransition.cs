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

    // Tahap transisi. Dipakai BusyWatchdog supaya dia bisa membedakan
    // "badai masih ramp-in" (cepat) vs "scene sedang di-load" (boleh lama).
    const int StageIdle = 0;
    const int StageRampIn = 1;
    const int StageLoading = 2;
    const int StageAudio = 3;
    const int StageRampOut = 4;
    int _stage = StageIdle;
    bool _aborted;

    // --- 2D audio bridge (tidak ikut scene, spatialBlend = 0) ---
    AudioSource _bridgeSource;
    EngineAudio _originEngineAudio;
    AudioSource _originCarSource;
    EngineAudio _destinationEngineAudio;
    bool _bridgeActive;
    bool _destinationAudioReady;
    float _bridgeTargetVolume;

    public bool IsAudioBridgeActive { get { return _bridgeActive; } }

    /// <summary>True kalau masih ada LoadSceneAsync yang belum aktif.</summary>
    public bool HasPendingSceneLoad { get { return _pendingOp != null && !_pendingOp.isDone; } }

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

            // Scene perantara (mis. Corpbattlefield) sempat Awake dan me-reset
            // SuppressCursorLock. Tegaskan lagi: kita sedang menuju garasi, jadi
            // cursor harus tetap bebas dan tidak dikunci VehicleCamera perantara.
            VehicleCamera.SuppressCursorLock = true;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;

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
        // 2D bridge: tidak bergantung pada AudioListener scene mana pun.
        _bridgeSource = gameObject.AddComponent<AudioSource>();
        _bridgeSource.playOnAwake = false;
        _bridgeSource.loop = true;
        _bridgeSource.dopplerLevel = 0f;
        _bridgeSource.spatialBlend = 0f;
        _bridgeSource.volume = 0f;

        BuildStormParticles();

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
        float stall = 0f;
        int lastStage = -1;
        float lastProgress = -1f;

        while (true)
        {
            yield return null;

            if (!_busy)
            {
                stall = 0f;
                lastStage = -1;
                lastProgress = -1f;
                continue;
            }

            // Progress nyata = ganti tahap atau progress load naik. Selama ada
            // progress, transisi TIDAK dianggap nyangkut (scene gede boleh lama).
            float progress = _pendingOp != null ? _pendingOp.progress : -1f;
            bool changed = _stage != lastStage || Mathf.Abs(progress - lastProgress) > 0.001f;
            lastStage = _stage;
            lastProgress = progress;
            if (changed)
            {
                stall = 0f;
                continue;
            }

            // PENTING: pakai waktu simulasi, bukan WaitForSecondsRealtime.
            // Kalau pakai realtime, frame hitch panjang (GC / streaming aset di
            // mesin lambat) bikin watchdog mikir "10 detik lewat" padahal badai
            // baru kelihatan ~0.2 detik (unscaledDeltaTime per frame di-clamp).
            // Itu yang dulu memotong transisi sebelum LoadSceneAsync sempat jalan.
            stall += Mathf.Min(Time.unscaledDeltaTime, 0.25f);

            // Loading scene boleh lama; tahap lain harus cepat.
            float limit = _stage == StageLoading ? 120f : 30f;
            if (stall >= limit)
            {
                Debug.LogWarning("[SandstormTransition] Busy nyangkut >" + limit.ToString("F0")
                                 + " dtk (stage=" + _stage + ") — di-reset otomatis.");
                stall = 0f;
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

    private void BuildStormParticles()
    {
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
    }

    private void DetachFromCamera()
    {
        // Jangan panggil SetParent pada Transform yang sudah hancur.
        if (_emitterRoot == null) return;
        _emitterRoot.SetParent(transform, false);
    }

    private void AttachToCamera()
    {
        Camera cam = Camera.main;
        if (cam == null) return;

        // Saat ESC meng-abort transisi, partikel bisa ikut hancur bersama
        // kamera lama. Unity null-check saja tidak cukup untuk objek yang
        // sudahDestroy → rebuild dulu kalau perlu.
        if (_emitterRoot == null || _storm == null)
            BuildStormParticles();

        if (_emitterRoot == null) return;
        _emitterRoot.SetParent(transform, false); // lepas dulu dari kamera lama
        _emitterRoot.SetParent(cam.transform, false);
        _emitterRoot.localPosition = new Vector3(0f, 0f, 0.35f);
        _emitterRoot.localRotation = Quaternion.identity;
    }

    // =====================================================================
    // AUDIO BRIDGE — 2D, menempel di DontDestroyOnLoad, bukan di mobil
    // =====================================================================

    private bool TryStartBridge()
    {
        if (_bridgeSource == null) return false;
        if (!SceneHandoff.WasDriving || !SceneHandoff.EngineRunning) return false;

        _originEngineAudio = SceneHandoff.ActiveEngineAudio;
        if (_originEngineAudio == null || _originEngineAudio.engineAudioSource == null) return false;

        _originCarSource = _originEngineAudio.engineAudioSource;
        AudioClip clip = _originCarSource.clip;
        if (clip == null) return false;

        _bridgeSource.clip = clip;
        _bridgeSource.timeSamples = _originCarSource.timeSamples;
        _bridgeSource.pitch = _originCarSource.pitch;
        _bridgeTargetVolume = _originEngineAudio.CurrentTargetVolume;
        _bridgeSource.volume = 0f;
        _bridgeSource.Play();
        _bridgeActive = true;
        return true;
    }

    /// <summary>Mirror pitch/volume mobil asal selama badai masuk.</summary>
    private void MirrorBridgeToOrigin(float k)
    {
        if (!_bridgeActive || _originEngineAudio == null || _originCarSource == null) return;

        _bridgeTargetVolume = _originEngineAudio.CurrentTargetVolume;
        _bridgeSource.pitch = _originCarSource.pitch;
        _bridgeSource.volume = Mathf.Lerp(0f, _bridgeTargetVolume, k);
        // EngineAudio.Update tetap jalan & tracking RPM; multiplier yang turun
        // bikin source asal ikut fade tanpa mengubah logika pitch-nya.
        _originEngineAudio.volumeMultiplier = 1f - k;
    }

    /// <summary>Dipanggil tepat saat veil 100%, sebelum scene diaktifkan.</summary>
    private void LockBridgeBeforeActivation()
    {
        if (!_bridgeActive || _originCarSource == null) return;

        // Rekam posisi waveform SEBELUM source lama dimatikan.
        _bridgeSource.timeSamples = _originCarSource.timeSamples;
        _bridgeSource.pitch = _originCarSource.pitch;
        _bridgeSource.volume = _bridgeTargetVolume;

        SceneHandoff.EngineAudioTimeSamples = _bridgeSource.timeSamples;
        SceneHandoff.EngineAudioClip = _bridgeSource.clip;

        _originEngineAudio.volumeMultiplier = 0f;
        _originEngineAudio.enabled = false; // jangan biarkan Update() restart source
        _originCarSource.volume = 0f;
        _originCarSource.Stop();
    }

    /// <summary>Dipanggil BattlefieldManager setelah EngineAudio scene baru sync.</summary>
    public void NotifyDestinationAudioReady(EngineAudio engine)
    {
        if (!_bridgeActive) return;
        _destinationEngineAudio = engine;
        _destinationAudioReady = true;
    }

    private IEnumerator CrossfadeBridgeToDestination()
    {
        EngineAudio dest = _destinationEngineAudio;
        if (dest == null || dest.engineAudioSource == null)
        {
            StopBridge();
            yield break;
        }

        float startBridge = _bridgeSource.volume;
        float end = dest.CurrentTargetVolume * dest.volumeMultiplier;
        const float duration = 0.3f;
        float t = 0f;
        while (t < duration)
        {
            t += Time.unscaledDeltaTime;
            float k = Mathf.SmoothStep(0f, 1f, t / duration);
            _bridgeSource.volume = Mathf.Lerp(startBridge, 0f, k);
            dest.SetHandoffVolume(Mathf.Lerp(0f, end, k));
            yield return null;
        }
        dest.SetHandoffVolume(end);
        dest.EndHandoff();
        StopBridge();
    }

    private void StopBridge()
    {
        if (_bridgeSource != null)
        {
            _bridgeSource.Stop();
            _bridgeSource.clip = null;
            _bridgeSource.volume = 0f;
        }
        _bridgeActive = false;
        _destinationAudioReady = false;
        _destinationEngineAudio = null;
        _originCarSource = null;
        _originEngineAudio = null;
    }

    private IEnumerator FadeOutBridgeAfterAbort()
    {
        float startBridge = _bridgeSource != null ? _bridgeSource.volume : 0f;
        EngineAudio origin = _originEngineAudio;
        float startMul = origin != null ? origin.volumeMultiplier : 1f;

        const float duration = 0.25f;
        float t = 0f;
        while (t < duration)
        {
            t += Time.unscaledDeltaTime;
            float k = Mathf.SmoothStep(0f, 1f, t / duration);
            if (_bridgeSource != null) _bridgeSource.volume = Mathf.Lerp(startBridge, 0f, k);
            if (origin != null) origin.volumeMultiplier = Mathf.Lerp(startMul, 1f, k);
            yield return null;
        }

        if (origin != null)
        {
            origin.volumeMultiplier = 1f;
            origin.enabled = true; // Enable() tidak overwrite volume yang sudah di-set
        }
        StopBridge();
    }

    /// <summary>
    /// Mulai transisi. Return false kalau sedang sibuk / scene tidak valid,
    /// supaya trigger tahu transisi TIDAK jadi jalan (jangan dikunci sekali).
    /// </summary>
    public bool Play(string scene)
    {
        if (_busy || string.IsNullOrEmpty(scene)) return false;

        if (!Application.CanStreamedLevelBeLoaded(scene))
        {
            Debug.LogError("[SandstormTransition] Scene '" + scene
                           + "' tidak ada di Build Settings — transisi dibatalkan.");
            return false;
        }

        _stage = StageIdle;
        _aborted = false;
        _busy = true;
        _transitionRoutine = StartCoroutine(Transition(scene));
        return true;
    }

    /// <summary>
    /// Batalkan transisi (misal ESC ditekan saat badai). Tanpa ini, _busy bisa
    /// nyangkut true kalau coroutine mati di tengah → ESC selalu diblokir.
    /// </summary>
    /// <param name="nextScene">Kalau diisi, scene itu diload setelah possible pending load selesai.</param>
    public void Abort(string nextScene = null)
    {
        bool leavingScene = !string.IsNullOrEmpty(nextScene);
        bool pendingWillActivate = _pendingOp != null && !_pendingOp.isDone;

        // Reset state handoff kalau memang batal total / pindah ke Garasi.
        // TAPI kalau abort terjadi saat load scene tujuan masih pending (mis.
        // watchdog), scene itu tetap akan aktif — biarkan handoff-nya hidup
        // supaya player tetap masuk mobil, bukan spawn jalan kaki.
        if (leavingScene || !pendingWillActivate)
            SceneHandoff.Reset();

        // Cursor bebas dipakai saat abort. Kalau abort TIDAK pindah scene
        // (mis. watchdog reset), jangan suppress permanen — gameplay harus
        // kembali mengunci cursor. Kalau pindah scene, suppress sampai scene
        // tujuan benar-benar aktif supaya VehicleCamera tidak mengunci ulang.
        VehicleCamera.SuppressCursorLock = leavingScene;
        if (leavingScene)
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        // Tandai abort SEBELUM StopCoroutine: kalau Unity sempat menjalankan
        // blok finally, cleanup-nya tidak boleh menimpa fade-out bridge.
        _aborted = true;

        // Hentikan HANYA transisi — watchdog harus tetap hidup (M1).
        if (_transitionRoutine != null)
        {
            StopCoroutine(_transitionRoutine);
            _transitionRoutine = null;
        }
        _busy = false;
        _stage = StageIdle;

        // ESC saat rampIn: kembalikan volume EngineAudio mobil asal, fade bridge
        // keluar, baru Stop(). Tidak langsung mematikan sumber mobil asal.
        if (_bridgeActive) StartCoroutine(FadeOutBridgeAfterAbort());

        DetachFromCamera(); // partikel jangan ikut hancur bareng kamera lama
        if (_veil != null) _veil.alpha = 0f;
        if (_storm != null)
        {
            ParticleSystem.EmissionModule em = _storm.emission;
            em.rateOverTime = 0f;
        }

        // AsyncOperation yang pending TIDAK bisa dibatalkan. Kalau dibiarkan
        // dengan allowSceneActivation=false, load berikutnya (garasi) bisa
        // ikut nyangkut setelah beberapa kali pindah scene. Aktifkan selalu.
        if (_pendingOp != null && !_pendingOp.isDone)
            _pendingOp.allowSceneActivation = true;

        if (!string.IsNullOrEmpty(nextScene))
        {
            if (_pendingOp != null && !_pendingOp.isDone)
            {
                // OnSceneLoaded yang akan memutar ke scene tujuan ESC.
                _afterAbortScene = nextScene;
            }
            else
            {
                _pendingOp = null;
                SceneManager.LoadScene(nextScene);
            }
        }
        else
        {
            _afterAbortScene = null;
        }

        #if UNITY_EDITOR
        Debug.Log("[SandstormTransition] Abort / reset busy");
        #endif
    }

    private IEnumerator Transition(string scene)
    {
        bool useBridge = false;
        bool completed = false;

        // try/finally: kalau ada exception di tengah transisi (atau coroutine
        // mati karena hal lain), layar TIDAK boleh tetap ketutup badai dan
        // _busy TIDAK boleh nyangkut. Dulu kasus ini bikin trigger mati total
        // sampai watchdog 10 detik dan scene tidak pernah ke-load.
        try
        {
            useBridge = TryStartBridge();

            // 1) badai masuk — mobil asal tetap tracking live RPM, bridge ikut naik
            _stage = StageRampIn;
            float t = 0f;
            while (t < rampIn)
            {
                t += Time.unscaledDeltaTime;
                float k = Mathf.SmoothStep(0f, 1f, t / rampIn);
                SetStorm(k);
                if (useBridge) MirrorBridgeToOrigin(k);
                yield return null;
            }
            SetStorm(1f);

            if (useBridge)
            {
                MirrorBridgeToOrigin(1f);
                // Veil 100% → kunci waveform & matikan source lama SEBELUM scene aktif.
                LockBridgeBeforeActivation();
            }

            // 2) lepas partikel DULU sebelum scene lama hancur
            DetachFromCamera();

            _stage = StageLoading;
            AsyncOperation op = SceneManager.LoadSceneAsync(scene);
            _pendingOp = op;
            if (op == null)
            {
                Debug.LogError("[SandstormTransition] Scene '" + scene + "' gagal di-load!");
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

            // Tunggu EngineAudio scene tujuan BENAR-BENAR nyala & timeSamples-nya
            // tersinkron. Jangan balap dengan ApplySeamlessNextFrame's yield return null.
            if (useBridge)
            {
                _stage = StageAudio;
                float wait = 0f;
                while (!_destinationAudioReady && wait < 5f)
                {
                    wait += Time.unscaledDeltaTime;
                    yield return null;
                }
                yield return CrossfadeBridgeToDestination();
            }

            // 3) badai reda → scene 3 kelihatan
            _stage = StageRampOut;
            t = 0f;
            while (t < rampOut)
            {
                t += Time.unscaledDeltaTime;
                SetStorm(1f - Mathf.SmoothStep(0f, 1f, t / rampOut));
                yield return null;
            }
            SetStorm(0f);
            completed = true;
        }
        finally
        {
            // Jangan pernah biarkan AsyncOperation pending dengan
            // allowSceneActivation=false — load berikutnya bisa ikut nyangkut.
            if (_pendingOp != null && !_pendingOp.isDone)
                _pendingOp.allowSceneActivation = true;

            if (!completed && !_aborted)
            {
                // Transisi gagal di tengah jalan: matikan badai supaya scene
                // tujuan tidak tertutup selamanya, dan lepas partikel dari
                // kamera lama. (Kalau selesai normal, emitter HARUS tetap
                // menempel di kamera untuk transisi berikutnya.)
                SetStorm(0f);
                DetachFromCamera();
                if (useBridge && _bridgeActive) StopBridge();
            }

            _busy = false;
            _pendingOp = null;
            _transitionRoutine = null;
            _stage = StageIdle;
            _aborted = false;

            #if UNITY_EDITOR
            Debug.Log("[SandstormTransition] Selesai, busy=false");
            #endif
        }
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
