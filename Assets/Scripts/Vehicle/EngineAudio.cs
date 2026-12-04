using UnityEngine;

/// <summary>
/// EngineAudio - Sinkronisasi suara mesin dengan RPM
/// Pasangkan pada GameObject yang sama dengan VehicleController
/// </summary>
[RequireComponent(typeof(VehicleController))]
public class EngineAudio : MonoBehaviour
{
    [Header("=== ENGINE SOUND ===")]
    public AudioSource engineAudioSource;

    [Header("=== STARTER SOUND ===")]
    [Tooltip("Suara dinamo starter (non-looping clip)")]
    public AudioSource starterAudioSource;

    [Tooltip("Pitch terendah (idle RPM)")]
    public float minPitch = 0.6f;
    [Tooltip("Pitch tertinggi (max RPM)")]
    public float maxPitch = 2.8f;

    [Tooltip("Volume saat idle")]
    [Range(0f, 1f)] public float idleVolume = 0.3f;
    [Tooltip("Volume saat full throttle")]
    [Range(0f, 1f)] public float maxVolume = 1.0f;

    [Header("=== 3D AUDIO (JARAK SUARA) ===")]
    [Tooltip("1 = 3D penuh (mengecil kalau jauh). 0 = 2D (kedengaran jelas di mana-mana).")]
    [Range(0f, 1f)] public float engineSpatialBlend = 1f;

    [Tooltip("Jarak suara mesin masih 100% volume. Bikin >= jarak kamera (6m) biar mesin mobil sendiri tetap jelas.")]
    public float engineMinDistance = 8f;

    [Tooltip("Jarak maksimal suara mesin masih terdengar sebelum hilang total.")]
    public float engineMaxDistance = 60f;

    private VehicleController _vc;
    private float _fadeSpeed = 2.5f;
    private bool _prevEngineRunning;

    [Tooltip("Dipakai transisi badai: 1 = normal, 0 = source mobil di-mute sementara.")]
    [HideInInspector] public float volumeMultiplier = 1f;

    // Selama window ini Update() tidak menulis volume (crossfade dipegang SandstormTransition).
    private float _handoffUntil;

    /// <summary>Volume target mentah sebelum multiplier/penghalus (dipakai bridge untuk mirror).</summary>
    public float CurrentTargetVolume
    {
        get
        {
            if (_vc == null || engineAudioSource == null || !_vc.engineRunning) return 0f;
            float rpmNorm = Mathf.Clamp01(_vc.currentRPM / Mathf.Max(1f, _vc.engine.maxRPM));
            return Mathf.Clamp(Mathf.Lerp(idleVolume, maxVolume, rpmNorm)
                               + _vc.throttleInput * 0.15f, idleVolume, maxVolume);
        }
    }

    private void Awake()
    {
        _vc = GetComponent<VehicleController>();
        // PENTING: selalu mulai silent. Jangan pernah auto-Play di Awake berdasarkan
        // _vc.engineRunning — nilai itu belum valid di sini karena execution order
        // Awake antar komponen tidak dijamin (prefab juga bisa ke-save dengan
        // engineRunning=1). Kalau sempat Play sekilas, kedengaran bocor pas spawn.
        // Engine yang benar-benar nyala akan di-Play oleh Update() di frame berikutnya.
        if (engineAudioSource != null)
        {
            engineAudioSource.loop = true;
            engineAudioSource.playOnAwake = false;
            engineAudioSource.dopplerLevel = 0f;

            // PENTING: AudioSource di prefab kendaraan kebanyakan spatialBlend-nya 0 (2D),
            // jadi suara mesin tetap full volume sejauh apa pun. Paksa jadi 3D biar
            // mengecil/hilang sesuai jarak.
            engineAudioSource.spatialBlend = engineSpatialBlend;
            engineAudioSource.rolloffMode = AudioRolloffMode.Linear;
            engineAudioSource.minDistance = Mathf.Max(1f, engineMinDistance);
            engineAudioSource.maxDistance = Mathf.Max(engineAudioSource.minDistance + 1f, engineMaxDistance);
            engineAudioSource.volume = 0f;
            engineAudioSource.pitch = minPitch * 0.3f;
            engineAudioSource.Stop();
        }

        if (starterAudioSource != null)
        {
            starterAudioSource.playOnAwake = false;
            starterAudioSource.dopplerLevel = 0f;
            starterAudioSource.spatialBlend = engineSpatialBlend;
            starterAudioSource.rolloffMode = AudioRolloffMode.Linear;
            starterAudioSource.minDistance = Mathf.Max(1f, engineMinDistance);
            starterAudioSource.maxDistance = Mathf.Max(starterAudioSource.minDistance + 1f, engineMaxDistance);
            starterAudioSource.Stop();
        }

        _prevEngineRunning = false;
    }

