using UnityEngine;

/// <summary>
/// Satu pintu untuk membuat & menghapus UI yang digenerate lewat kode saat runtime.
///
/// Aturan mainnya:
/// 1. Hanya boleh lahir saat <see cref="Application.isPlaying"/>.
/// 2. Selalu pakai <see cref="Flags"/> (bukan <c>HideFlags.DontSave</c>).
/// 3. Setiap root diberi <see cref="RuntimeUIMarker"/> supaya bisa dibersihkan otomatis.
///
/// Catatan penting soal <c>HideFlags.DontSave</c>: flag itu sebenarnya
/// <c>DontSaveInEditor | DontSaveInBuild | DontUnloadUnusedAsset</c>. Bagian
/// <c>DontUnloadUnusedAsset</c> membuat objek tidak pernah dianggap sampah oleh Unity —
/// inilah yang bikin UI "nyangkut" walau sudah keluar play mode. Karena itu helper ini
/// hanya memakai dua flag pertama.
/// </summary>
public static class RuntimeUI
{
    public const HideFlags Flags = HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild;

    public static bool CanCreate => Application.isPlaying;

    /// <summary>
    /// Buat root UI runtime. Mengembalikan null kalau dipanggil di luar play mode,
    /// jadi objek tidak akan pernah lahir di edit mode secara tidak sengaja.
    /// </summary>
    /// <param name="persistAcrossScenes">Aktifkan hanya kalau objek memang harus hidup lintas scene.</param>
    public static GameObject CreateRoot(string name, string origin, bool persistAcrossScenes = false)
    {
        if (!Application.isPlaying) return null;

        var go = new GameObject(name);
        go.hideFlags = Flags;

        RuntimeUIMarker.Attach(go, origin);

        if (persistAcrossScenes) Object.DontDestroyOnLoad(go);

        return go;
    }

    /// <summary>
    /// Hapus objek dengan API yang benar tergantung konteks (play mode vs editor).
    /// </summary>
    public static void DestroyObject(Object target)
    {
        if (target == null) return;

        if (Application.isPlaying) Object.Destroy(target);
        else Object.DestroyImmediate(target);
    }
}
