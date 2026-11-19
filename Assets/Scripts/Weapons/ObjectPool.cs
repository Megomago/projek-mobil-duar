using System.Collections.Generic;
using UnityEngine;

namespace Weapons
{
    /// <summary>
    /// Simple generic object pooler for optimizing projectiles, particle effects, and casings.
    /// </summary>
    public class ObjectPool : MonoBehaviour
    {
        public static ObjectPool Instance { get; private set; }

        [Tooltip("Jumlah objek yang di-instantiate langsung saat prefab pertama kali dipakai (cold start). Ini memindahkan spike alloc dari tiap-tembakan ke satu kali saja, dan pool hidup terus antar scene.")]
        public int lazyWarmupCount = 8;

        private Dictionary<GameObject, Queue<GameObject>> poolDictionary = new Dictionary<GameObject, Queue<GameObject>>();
        private Dictionary<GameObject, GameObject> instanceToPrefabMap = new Dictionary<GameObject, GameObject>();

        private class CachedRefs
        {
            public ParticleSystem[] Particles;
            public TrailRenderer[] Trails;
            public Rigidbody Body;
        }

        private readonly Dictionary<GameObject, CachedRefs> _refsCache = new Dictionary<GameObject, CachedRefs>();
        private readonly List<GameObject> _deadKeys = new List<GameObject>();

        // Skala awal tiap prefab. VFX ledakan men-scale instance-nya sesuai radius;
        // tanpa reset, skala raksasa itu terbawa ke pemakaian berikutnya dari pool.
        private readonly Dictionary<GameObject, Vector3> _initialScaleByPrefab = new Dictionary<GameObject, Vector3>();

        // Objek yang SUDAH berada di dalam queue pool. Penanda "jangan enqueue dua kali"
        // ini menggantikan cek activeSelf: objek yang dimatikan script lain tetap harus
        // bisa dikembalikan, kalau tidak pool menyusut dan alloc ulang terus.
        private readonly HashSet<GameObject> _pooled = new HashSet<GameObject>();

        private struct DelayedDespawnData
        {
            public GameObject Obj;
            public float DespawnTime;
        }
        private List<DelayedDespawnData> delayedDespawns = new List<DelayedDespawnData>();

        private void Awake()
        {
            if (Instance == null)
            {
                Instance = this;
                // Pool hidup antar scene — kalau mati, semua object di-destroy massal
                // (GC spike saat transisi) dan battlefield berikutnya mulai dingin lagi.
                DontDestroyOnLoad(gameObject);
            }
            else
            {
                Destroy(gameObject);
            }
        }

        private void OnEnable()
        {
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;
        }

        private void OnDisable()
        {
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded;
        }

        private void OnSceneLoaded(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode)
        {
            DespawnAll();
            PruneDestroyedEntries();
        }

        private void PruneDestroyedEntries()
        {
            _deadKeys.Clear();
            foreach (var pair in _refsCache)
            {
                if (pair.Key == null) _deadKeys.Add(pair.Key);
            }
            for (int i = 0; i < _deadKeys.Count; i++)
                _refsCache.Remove(_deadKeys[i]);

            _deadKeys.Clear();
            foreach (var pair in instanceToPrefabMap)
            {
                if (pair.Key == null) _deadKeys.Add(pair.Key);
            }
            for (int i = 0; i < _deadKeys.Count; i++)
                instanceToPrefabMap.Remove(_deadKeys[i]);

            // Buang penanda pool untuk objek yang sudah di-destroy (mis. prefab
            // di-unload saat ganti scene) supaya HashSet tidak menumpuk referensi mati.
            _pooled.RemoveWhere(obj => obj == null);
        }

        /// <summary>
        /// Mengembalikan semua objek yang sedang aktif keluar ke pool.
        /// Dipanggil otomatis saat perpindahan scene (misal tekan ESC ke Garasi / masuk Battlefield)
        /// agar tidak ada partikel ledakan, kobaran api, selongsong, atau peluru tersisa di scene baru.
        /// </summary>
        public void DespawnAll()
        {
            delayedDespawns.Clear();

            foreach (var pair in instanceToPrefabMap)
            {
                GameObject obj = pair.Key;
                if (obj != null && !_pooled.Contains(obj))
                    Despawn(obj);
            }
        }

        public void Warmup(GameObject prefab, int count)
        {
            if (prefab == null || count <= 0) return;

            if (!poolDictionary.ContainsKey(prefab))
                poolDictionary[prefab] = new Queue<GameObject>();

            var queue = poolDictionary[prefab];
            int existing = queue.Count;

            for (int i = existing; i < count; i++)
            {
                GameObject obj = Instantiate(prefab, transform);
                obj.SetActive(false);
                instanceToPrefabMap[obj] = prefab;
                _pooled.Add(obj);
                queue.Enqueue(obj);
            }
        }

        /// <summary>
        /// Skala asli prefab (dibaca dari asset, bukan dari instance yang mungkin
        /// sudah di-scale). Dipakai untuk reset skala saat Spawn &amp; Despawn.
        /// </summary>
        private Vector3 GetInitialScale(GameObject prefab)
        {
            if (_initialScaleByPrefab.TryGetValue(prefab, out Vector3 scale))
                return scale;

            scale = prefab.transform.localScale;
            _initialScaleByPrefab[prefab] = scale;
            return scale;
        }

