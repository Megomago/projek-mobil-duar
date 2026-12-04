using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Indikator arah tembakan ala FPS (screen-space arc di sekitar tengah layar).
/// Muncul HANYA saat kendaraan yang sedang dikendarai player terkena tembakan:
///   - kuning = kena chassis / hull saja
///   - merah  = kena part penting: VehicleCriticalPart, roda, atau modul
///
/// Arah arc menunjukkan dari mana peluru datang, relatif terhadap arah kamera.
/// Tanpa setup — singleton otomatis dibuat saat hit pertama (pola sama seperti
/// HitFeedbackHUD), jadi tidak perlu drag prefab / Canvas ke scene.
/// </summary>
public class HitDirectionIndicator : MonoBehaviour
{
    [Header("=== TAMPILAN ===")]
    [Tooltip("Matikan untuk menyembunyikan indikator tanpa menghapus script.")]
    public bool enableIndicator = true;

    [Tooltip("Berapa lama indikator bertahan di layar (detik).")]
    [Min(0.05f)] public float lifetime = 1.3f;

    [Tooltip("Durasi fade-out di akhir lifetime (detik).")]
    [Min(0f)] public float fadeDuration = 0.45f;

    [Tooltip("Jarak arc dari tengah layar (rasio terhadap tinggi layar).")]
    [Range(0.05f, 0.45f)] public float screenRadius = 0.16f;

    [Tooltip("Sudut penggabungan. Hit baru dalam sudut ini dianggap arah yang sama " +
             "dan me-refresh indikator lama (anti numpuk saat autocannon).")]
    [Min(0f)] public float mergeAngle = 12f;

    [Tooltip("Maksimal indikator dari arah berbeda yang tampil bersamaan.")]
    [Min(1)] public int maxIndicators = 6;

    private struct Indicator
    {
        public Vector3 worldDirection; // arah horizontal menuju sumber tembakan
        public bool critical;
        public float expireTime;
        public float bornTime;
    }

    private static HitDirectionIndicator _instance;
    private readonly List<Indicator> _indicators = new List<Indicator>(8);
    private static Texture2D _arcTexture;

    private static readonly Color NormalColor = new Color(1f, 0.78f, 0.12f, 1f);
    private static readonly Color CriticalColor = new Color(1f, 0.16f, 0.1f, 1f);

    // ── Bentuk arc (mask alpha, diwarnai lewat GUI.color) ──
    private const int ArcTextureSize = 256;
    private const float ArcSpanDegrees = 54f;
    private const float ArcInner = 0.80f;   // radius dalam (0..1 dari setengah tekstur)
    private const float ArcOuter = 0.98f;   // radius luar
    private const float ArcCenterRadius = (ArcInner + ArcOuter) * 0.5f;

    private static HitDirectionIndicator Instance
    {
        get
        {
            if (_instance == null)
            {
                GameObject go = RuntimeUI.CreateRoot(
                    "HitDirectionIndicator", "HitDirectionIndicator");
                if (go == null) go = new GameObject("HitDirectionIndicator");
                _instance = go.AddComponent<HitDirectionIndicator>();
            }
            return _instance;
        }
    }

    private void OnDestroy()
    {
        if (_instance == this) _instance = null;
    }

    /// <summary>
    /// Cek apakah VehicleStatsManager yang terkena adalah kendaraan player aktif.
    /// Dipanggil dari KinematicProjectile.HandleHit.
    /// </summary>
    public static bool IsPlayerVehicle(VehicleStatsManager stats)
    {
        if (stats == null) return false;

        VehicleEntry active = VehicleEntry.ActiveVehicle;
        if (active == null) return false;

        return stats.transform.root == active.transform.root;
    }

    /// <summary>
    /// Laporkan tembakan yang mengenai kendaraan player.
    /// </summary>
    /// <param name="hitPoint">Titik kontak proyektil.</param>
    /// <param name="projectileVelocity">Kecepatan proyektil saat menabrak.</param>
    /// <param name="critical">True kalau yang kena part penting (critical part, roda, modul).</param>
    public static void ReportIncoming(Vector3 hitPoint, Vector3 projectileVelocity, bool critical)
    {
        VehicleEntry active = VehicleEntry.ActiveVehicle;
        if (active == null) return;

        HitDirectionIndicator hud = Instance;
        if (!hud.enableIndicator) return;

        // Arah MENUJU penembak = kebalikan arah laju peluru.
        Vector3 dir = -projectileVelocity;
        dir.y = 0f;

        if (dir.sqrMagnitude < 0.01f)
        {
            // Fallback: dari posisi mobil ke titik impact.
            dir = hitPoint - active.transform.position;
            dir.y = 0f;
        }

        if (dir.sqrMagnitude < 0.0001f)
            dir = active.transform.forward;

        hud.Push(dir.normalized, critical);
    }

