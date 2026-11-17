using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Jaring pengaman terakhir untuk UI yang digenerate lewat kode.
///
/// Walaupun pembuatnya sudah menghapus diri sendiri, bug di Editor (atau setting
/// "Enter Play Mode Options" yang mematikan reload domain/scene) masih bisa
/// menyisakan objek runtime setelah play mode berhenti. Script ini menyapu sisa
/// tersebut setiap kali kembali ke edit mode, jadi tidak perlu restart Unity lagi.
///
/// Menyapu hanya objek yang AMAN: bukan prefab/aset, punya hideFlags runtime,
/// dan namanya cocok dengan penanda runtime.
/// </summary>
[InitializeOnLoad]
public static class RuntimeUIJanitor
{
    private const string MenuPath = "Tools/NNTI/Bersihkan Sisa UI Runtime";

    private static readonly string[] NameMarkers =
    {
        "(Runtime)",
        "AimRing_",
        "___WeaponAimIndicatorCanvas"
    };

    static RuntimeUIJanitor()
    {
        EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        EditorApplication.playModeStateChanged += OnPlayModeStateChanged;

        // Domain reload bisa terjadi tanpa melewati playModeStateChanged,
        // jadi jalankan sekali lagi setelah editor selesai memuat.
        EditorApplication.delayCall += CleanupIfSafe;
    }

    private static void OnPlayModeStateChanged(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.EnteredEditMode)
            EditorApplication.delayCall += CleanupIfSafe;
    }

    [MenuItem(MenuPath)]
    private static void CleanupMenu()
    {
        if (Cleanup() == 0)
            Debug.Log("[RuntimeUIJanitor] Tidak ada sisa UI runtime.");
    }

    /// <summary>
    /// Jalan terakhir kalau ternyata ada hantu yang tidak bisa dijangkau API
    /// (kasus langka: objek yatim di scene DontDestroyOnLoad). Membuka ulang scene
    /// aktif dengan mode Single memaksa Unity membuang objek yang tidak dimiliki
    /// scene mana pun — efeknya sama dengan restart Unity, tapi hitungan detik.
    /// </summary>
    [MenuItem(MenuPath + " (Paksa: Reload Scene)", false, 1)]
    private static void CleanupByReloadingScene()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;

        // Minta izin dulu kalau ada perubahan yang belum disimpan.
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

        Cleanup();

        Scene active = SceneManager.GetActiveScene();
        if (active.IsValid() && !string.IsNullOrEmpty(active.path))
        {
            Debug.Log($"[RuntimeUIJanitor] Reload scene '{active.name}' untuk membuang objek yatim.");
            EditorSceneManager.OpenScene(active.path, OpenSceneMode.Single);
        }
    }

    private static void CleanupIfSafe()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;
        Cleanup();
    }

    private static int Cleanup()
    {
        if (Application.isPlaying) return 0;

        var doomed = new List<GameObject>();
        var seen = new HashSet<GameObject>();

        // 1) Objek ber-marker: cara paling akurat.
        foreach (RuntimeUIMarker marker in Resources.FindObjectsOfTypeAll<RuntimeUIMarker>())
        {
            if (marker == null) continue;

            GameObject go = marker.gameObject;
            if (!IsRuntimeObject(go)) continue;
            if (seen.Add(go)) doomed.Add(go);
        }

        // 2) Fallback berdasarkan nama: untuk objek buatan kode lama yang belum ber-marker.
        foreach (GameObject go in Resources.FindObjectsOfTypeAll<GameObject>())
        {
            if (go == null) continue;
            if (go.transform.parent != null) continue; // cukup root, anak ikut hancur
            if (!IsRuntimeObject(go)) continue;
            if (!NameMatches(go.name)) continue;
            if (seen.Add(go)) doomed.Add(go);
        }

        if (doomed.Count == 0) return 0;

        int removed = 0;
        foreach (GameObject go in doomed)
        {
            if (go == null) continue; // sudah ikut hancur bersama parent-nya

            Debug.Log($"[RuntimeUIJanitor] Menghapus sisa objek runtime: '{go.name}' (scene: {(go.scene.IsValid() ? go.scene.name : "<tanpa scene>")})", go);
            Object.DestroyImmediate(go);
            removed++;
        }

        if (removed > 0)
            Debug.Log($"[RuntimeUIJanitor] {removed} objek sisa play mode dibersihkan.");

        return removed;
    }

    private static bool IsRuntimeObject(GameObject go)
    {
        if (go == null) return false;
        if (EditorUtility.IsPersistent(go)) return false;  // prefab / aset, jangan disentuh

        // Hanya objek yang memang ditandai "jangan disimpan" (buatan runtime).
        // Objek scene biasa tidak pernah memakai flag ini, jadi aman dari salah hapus.
        //
        // Catatan: sengaja TIDAK mengecek go.scene.IsValid(). Objek hantu yang
        // bertahan setelah keluar play mode biasanya justru yatim (scene-nya sudah
        // tidak valid) — kalau disaring, mereka tidak akan pernah ikut dibersihkan.
        const HideFlags runtimeFlags = HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild;
        return (go.hideFlags & runtimeFlags) != 0;
    }

    private static bool NameMatches(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;

        for (int i = 0; i < NameMarkers.Length; i++)
        {
            if (name.Contains(NameMarkers[i])) return true;
        }

        return false;
    }
}
