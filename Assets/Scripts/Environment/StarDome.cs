using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Bintang malam di dome prosedural, pola sama kayak CloudDome.
// Aktif muncul redup sekitar jam 17.30, makin jelas malam, pagi fade-out.
// Ga perlu bulan. Kalau ada TimeOfDayController di scene, jam-nya ikut otomatis.
[ExecuteAlways]
[DisallowMultipleComponent]
[AddComponentMenu("NNTI/Environment/Star Dome")]
public class StarDome : MonoBehaviour
{
    public const string ShaderName = "Custom/StarDome";

    [Header("=== RENDERER ===")]
    [Tooltip("Shader bintang. Kosongin aja kalau mau auto cari 'Custom/StarDome'.")]
    public Shader starShader;

    [Tooltip("Kamera yang diikuti. Kosongin aja untuk auto pakai Camera.main.")]
    public Camera targetCamera;

    [Tooltip("Radius dome = far clip kamera x nilai ini. Harus di bawah 1 biar ga ke-clip.")]
    [Range(0.5f, 0.98f)] public float radiusFromFarClip = 0.9f;

    [Tooltip("Dome selalu ikut posisi kamera supaya bintang terasa tanpa batas.")]
    public bool followCamera = true;

    [Header("=== STAR FIELD ===")]
    [Tooltip("Jumlah bintang.")]
    [Min(1)] public int starCount = 1500;

    [Tooltip("Seed random. Angka sama = susunan bintang sama.")]
    public int seed = 1730;

    [Tooltip("Ukuran bintang kecil (radius di sphere satuan). Cukup besar biar ga sub-pixel.")]
    [Min(0f)] public float starSizeMin = 0.004f;

    [Tooltip("Ukuran bintang gede (radius di sphere satuan).")]
    [Min(0f)] public float starSizeMax = 0.012f;

    [Tooltip("Bias ke arah bintang kecil. 0 = merata, 1 = kebanyakan yang kecil dengan sesekali yang gede.")]
    [Range(0f, 1f)] public float sizeBias = 0.65f;

    [Tooltip("Pencahayaan bintang paling redup relatif ke bintang paling terang.")]
    [Range(0f, 1f)] public float brightnessMin = 0.25f;

    [Tooltip("Variasi warna bintang: putih -> sedikit kebiruan / keoranye. 0 = semua putih.")]
    [Range(0f, 1f)] public float colorVariation = 0.25f;

    [Tooltip("Warna dasar bintang.")]
    public Color starColor = Color.white;

    [Tooltip("Seberapa rendah bintang boleh muncul (ketinggian, -1..1). Sedikit negatif biar ada yang nyerempet horizon.")]
    [Range(-0.1f, 0.5f)] public float horizonMinY = -0.02f;

    [Tooltip("Fade bintang mendekati horizon.")]
    [Range(0.01f, 0.6f)] public float horizonFade = 0.12f;

    [Header("=== TWINKLE ===")]
    [Tooltip("Kekuatan kedipan natural. 0 = diam.")]
    [Range(0f, 1f)] public float twinkleAmount = 0.2f;

    [Tooltip("Kecepatan kedipan.")]
    [Min(0f)] public float twinkleSpeed = 1.2f;

    [Header("=== DAY / NIGHT ===")]
    [Tooltip("Opacity puncak malam. Sengaja di bawah 1 biar bintang terasa redup.")]
    [Range(0f, 1f)] public float maxOpacity = 0.7f;

    [Tooltip("Jam mulai muncul (24h). Default 17.00 -> kelihatan redup sekitar 17.30.")]
    [Range(0f, 24f)] public float fadeInStartHour = 17f;

    [Tooltip("Jam bintang sudah penuh malam.")]
    [Range(0f, 24f)] public float fullOnHour = 18.5f;

    [Tooltip("Jam pagi mulai fade-out.")]
    [Range(0f, 24f)] public float fadeOutStartHour = 5f;

    [Tooltip("Jam pagi bintang hilang total.")]
    [Range(0f, 24f)] public float offHour = 6.5f;

    [Tooltip("Ikutin jam TimeOfDayController kalau ada.")]
    public bool autoTimeOfDay = true;

    [Tooltip("TimeOfDayController spesifik. Kosongin aja untuk auto pakai Instance / cari di scene.")]
    public TimeOfDayController timeOfDayController;