        /// <summary>
        /// Mengambil objek dari pool, atau membuat yang baru jika kosong.
        /// </summary>
        public T Spawn<T>(GameObject prefab, Vector3 position, Quaternion rotation) where T : Component
        {
            GameObject obj = Spawn(prefab, position, rotation);
            return obj != null ? obj.GetComponent<T>() : null;
        }

        public GameObject Spawn(GameObject prefab, Vector3 position, Quaternion rotation)
        {
            if (prefab == null) return null;

            if (!poolDictionary.TryGetValue(prefab, out Queue<GameObject> queue))
            {
                queue = new Queue<GameObject>();
                poolDictionary[prefab] = queue;
                // Cold start: langsung warmup beberapa objek sekaligus (satu kali alloc),
                // supaya tembakan berikutnya tidak Instantiate per-tembakan.
                Warmup(prefab, lazyWarmupCount);
            }

            GameObject objectToSpawn = null;

            // Ambil instance valid dari queue; lewati referensi yang sudah di-destroy.
            while (queue.Count > 0 && objectToSpawn == null)
            {
                GameObject candidate = queue.Dequeue();
                _pooled.Remove(candidate);
                if (candidate == null) continue;

                objectToSpawn = candidate;
            }

            if (objectToSpawn != null)
            {
                objectToSpawn.transform.SetParent(null);
                objectToSpawn.transform.position = position;
                objectToSpawn.transform.rotation = rotation;
                objectToSpawn.transform.localScale = GetInitialScale(prefab);
                objectToSpawn.SetActive(true);
            }
            else
            {
                objectToSpawn = Instantiate(prefab, position, rotation);
                objectToSpawn.transform.SetParent(null);
                instanceToPrefabMap[objectToSpawn] = prefab;
            }

            return objectToSpawn;
        }

        /// <summary>
        /// Mengembalikan objek ke dalam pool.
        /// </summary>
        public void Despawn(GameObject obj)
        {
            if (obj == null) return;

            // Sudah berada di pool → jangan enqueue dua kali. Pakai _pooled, BUKAN
            // activeSelf: objek yang dimatikan script lain tetap harus bisa kembali
            // ke pool (kalau tidak, pool menyusut dan Spawn terus Instantiate baru).
            if (_pooled.Contains(obj)) return;

            // Bersihkan sisa partikel & trail agar tidak 'flash' saat dipake ulang.
            // Komponen di-cache sekali per instance supaya tidak alloc tiap despawn.
            if (!_refsCache.TryGetValue(obj, out CachedRefs refs))
            {
                refs = new CachedRefs
                {
                    Particles = obj.GetComponentsInChildren<ParticleSystem>(true),
                    Trails = obj.GetComponentsInChildren<TrailRenderer>(true),
                    Body = obj.GetComponent<Rigidbody>()
                };
                _refsCache[obj] = refs;
            }

            var particles = refs.Particles;
            for (int i = 0; i < particles.Length; i++)
            {
                if (particles[i] != null) particles[i].Clear();
            }

            var trails = refs.Trails;
            for (int i = 0; i < trails.Length; i++)
            {
                if (trails[i] != null) trails[i].Clear();
            }

            var rb = refs.Body;
            if (rb != null)
            {
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }

            instanceToPrefabMap.TryGetValue(obj, out GameObject prefab);

            // Reset skala ke skala prefab supaya VFX yang di-scale besar tidak
            // "membesar permanen" saat dipakai ulang.
            if (prefab != null)
                obj.transform.localScale = GetInitialScale(prefab);

            obj.SetActive(false);
            obj.transform.SetParent(transform); // Tarik kembali ke Object Pool agar aman dari Destroy parent

            if (prefab != null && poolDictionary.TryGetValue(prefab, out Queue<GameObject> queue))
            {
                _pooled.Add(obj);
                queue.Enqueue(obj);
            }
            else
            {
                // Jika tidak tercatat di pool, hancurkan biasa (fallback)
                Destroy(obj);
            }
        }

        /// <summary>
        /// Mengembalikan objek ke dalam pool setelah jeda waktu tertentu.
        /// </summary>
        public void Despawn(GameObject obj, float delay)
        {
            if (obj == null) return;

            if (delay <= 0f)
            {
                Despawn(obj);
                return;
            }

            if (gameObject.activeInHierarchy)
            {
                delayedDespawns.Add(new DelayedDespawnData { Obj = obj, DespawnTime = Time.time + delay });
            }
            else
            {
                Despawn(obj);
            }
        }

        private void Update()
        {
            for (int i = delayedDespawns.Count - 1; i >= 0; i--)
            {
                if (Time.time >= delayedDespawns[i].DespawnTime)
                {
                    // Jangan sentuh objek yang sudah kembali ke pool lebih awal
                    // (mis. DespawnAll saat pindah scene).
                    if (!_pooled.Contains(delayedDespawns[i].Obj))
                        Despawn(delayedDespawns[i].Obj);

                    delayedDespawns.RemoveAt(i);
                }
            }
        }
    }
}