    private void Push(Vector3 worldDirection, bool critical)
    {
        float now = Time.time;

        // Refresh indikator dari arah yang sama (bucket sederhana via sudut).
        for (int i = _indicators.Count - 1; i >= 0; i--)
        {
            Indicator existing = _indicators[i];
            if (existing.expireTime <= now)
            {
                _indicators.RemoveAt(i);
                continue;
            }

            if (Vector3.Angle(existing.worldDirection, worldDirection) <= mergeAngle)
            {
                existing.worldDirection = worldDirection;
                existing.critical |= critical; // normal → critical = tetap merah
                existing.expireTime = now + lifetime;
                existing.bornTime = now;
                _indicators[i] = existing;
                return;
            }
        }

        _indicators.Add(new Indicator
        {
            worldDirection = worldDirection,
            critical = critical,
            expireTime = now + lifetime,
            bornTime = now
        });

        while (_indicators.Count > maxIndicators)
            _indicators.RemoveAt(0);
    }

    private void OnGUI()
    {
        if (Event.current.type != EventType.Repaint) return;

        VehicleEntry active = VehicleEntry.ActiveVehicle;
        if (active == null)
        {
            if (_indicators.Count > 0) _indicators.Clear();
            return;
        }

        if (!enableIndicator) return;

        float now = Time.time;
        for (int i = _indicators.Count - 1; i >= 0; i--)
        {
            if (_indicators[i].expireTime <= now)
                _indicators.RemoveAt(i);
        }
        if (_indicators.Count == 0) return;

        // Arah acuan = arah pandang kamera (horizontal). Fallback ke arah mobil.
        Camera cam = Camera.main;
        Vector3 viewForward = cam != null ? cam.transform.forward : active.transform.forward;
        viewForward.y = 0f;
        if (viewForward.sqrMagnitude < 0.0001f)
            viewForward = active.transform.forward;
        viewForward.Normalize();

        float radius = Screen.height * screenRadius;
        // Tekstur digambar seukuran 2*radius / ArcCenterRadius agar band arc
        // tepat berada di radius yang diinginkan.
        float drawSize = (radius * 2f) / ArcCenterRadius;

        Vector2 center = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        Texture2D tex = GetArcTexture();

        for (int i = 0; i < _indicators.Count; i++)
        {
            Indicator ind = _indicators[i];
            float remain = ind.expireTime - now;
            float alpha = fadeDuration > 0f
                ? Mathf.Clamp01(remain / fadeDuration)
                : 1f;

            // Sedikit "pop" saat baru muncul.
            float age = now - ind.bornTime;
            float pulse = 1f + Mathf.Clamp01(1f - (age / 0.12f)) * 0.12f;

            float angle = Vector3.SignedAngle(viewForward, ind.worldDirection, Vector3.up);

            Color color = ind.critical ? CriticalColor : NormalColor;

            Matrix4x4 oldMatrix = GUI.matrix;
            GUIUtility.RotateAroundPivot(angle, center);

            float size = drawSize * pulse;
            Rect rect = new Rect(
                center.x - size * 0.5f,
                center.y - size * 0.5f,
                size,
                size);

            GUI.color = new Color(color.r, color.g, color.b, alpha);
            GUI.DrawTexture(rect, tex, ScaleMode.StretchToFill, true);

            GUI.matrix = oldMatrix;
        }

        GUI.color = Color.white;
    }

    private static Texture2D GetArcTexture()
    {
        if (_arcTexture != null) return _arcTexture;

        int n = ArcTextureSize;
        var tex = new Texture2D(n, n, TextureFormat.RGBA32, false)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            name = "HitDirectionArc"
        };

        var pixels = new Color32[n * n];
        float half = (n - 1) * 0.5f;
        float halfSpan = ArcSpanDegrees * 0.5f;

        for (int y = 0; y < n; y++)
        {
            float dy = y - half; // koordinat tekstur
            for (int x = 0; x < n; x++)
            {
                float dx = x - half;

                float radius = Mathf.Sqrt(dx * dx + dy * dy) / half;

                // 0° = atas, positif = kanan.
                // Konversi ke koordinat layar: di tekstur Unity baris y=0 ada di
                // BAWAH, sedangkan layar y=0 di ATAS. Tanpa ini arc "atas" tampil
                // di bawah (indikator terbalik 180°).
                float screenDown = half - y;
                float angle = Mathf.Atan2(dx, -screenDown) * Mathf.Rad2Deg;

                // Band radial dengan soft edge.
                float radial = Mathf.Clamp01(Mathf.Min(
                    (radius - ArcInner) / 0.035f,
                    (ArcOuter - radius) / 0.035f));

                // Soft edge di ujung kiri/kanan arc.
                float angular = Mathf.Clamp01((halfSpan - Mathf.Abs(angle)) / 9f);

                float a = radial * angular;
                pixels[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
        }

        tex.SetPixels32(pixels);
        tex.Apply(false, true); // upload & lepas CPU copy
        _arcTexture = tex;
        return tex;
    }
}