    [Tooltip("Directional light fallback kalau ga ada TimeOfDayController. Kosongin untuk auto.")]
    public Light sunLight;

    [Header("=== MANUAL OVERRIDE ===")]
    [Tooltip("Kalau aktif, pakai Manual Visibility, ga ngikutin jam.")]
    public bool useManualVisibility = false;

    [Range(0f, 1f)] public float manualVisibility = 1f;

    static readonly int StarColorId = Shader.PropertyToID("_StarColor");
    static readonly int OpacityId = Shader.PropertyToID("_Opacity");
    static readonly int HorizonFadeId = Shader.PropertyToID("_HorizonFade");
    static readonly int TwinkleAmountId = Shader.PropertyToID("_TwinkleAmount");
    static readonly int TwinkleSpeedId = Shader.PropertyToID("_TwinkleSpeed");

    Mesh _mesh;
    Material _material;
    MeshFilter _meshFilter;
    MeshRenderer _meshRenderer;
    bool _meshDirty = true;
    float _nextReferenceSearch;

    /// <summary>Visibilitas bintang saat ini 0..1 (sudah termasuk jadwal pagi/sore).</summary>
    public float StarVisibility { get; private set; }

    void OnEnable()
    {
        EnsureResources();
        Refresh();
    }

    void OnDisable()
    {
        ReleaseResources();
    }

    void OnValidate()
    {
        if (starShader == null)
            starShader = Shader.Find(ShaderName);

        _meshDirty = true;

        // JANGAN EnsureResources di OnValidate (SendMessage OnMeshFilterChanged error).
        // Mesh di-rebuild di LateUpdate/OnEnable. Sama pola kayak CloudDome.
        if (!isActiveAndEnabled || _material == null)
            return;

        Refresh();
    }

    void LateUpdate()
    {
        if (!isActiveAndEnabled)
            return;

        EnsureResources();
        Refresh();
    }

    /// <summary>Paksa pakai visibilitas manual (0..1).</summary>
    public void SetManualVisibility(float value)
    {
        manualVisibility = Mathf.Clamp01(value);
        useManualVisibility = true;

        UpdateVisibility();

        if (_material != null)
            ApplyMaterial();
    }

    /// <summary>Kembali ke mode otomatis ngikutin jam.</summary>
    public void SetAutoVisibility()
    {
        useManualVisibility = false;

        UpdateVisibility();

        if (_material != null)
            ApplyMaterial();
    }

    public void ForceRefresh()
    {
        EnsureResources();
        Refresh();
    }

    /// <summary>
    /// Visibilitas 0..1 dari jam 24h. Sore fade-in mulai FadeInStartHour, penuh FullOnHour,
    /// pagi fade-out FadeOutStartHour -> OffHour. Aman lintas tengah malam.
    /// </summary>
    public float ScheduleVisibility(float hour24)
    {
        float t = Mathf.Repeat(hour24, 24f);
        float start = Mathf.Repeat(fadeInStartHour, 24f);

        // Timeline malam-centric: tn = jam sejak fade-in mulai, 0..24.
        float tn = Mathf.Repeat(t - start, 24f);
        float fullOnTn = Mathf.Repeat(Mathf.Repeat(fullOnHour, 24f) - start, 24f);
        float fadeOutStartTn = Mathf.Repeat(Mathf.Repeat(fadeOutStartHour, 24f) - start, 24f);
        float offTn = Mathf.Repeat(Mathf.Repeat(offHour, 24f) - start, 24f);

        // Fade-in di awal + fade-out di akhir, jangan overlap.
        if (offTn <= fullOnTn)
            offTn = Mathf.Min(24f, fullOnTn + 0.001f);
        if (fadeOutStartTn < fullOnTn || fadeOutStartTn > offTn)
            fadeOutStartTn = Mathf.Clamp(fadeOutStartTn, fullOnTn, offTn);

        float fadeIn = fullOnTn > 0f ? Mathf.SmoothStep(0f, fullOnTn, tn) : 1f;
        float fadeOut = offTn > fadeOutStartTn ? Mathf.SmoothStep(fadeOutStartTn, offTn, tn) : 0f;

        return Mathf.Clamp01(fadeIn - fadeOut);
    }

