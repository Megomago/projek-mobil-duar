using UnityEngine;
using Weapons;

/// <summary>
/// Helper terpusat untuk VFX ledakan:
/// - skala seragam untuk semua sumber ledakan (proyektil, modul, critical part)
/// - spawn aman untuk pooling (fallback Instantiate + auto despawn anti-bocor)
/// </summary>
public static class ExplosionVFX
{
    /// <summary>Skala VFX per meter radius ledakan (kompromi dari 0.125 / 0.15 / 0.35).</summary>
    public const float ScalePerMeter = 0.2f;

    /// <summary>Skala minimum supaya VFX kecil tetap terlihat.</summary>
    public const float MinScale = 0.5f;

    /// <summary>
    /// Dipakai kalau explosionVFXDespawnTime &lt;= 0. Tanpa ini, VFX yang diambil
    /// dari ObjectPool tidak pernah dikembalikan dan bocor permanen di scene.
    /// Default 1 menit (60 detik) — partikelnya biasanya selesai lebih cepat,
    /// tapi slot pool baru dilepas setelah durasi ini.
    /// </summary>
    public const float FallbackDespawnTime = 60f;

    /// <summary>Rumus skala VFX tunggal untuk semua ledakan.</summary>
    public static float ScaleForRadius(float radiusMeters)
    {
        return Mathf.Max(Mathf.Max(0f, radiusMeters) * ScalePerMeter, MinScale);
    }

    /// <summary>
    /// Spawn VFX ledakan dan jadwalkan despawn. Default world space (tidak di-parent),
    /// tapi bisa ditempel ke kendaraan lewat <paramref name="followParent"/>.
    /// Otomatis pakai ObjectPool bila tersedia, atau Instantiate + Destroy.
    /// </summary>
    /// <param name="despawnTime">0 atau negatif → pakai FallbackDespawnTime.</param>
    /// <param name="scaleToRadius">False untuk impact VFX yang tidak boleh di-rescale.</param>
    /// <param name="followParent">
    /// Opsional. Kalau diisi (mis. root kendaraan), VFX ikut bergerak bersama parent
    /// sehingga tidak menggantung di udara saat bodi mobil terlempar oleh force ledakan.
    /// </param>
    public static GameObject Spawn(
        GameObject prefab,
        Vector3 position,
        Quaternion rotation,
        float radiusMeters,
        float despawnTime = 0f,
        bool scaleToRadius = true,
        Transform followParent = null)
    {
        if (prefab == null) return null;

        GameObject fx = ObjectPool.Instance != null
            ? ObjectPool.Instance.Spawn(prefab, position, rotation)
            : Object.Instantiate(prefab, position, rotation);

        if (fx == null) return null;

        // Default: world space supaya VFX tidak ikut hancur bersama parent.
        fx.transform.SetParent(null, true);

        if (scaleToRadius)
            fx.transform.localScale = Vector3.one * ScaleForRadius(radiusMeters);

        // worldPositionStays = true → posisi/rotasi/skala dunia tetap saat di-parent,
        // jadi skala hasil ScaleForRadius di atas tidak berubah.
        if (followParent != null)
            fx.transform.SetParent(followParent, true);

        float lifetime = despawnTime > 0f ? despawnTime : FallbackDespawnTime;

        if (ObjectPool.Instance != null)
            ObjectPool.Instance.Despawn(fx, lifetime);
        else
            Object.Destroy(fx, lifetime);

        return fx;
    }
}
