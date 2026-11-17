using UnityEngine;

/// <summary>
/// Penanda untuk objek UI yang dibuat lewat kode saat runtime (bukan dari scene).
///
/// Kenapa perlu penanda? Objek yang lahir dari <c>new GameObject()</c> tidak punya
/// "rumah" di scene, jadi kalau pembuatnya lupa menghapus, objek itu bisa tertinggal
/// di Editor setelah keluar play mode. <see cref="RuntimeUIJanitor"/> (editor) memakai
/// komponen ini untuk menemukan dan menghapus sisa tersebut.
/// </summary>
[DisallowMultipleComponent]
public class RuntimeUIMarker : MonoBehaviour
{
    [Tooltip("Siapa yang membuat objek ini. Berguna saat inspeksi Hierarchy.")]
    public string origin;

    public static RuntimeUIMarker Attach(GameObject target, string origin)
    {
        if (target == null) return null;

        RuntimeUIMarker marker = target.GetComponent<RuntimeUIMarker>();
        if (marker == null) marker = target.AddComponent<RuntimeUIMarker>();

        marker.origin = origin;
        return marker;
    }
}