    void Refresh()
    {
        if (_material == null)
            return;

        Camera cam = ResolveCamera();

        if (cam != null && followCamera)
        {
            float radius = Mathf.Max(1f, cam.farClipPlane * radiusFromFarClip);
            transform.SetPositionAndRotation(cam.transform.position, Quaternion.identity);
            transform.localScale = Vector3.one * radius;
        }

        UpdateVisibility();
        ApplyMaterial();
    }

    void UpdateVisibility()
    {
        StarVisibility = ComputeVisibility();
    }

    float ComputeVisibility()
    {
        if (useManualVisibility)
            return Mathf.Clamp01(manualVisibility);

        if (autoTimeOfDay)
        {
            TimeOfDayController tod = timeOfDayController;

            if (tod == null)
                tod = TimeOfDayController.Instance;

            if (tod == null && Time.realtimeSinceStartup >= _nextReferenceSearch)
            {
                _nextReferenceSearch = Time.realtimeSinceStartup + 2f;
                tod = FindObjectOfType<TimeOfDayController>();
            }

            if (tod != null)
                return ScheduleVisibility(tod.timeOfDay);
        }

        // Fallback: ga ada TimeOfDayController, pakai ketinggian matahari.
        Light sun = sunLight != null ? sunLight : RenderSettings.sun;

        if (sun == null)
        {
            // Belum ada sumber waktu sama sekali: tampilin bintang redup.
            return 1f;
        }

        float sunHeight = sun.transform.forward.y * -1f;
        return Mathf.Clamp01(-sunHeight * 3.5f);
    }

    void ApplyMaterial()
    {
        _material.SetColor(StarColorId, starColor);
        _material.SetFloat(OpacityId, StarVisibility * maxOpacity);
        _material.SetFloat(HorizonFadeId, horizonFade);
        _material.SetFloat(TwinkleAmountId, twinkleAmount);
        _material.SetFloat(TwinkleSpeedId, twinkleSpeed);
    }

    Camera ResolveCamera()
    {
        if (targetCamera != null)
            return targetCamera;

        Camera main = Camera.main;
        if (main != null)
            return main;

        Camera[] cameras = Camera.allCameras;
        return cameras.Length > 0 ? cameras[0] : null;
    }

    void EnsureResources()
    {
        if (starShader == null)
            starShader = Shader.Find(ShaderName);

        if (_meshFilter == null)
        {
            _meshFilter = GetComponent<MeshFilter>();
            if (_meshFilter == null)
                _meshFilter = gameObject.AddComponent<MeshFilter>();
        }

        if (_meshRenderer == null)
        {
            _meshRenderer = GetComponent<MeshRenderer>();
            if (_meshRenderer == null)
                _meshRenderer = gameObject.AddComponent<MeshRenderer>();
        }

        if (_mesh == null)
        {
            _mesh = new Mesh
            {
                name = "StarDome (Generated)",
                hideFlags = HideFlags.HideAndDontSave
            };
            _meshDirty = true;
        }

        if (_meshDirty)
        {
            BuildStarMesh(_mesh);
            _meshDirty = false;
        }

        if (_meshFilter.sharedMesh != _mesh)
            _meshFilter.sharedMesh = _mesh;

        if (starShader != null && (_material == null || _material.shader != starShader))
        {
            ReleaseMaterial();

            _material = new Material(starShader)
            {
                name = "StarDome (Generated)",
                hideFlags = HideFlags.HideAndDontSave
            };
        }

        if (_material != null && _meshRenderer.sharedMaterial != _material)
            _meshRenderer.sharedMaterial = _material;

        _meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
        _meshRenderer.receiveShadows = false;
        _meshRenderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        _meshRenderer.lightProbeUsage = LightProbeUsage.Off;
        _meshRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
    }

