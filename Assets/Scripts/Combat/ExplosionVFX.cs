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
    /// </summary>
    public const float FallbackDespawnTime = 5f;

    /// <summary>Rumus skala VFX tunggal untuk semua ledakan.</summary>
    public static float ScaleForRadius(float radiusMeters)
    {
        return Mathf.Max(Mathf.Max(0f, radiusMeters) * ScalePerMeter, MinScale);
    }

    /// <summary>
    /// Spawn VFX ledakan di world space (tidak di-parent) dan jadwalkan despawn.
    /// Otomatis pakai ObjectPool bila tersedia, atau Instantiate + Destroy.
    /// </summary>
    /// <param name="despawnTime">0 atau negatif → pakai FallbackDespawnTime.</param>
    /// <param name="scaleToRadius">False untuk impact VFX yang tidak boleh di-rescale.</param>
    public static GameObject Spawn(
        GameObject prefab,
        Vector3 position,
        Quaternion rotation,
        float radiusMeters,
        float despawnTime = 0f,
        bool scaleToRadius = true)
    {
        if (prefab == null) return null;

        GameObject fx = ObjectPool.Instance != null
            ? ObjectPool.Instance.Spawn(prefab, position, rotation)
            : Object.Instantiate(prefab, position, rotation);

        if (fx == null) return null;

        // VFX sekali-pakai selalu di world space.
        fx.transform.SetParent(null, true);

        if (scaleToRadius)
            fx.transform.localScale = Vector3.one * ScaleForRadius(radiusMeters);

        float lifetime = despawnTime > 0f ? despawnTime : FallbackDespawnTime;

        if (ObjectPool.Instance != null)
            ObjectPool.Instance.Despawn(fx, lifetime);
        else
            Object.Destroy(fx, lifetime);

        return fx;
    }
}