    private void Start()
    {
        // Guard kedua: saat Start semua Awake sudah jalan sehingga
        // _vc.engineRunning sudah definitif. Pastikan tetap silent kalau mesin mati.
        if (_vc != null && !_vc.engineRunning && engineAudioSource != null)
        {
            engineAudioSource.volume = 0f;
            if (engineAudioSource.isPlaying)
                engineAudioSource.Stop();
        }
        if (_vc != null)
            _prevEngineRunning = _vc.engineRunning;
    }

    /// <summary>
    /// Dipanggil setelah engine di-set dari handoff lintas scene supaya suara
    /// starter tidak tersiar padahal mesin sudah menyala sejak awal.
    /// </summary>
    /// <summary>
    /// Dipanggil BattlefieldManager setelah handoff. timeSamples/clip diambil
    /// dari audio bridge supaya waveform tidak restart dari 0 saat scene ganti.
    /// suppressUpdate = true saat bridge sedang crossfade (SandstormTransition
    /// yang mengatur volume lewat SetHandoffVolume).
    /// </summary>
    public void SyncEngineState(int timeSamples = -1, AudioClip clipOverride = null, bool suppressUpdate = false)
    {
        if (_vc == null) _vc = GetComponent<VehicleController>();
        if (_vc == null) return;

        _prevEngineRunning = _vc.engineRunning;
        if (!_vc.engineRunning || engineAudioSource == null) return;

        if (clipOverride != null && engineAudioSource.clip != clipOverride)
            engineAudioSource.clip = clipOverride;

        if (!engineAudioSource.isPlaying)
        {
            engineAudioSource.volume = 0f;
            engineAudioSource.Play();
        }

        // Set timeSamples SETELAH Play() — kalau sebelum, Unity reset ke 0.
        if (timeSamples >= 0 && engineAudioSource.clip != null)
        {
            int total = engineAudioSource.clip.samples;
            engineAudioSource.timeSamples = total > 0 ? timeSamples % total : 0;
        }

        float rpmNorm = Mathf.Clamp01(_vc.currentRPM / Mathf.Max(1f, _vc.engine.maxRPM));
        engineAudioSource.pitch = Mathf.Lerp(minPitch, maxPitch, rpmNorm);

        if (suppressUpdate)
        {
            _handoffUntil = Time.unscaledTime + 0.6f;
            engineAudioSource.volume = 0f; // crossfade bridge yang naikkan
        }
        else
        {
            _handoffUntil = 0f;
            engineAudioSource.volume = CurrentTargetVolume * volumeMultiplier;
        }
    }

    /// <summary>Dipanggil SandstormTransition tiap frame saat crossfade bridge → 3D.</summary>
    public void SetHandoffVolume(float volume)
    {
        if (engineAudioSource == null) return;
        engineAudioSource.volume = volume;
        _handoffUntil = Time.unscaledTime + 0.1f;
    }

    /// <summary>Selesai crossfade — kembalikan kontrol volume ke Update().</summary>
    public void EndHandoff()
    {
        _handoffUntil = 0f;
    }

    private void Update()
    {
        if (engineAudioSource == null) return;

        // ── TRACK ENGINE START TRANSITION ──
        bool starterPulse = _vc != null && _vc.TryConsumeStarterPulse();
        if (starterAudioSource != null && (starterPulse || (_vc.engineRunning && !_prevEngineRunning)))
        {
            starterAudioSource.Stop();
            starterAudioSource.Play();
        }
        _prevEngineRunning = _vc.engineRunning;

        if (!_vc.engineRunning)
        {
            // Sudah benar-benar sunyi? Jangan tulis properti AudioSource tiap frame.
            if (!engineAudioSource.isPlaying && engineAudioSource.volume <= 0.005f)
                return;

            // Stall: fade volume & pitch lerp ke minimal
            engineAudioSource.volume = Mathf.Lerp(engineAudioSource.volume, 0f, Time.deltaTime * _fadeSpeed);
            engineAudioSource.pitch  = Mathf.Lerp(engineAudioSource.pitch, minPitch * 0.3f, Time.deltaTime * _fadeSpeed);

            if (engineAudioSource.volume < 0.005f && engineAudioSource.isPlaying)
                engineAudioSource.Stop();
            return;
        }

        if (!engineAudioSource.isPlaying)
        {
            engineAudioSource.volume = 0f;
            engineAudioSource.Play();
        }

        float rpmNorm = Mathf.Clamp01(_vc.currentRPM / Mathf.Max(1f, _vc.engine.maxRPM));
        engineAudioSource.pitch  = Mathf.Lerp(minPitch, maxPitch, rpmNorm);

        // Jangan menimpa volume yang sedang di-crossfade SandstormTransition.
        if (Time.unscaledTime < _handoffUntil) return;

        float target = CurrentTargetVolume * volumeMultiplier;
        engineAudioSource.volume = Mathf.Lerp(engineAudioSource.volume, target,
                                              Time.deltaTime * _fadeSpeed * 2f);
    }
}