    void BuildStarMesh(Mesh mesh)
    {
        int count = Mathf.Max(1, starCount);
        int vertexCount = count * 4;

        List<Vector3> vertices = new List<Vector3>(vertexCount);
        List<Vector2> uvs = new List<Vector2>(vertexCount);
        List<Color> colors = new List<Color>(vertexCount);
        List<Vector2> phases = new List<Vector2>(vertexCount);
        List<int> triangles = new List<int>(count * 6);

        const float starRadius = 0.998f;
        const float twoPi = Mathf.PI * 2f;

        float sizeMin = Mathf.Max(0f, starSizeMin);
        float sizeMax = Mathf.Max(sizeMin, starSizeMax);
        float horizonClamped = Mathf.Clamp(horizonMinY, -1f, 0.5f);
        float biasExponent = Mathf.Lerp(1f, 4f, Mathf.Clamp01(sizeBias));

        // Warna suhu bintang: sedikit keoranye .. putih .. kebiruan.
        Color warm = new Color(1.00f, 0.86f, 0.72f);
        Color cool = new Color(0.78f, 0.85f, 1.00f);

        Random.State previousState = Random.state;
        Random.InitState(seed);

        int placed = 0;
        int attempts = 0;
        int maxAttempts = count * 30 + 100;

        while (placed < count && attempts < maxAttempts)
        {
            attempts++;

            // Arah acak merata di sphere.
            float u = Random.value * 2f - 1f;                 // cos(theta)
            float phi = Random.value * twoPi;
            float r = Mathf.Sqrt(Mathf.Max(0f, 1f - u * u));
            Vector3 n = new Vector3(r * Mathf.Cos(phi), u, r * Mathf.Sin(phi));

            if (n.y < horizonClamped)
                continue; // star cuma di atas horizon (sedikit toleransi bawah)

            // Ukuran natural: bias ke yang kecil, sesekali ada yang gede.
            float sizeT = Mathf.Pow(Random.value, biasExponent);
            float size = Mathf.Lerp(sizeMin, sizeMax, sizeT) * 0.5f;

            // Kecerahan natural + variasi warna tipis.
            float brightness = Mathf.Lerp(Mathf.Clamp01(brightnessMin), 1f, Random.value);
            float temp = Random.value * 2f - 1f;              // -1 hangat .. +1 dingin
            Color tint = Color.Lerp(warm, cool, (temp + 1f) * 0.5f);
            tint = Color.Lerp(Color.white, tint, Mathf.Clamp01(colorVariation));
            tint.a = 1f;

            // Bidang sejajar tangent sphere, menghadap ke tengah (kamera di tengah dome).
            Vector3 reference = Mathf.Abs(n.y) < 0.99f ? Vector3.up : Vector3.right;
            Vector3 right = Vector3.Cross(reference, n).normalized;
            Vector3 up = Vector3.Cross(n, right);

            Vector3 center = n * starRadius;
            int baseIndex = vertices.Count;
            float phase = Random.value * twoPi;

            vertices.Add(center - right * size - up * size);
            vertices.Add(center + right * size - up * size);
            vertices.Add(center + right * size + up * size);
            vertices.Add(center - right * size + up * size);

            uvs.Add(new Vector2(0f, 0f));
            uvs.Add(new Vector2(1f, 0f));
            uvs.Add(new Vector2(1f, 1f));
            uvs.Add(new Vector2(0f, 1f));

            Color vertexColor = tint;
            vertexColor.a = brightness;

            colors.Add(vertexColor);
            colors.Add(vertexColor);
            colors.Add(vertexColor);
            colors.Add(vertexColor);

            phases.Add(new Vector2(phase, 0f));
            phases.Add(new Vector2(phase, 0f));
            phases.Add(new Vector2(phase, 0f));
            phases.Add(new Vector2(phase, 0f));

            triangles.Add(baseIndex + 0);
            triangles.Add(baseIndex + 1);
            triangles.Add(baseIndex + 2);

            triangles.Add(baseIndex + 0);
            triangles.Add(baseIndex + 2);
            triangles.Add(baseIndex + 3);

            placed++;
        }

        Random.state = previousState;

        mesh.Clear();
        mesh.SetVertices(vertices);
        mesh.SetUVs(0, uvs);
        mesh.SetColors(colors);
        mesh.SetUVs(1, phases);
        mesh.SetTriangles(triangles, 0);
        mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 2f);
    }

    void ReleaseResources()
    {
        if (_meshRenderer != null)
            _meshRenderer.sharedMaterial = null;

        if (_meshFilter != null)
            _meshFilter.sharedMesh = null;

        ReleaseMaterial();

        if (_mesh != null)
        {
            DestroySafe(_mesh);
            _mesh = null;
        }
    }

    void ReleaseMaterial()
    {
        if (_material == null)
            return;

        DestroySafe(_material);
        _material = null;
    }

    static void DestroySafe(Object target)
    {
        if (Application.isPlaying)
            Object.Destroy(target);
        else
            Object.DestroyImmediate(target);
    }
}
