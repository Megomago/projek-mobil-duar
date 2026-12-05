using System.Collections.Generic;
using UnityEngine;

namespace Weapons
{
    public class BattlefieldManager : MonoBehaviour
    {
        /// <summary>
        /// Perilaku posisi mobil setelah transisi badai.
        /// </summary>
        public enum SeamlessPositionMode
        {
            /// <summary>Muncul di vehicleSpawnPoint, kecepatan & arah laju tetap terbawa (diputar sesuai orientasi spawn).</summary>
            SpawnPointWithMomentum = 0,
            /// <summary>Muncul di vehicleSpawnPoint, mobil berhenti (velocity 0).</summary>
            SpawnPoint = 1,
            /// <summary>Lanjut dari posisi & kecepatan terakhir di scene asal (seamless posisi penuh).</summary>
            PreservePosition = 2
        }
        [Header("=== DATABASE ===")]
        public VehicleDatabase vehicleDatabase;
        public ModuleDatabase moduleDatabase;

        [Header("=== SPAWN SETTINGS ===")]
        [Tooltip("Titik awal mobil di-spawn saat masuk Battlefield")]
        public Transform vehicleSpawnPoint;

        [Tooltip("Prefab player (capsule + PlayerController). Kosongin kalo mau spawn default capsule.")]
        public GameObject playerPrefab;

        [Tooltip("Titik spawn player (pake vehicleSpawnPoint kalo kosong)")]
        public Transform playerSpawnPoint;

        [Tooltip("Perilaku posisi mobil setelah lewat badai: SpawnPointWithMomentum (default), SpawnPoint (berhenti), atau PreservePosition (lanjut posisi terakhir).")]
        public SeamlessPositionMode seamlessPositionMode = SeamlessPositionMode.SpawnPointWithMomentum;

        [Header("=== UI SETTINGS ===")]
        [Tooltip("Wadah HUD di Canvas Battlefield")]
        public RectTransform mainHUDContainer;

        // Snapshot handoff — dipakai karena SceneHandoff di-clear setelah Start.
        private class SeamlessState
        {
            public GameObject vehicle;
            public GameObject player;
            public SeamlessPositionMode positionMode;
            public Vector3 position;
            public Quaternion rotation;
            public Vector3 velocity;
            public Vector3 angular;
            public bool engine;
            public bool lights;
            public float rpm;
            public int gear;
            public bool reverse;
            public float throttle;
            public float steer;
            public float fuel;
            public float battery;
            public float cameraYaw;
            public float cameraPitch;
            public float inputVertical;
            public float inputHorizontal;
            public float inputHandbrake;
            public int audioSamples;
            public AudioClip audioClip;
            public bool entered;
        }
        private SeamlessState _seamless;
        private bool _feedInput;
        private int _graceFrames;
        private bool _seamlessFinished;

        private void Start()
        {
            if (vehicleDatabase == null || vehicleDatabase.allVehicles.Count == 0)
            {
                Debug.LogError("[BattlefieldManager] VehicleDatabase kosong atau belum dipasang!");
                SceneHandoff.Reset(); // jangan sampai state nyangkut ke scene berikutnya
                return;
            }

            // Sama seperti LoadoutManager: prioritas UID (anti-bug saat rename mobil),
            // fallback nama untuk save lama, terakhir fallback ke mobil pertama.
            string savedVehicleUid = PlayerPrefs.GetString("SelectedVehicleUID", "");
            string savedVehicle = PlayerPrefs.GetString("SelectedVehicle", "");
            VehicleData selectedData = null;

            if (!string.IsNullOrEmpty(savedVehicleUid))
                selectedData = vehicleDatabase.GetVehicleByUID(savedVehicleUid);
            if (selectedData == null && !string.IsNullOrEmpty(savedVehicle))
                selectedData = vehicleDatabase.GetVehicleByName(savedVehicle);

            if (selectedData == null)
            {
                selectedData = vehicleDatabase.allVehicles[0];
            }

            bool hasTimeOfDayHandoff = SceneHandoff.HasTimeOfDay;
            float handoffTimeOfDay = SceneHandoff.TimeOfDayHour;

            // --- SPAWN PLAYER ---
            // Kalau datang dari badai dengan jalan kaki, taruh player di posisi
            // terakhirnya, bukan di spawn point.
            bool seamless = SceneHandoff.WasDriving;
            bool restorePlayerTransform = !seamless && SceneHandoff.HasPlayerTransform;
            GameObject spawnedPlayer = SpawnPlayer(restorePlayerTransform,
                                                    SceneHandoff.PlayerPosition,
                                                    SceneHandoff.PlayerRotation);

            // --- SPAWN MOBIL ---
            Vector3 spawnPos = vehicleSpawnPoint != null ? vehicleSpawnPoint.position : Vector3.zero;
            Quaternion spawnRot = vehicleSpawnPoint != null ? vehicleSpawnPoint.rotation : Quaternion.identity;

            GameObject spawnedVehicle = Instantiate(selectedData.vehiclePrefab, spawnPos, spawnRot);

            string vehicleName = selectedData.vehicleName;
            spawnedVehicle.name = vehicleName;

            VehicleStatsManager statsManager = spawnedVehicle.GetComponent<VehicleStatsManager>();

            var vehicleGridSystem = statsManager != null ? statsManager.gridSystem : null;

            var weaponTrigger = spawnedVehicle.GetComponent<VehicleGridWeaponTrigger>();
            if (weaponTrigger == null)
            {
                weaponTrigger = spawnedVehicle.AddComponent<VehicleGridWeaponTrigger>();
            }

            if (weaponTrigger != null)
            {
                if (mainHUDContainer != null)
                {
                    weaponTrigger.hudContainer = mainHUDContainer;
                }
            }

            // Modul tetap konsisten walau trigger kena saat jalan kaki.
            List<SceneHandoff.ModuleState> moduleSnapshot = SceneHandoff.HasModuleSnapshot
                ? new List<SceneHandoff.ModuleState>(SceneHandoff.ModuleStates)
                : null;
            if (seamless)
            {
                // Salin dulu. VehicleStatsManager.Start() bisa menimpa engine &
                // fuel setelah Start ini, jadi apply-nya ditunda 1 frame.
                _seamless = new SeamlessState
                {
                    vehicle = spawnedVehicle,
                    player = spawnedPlayer,
                    positionMode = seamlessPositionMode,
                    position = SceneHandoff.VehiclePosition,
                    rotation = SceneHandoff.VehicleRotation,
                    velocity = SceneHandoff.Velocity,
                    angular = SceneHandoff.AngularVelocity,
                    engine = SceneHandoff.EngineRunning,
                    lights = SceneHandoff.LightsOn,
                    rpm = SceneHandoff.Rpm,
                    gear = SceneHandoff.GearIndex,
                    reverse = SceneHandoff.IsReverse,
                    throttle = SceneHandoff.Throttle,
                    steer = SceneHandoff.Steer,
                    fuel = SceneHandoff.Fuel,
                    battery = SceneHandoff.Battery,
                    cameraYaw = SceneHandoff.CameraYaw,
                    cameraPitch = SceneHandoff.CameraPitch,
                    inputVertical = SceneHandoff.InputVertical,
                    inputHorizontal = SceneHandoff.InputHorizontal,
                    inputHandbrake = SceneHandoff.InputHandbrake,
                    audioSamples = SceneHandoff.EngineAudioTimeSamples,
                    audioClip = SceneHandoff.EngineAudioClip
                };
                StartCoroutine(ApplySeamlessNextFrame());
                StartCoroutine(KeepSeamlessGuards());
            }
            else
            {
                VehicleController vc = spawnedVehicle.GetComponent<VehicleController>();
                if (vc != null)
                {
                    // Spawn normal: kunci input dulu, jangan freeze rigidbody —
                    // biarkan mobil jatuh & settle, baru di-freeze setelahnya.
                    vc.SetMovementLocked(true, freezeRigidbody: false);
                    vc.lightsOn = SceneHandoff.LightsOn;
                    StartCoroutine(FreezeVehicleAfterSettle(spawnedVehicle));
                }
            }

            ApplyTimeOfDayHandoff(hasTimeOfDayHandoff, handoffTimeOfDay);

            // Handoff sudah disalin → jangan sampai bocor ke scene berikutnya.
            SceneHandoff.Reset();

            // ForceEnter() sudah menyalakan input saat seamless — jangan dimatikan lagi.
            if (weaponTrigger != null && !seamless)
                weaponTrigger.usePlayerInput = false;

            #if UNITY_EDITOR
            Debug.Log("[BattlefieldManager] Vehicle spawned: " + vehicleName + " | Player is on foot. Walk to car and press E to enter.");
            #endif

            // Load grid modules async — spread across frames to avoid freeze
            if (vehicleGridSystem != null && moduleDatabase != null)
                StartCoroutine(GridSaveSystem.LoadGridAsync(vehicleName, vehicleGridSystem, moduleDatabase, (current, total) =>
                {
                    if (current >= total)
                    {
                        // Grid selesai di-load → ammo dari save boleh di-persist lagi
                        if (statsManager != null)
                            statsManager.isGridFullyLoaded = true;

                        // Matikan turret lagi karena module baru di-install dengan turret aktif
                        var turrets = spawnedVehicle.GetComponentsInChildren<Weapons.ManualTurretController>(true);
                        foreach (var t in turrets)
                            if (t != null) t.enabled = false;

                        // Kembalikan kerusakan/ammo/modul hancur dari scene sebelumnya.
                        // UninstallModule di battle TIDAK menulis save garasi.
                        if (moduleSnapshot != null)
                            ApplyModuleHandoff(vehicleGridSystem, moduleSnapshot);

                        // CalculateAndApplyStats() bisa saja mematikan mesin saat grid
                        // belum lengkap. Pasang ulang state handoff setelah ini.
                        if (_seamless != null)
                        {
                            if (!_seamlessFinished) ApplySeamlessState(full: false);

                            // Terapkan fuel/baterai persis setelah kapasitas final
                            // diketahui, walau guard sudah selesai lebih dulu.
                            ApplySeamlessResources(true);
                        }
                    }
                }));
        }

        private System.Collections.IEnumerator ApplySeamlessNextFrame()
        {
            // Tunggu semua Awake/Start (terutama VehicleStatsManager) selesai —
            // kalau tidak, engineRunning=true kita akan ditimpa jadi false.
            yield return null;

            try
            {
                ApplySeamlessState(full: true);
            }
            catch (System.Exception e)
            {
                // Satu komponen bermasalah (mis. audio) tidak boleh membuat
                // player tertinggal di luar mobil setelah badai.
                Debug.LogException(e, this);
                if (_seamless != null && !_seamless.entered)
                    ForceEnterSeamless(_seamless);
            }
        }

        /// <summary>
        /// Masukkan player ke kursi driver. Dipisah supaya bisa dipanggil ulang
        /// sebagai fallback kalau ApplySeamlessState gagal di tengah jalan.
        /// </summary>
        private static void ForceEnterSeamless(SeamlessState s)
        {
            if (s == null || s.vehicle == null || s.player == null) return;

            VehicleEntry entry = s.vehicle.GetComponent<VehicleEntry>();
            PlayerController pc = s.player.GetComponent<PlayerController>();
            if (entry == null || pc == null) return;

            entry.ForceEnter(pc);
            s.entered = true;
        }

        /// <summary>
        /// Terapkan snapshot modul dari scene sebelumnya SETELAH grid selesai
        /// di-load. Modul yang hancur di battle dihapus lagi; HP/ammo yang masih
        /// hidup dikembalikan. Tidak memanggil SaveGrid sama sekali.
        /// </summary>
        private void ApplyModuleHandoff(VehicleGridSystem grid, List<SceneHandoff.ModuleState> states)
        {
            if (grid == null || states == null || states.Count == 0) return;

            var map = new Dictionary<string, SceneHandoff.ModuleState>(states.Count);
            foreach (SceneHandoff.ModuleState s in states)
                if (s != null && !string.IsNullOrEmpty(s.key) && !map.ContainsKey(s.key))
                    map.Add(s.key, s);

            // Copy dulu karena UninstallModule mengubah installedModules.
            var installed = new List<PlacedModule>(grid.installedModules);
            foreach (PlacedModule pm in installed)
            {
                if (pm == null || pm.moduleTemplate == null) continue;
                string key = SceneHandoff.ModuleKey(pm.moduleTemplate.UID, pm.zoneName,
                                                    pm.gridPosition.x, pm.gridPosition.y, pm.rotationAngle);
                SceneHandoff.ModuleState state;
                if (!map.TryGetValue(key, out state)) continue;

                if (state.destroyed)
                {
                    grid.UninstallModule(pm);
                    continue;
                }

                pm.currentHealth = Mathf.Max(0f, state.health);
                pm.currentAmmoPoint = Mathf.Max(0f, state.ammo);
                pm.ammoLoadedFromSave = true; // jangan di-refill VehicleStatsManager.Start

                if (pm.spawnedPrefab != null)
                {
                    VehicleModuleComponent comp = pm.spawnedPrefab.GetComponentInChildren<VehicleModuleComponent>(true);
                    if (comp != null) comp.currentHealth = pm.currentHealth;
                }
                map.Remove(key);
            }

            // Sisa map = modul yang dipasang SAAT battle (tidak ada di save garasi).
            // Sebelumnya data ini cuma di-capture lalu dibuang, jadi modul yang
            // dipasang di tengah pertempuran hilang setelah pindah scene.
            if (map.Count > 0 && moduleDatabase != null)
            {
                foreach (SceneHandoff.ModuleState state in map.Values)
                {
                    if (state == null || state.destroyed) continue;
                    if (!TryParseModuleKey(state.key, out string uid, out string zoneName,
                                           out int cellX, out int cellY, out int rotation))
                        continue;

                    ModuleTemplate template = moduleDatabase.GetModuleByUID(uid);
                    if (template == null) continue;

                    PlacedModule reinstalled = grid.InstallModule(
                        template, zoneName, new Vector2Int(cellX, cellY), rotation, bypassInternal: true);
                    if (reinstalled == null) continue;

                    reinstalled.currentHealth = Mathf.Max(0f, state.health);
                    reinstalled.currentAmmoPoint = Mathf.Max(0f, state.ammo);
                    reinstalled.ammoLoadedFromSave = true;

                    if (reinstalled.spawnedPrefab != null)
                    {
                        VehicleModuleComponent comp = reinstalled.spawnedPrefab
                            .GetComponentInChildren<VehicleModuleComponent>(true);
                        if (comp != null) comp.currentHealth = reinstalled.currentHealth;
                    }
                }
            }

            VehicleStatsManager stats = grid.GetComponent<VehicleStatsManager>();
            if (stats != null) stats.MarkStatsDirty();

            #if UNITY_EDITOR
            Debug.Log("[BattlefieldManager] Module handoff diterapkan: " + states.Count + " entri");
            #endif
        }

        /// <summary>
        /// Pecah key modul format "uid|zone|x|y|rot" (dibuat SceneHandoff.ModuleKey).
        /// Zona disatukan lagi kalau namanya kebetulan mengandung '|'.
        /// </summary>
        private static bool TryParseModuleKey(string key, out string uid, out string zoneName,
                                               out int cellX, out int cellY, out int rotation)
        {
            uid = null;
            zoneName = null;
            cellX = 0;
            cellY = 0;
            rotation = 0;

            if (string.IsNullOrEmpty(key)) return false;

            string[] parts = key.Split('|');
            if (parts.Length < 5) return false;

            if (!int.TryParse(parts[parts.Length - 3], out cellX)) return false;
            if (!int.TryParse(parts[parts.Length - 2], out cellY)) return false;
            if (!int.TryParse(parts[parts.Length - 1], out rotation)) return false;

            uid = parts[0];
            zoneName = string.Join("|", parts, 1, parts.Length - 4);
            return !string.IsNullOrEmpty(uid) && !string.IsNullOrEmpty(zoneName);
        }

        /// <summary>
        /// Tulis ulang fuel/baterai persis seperti scene asal, di-clamp ke
        /// kapasitas final. recalc=true memaksa stats dihitung ulang dulu supaya
        /// kapasitas dari modul grid sudah ikut (dipanggil setelah grid load).
        /// </summary>
        private void ApplySeamlessResources(bool recalc)
        {
            SeamlessState s = _seamless;
            if (s == null || s.vehicle == null) return;

            VehicleStatsManager stats = s.vehicle.GetComponent<VehicleStatsManager>();
            if (stats == null) return;

            if (recalc) stats.CalculateAndApplyStats();

            stats.currentFuelAmount = Mathf.Clamp(s.fuel, 0f, Mathf.Max(0f, stats.currentFuelCapacity));
            stats.currentBatteryAmount = Mathf.Clamp(s.battery, 0f, Mathf.Max(0f, stats.currentBatteryCapacity));
        }

        private System.Collections.IEnumerator KeepSeamlessGuards()
        {
            // Jaga state selama badai reda + grid load. Sengaja TIDAK menyentuh
            // throttle/steer supaya input W/A/D dari player tetap hidup.
            float elapsed = 0f;
            while (_seamless != null && elapsed < 3f)
            {
                if (_seamless.vehicle == null) break;

                // Player sudah keluar / parkir → jangan paksa engine & input
                // lagi. Tanpa ini, keluar mobil tepat setelah transisi akan
                // langsung ditarik masuk lagi / mesin dinyalakan paksa.
                VehicleEntry guardEntry = _seamless.vehicle.GetComponent<VehicleEntry>();
                if (_seamless.entered
                    && (guardEntry == null || VehicleEntry.ActiveVehicle != guardEntry))
                    break;

                elapsed += Time.unscaledDeltaTime;
                ApplySeamlessState(full: false);

                // Grid sudah lengkap → state sudah dipasang ulang oleh callback.
                // Jangan paksa engine/movement sampai 3 detik penuh (player jadi
                // tidak bisa mematikan mesin atau keluar tepat setelah transisi).
                VehicleStatsManager guardStats = _seamless.vehicle.GetComponent<VehicleStatsManager>();
                if (guardStats != null && guardStats.isGridFullyLoaded)
                    break;

                yield return null;
            }
            _seamlessFinished = true; // grid callback tidak boleh meng-unlock lagi
        }

        private void ApplySeamlessState(bool full)
        {
            SeamlessState s = _seamless;
            if (s == null || s.vehicle == null) return;

            VehicleController vc = s.vehicle.GetComponent<VehicleController>();
            if (vc == null) return;

            // Fuel/baterai: pakai nilai PERSIS dari scene asal. Jangan pakai
            // Mathf.Max — itu membuat tangki selalu terisi penuh tiap transisi.
            // Baru ditulis setelah kapasitas final (grid selesai load), kalau
            // tidak clamp-nya memotong isi tangki yang berasal dari modul.
            VehicleStatsManager stats = s.vehicle.GetComponent<VehicleStatsManager>();
            if (stats != null && stats.isGridFullyLoaded)
                ApplySeamlessResources(false);

            // Guard juga dicakup di mode ringan: komponen lain (grid/stats)
            // bisa mengunci movement atau mengubah kinematic setelah apply penuh.
            vc.movementLocked = false;
            Rigidbody guardRb = s.vehicle.GetComponent<Rigidbody>();
            if (guardRb != null && guardRb.isKinematic) guardRb.isKinematic = false;

            vc.engineRunning = s.engine;
            vc.lightsOn = s.lights;
            if (!full) return;

            vc.currentRPM = Mathf.Max(vc.currentRPM, s.rpm);

            Rigidbody rb = s.vehicle.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.isKinematic = false;

                switch (s.positionMode)
                {
                    case SeamlessPositionMode.PreservePosition:
                        // Seamless posisi penuh: lanjut dari posisi & kecepatan scene asal.
                        rb.position = s.position;
                        rb.rotation = s.rotation;
                        rb.velocity = s.velocity;
                        rb.angularVelocity = s.angular;
                        break;

                    case SeamlessPositionMode.SpawnPointWithMomentum:
                        // Mobil sudah di vehicleSpawnPoint dengan orientasi gate.
                        // Momentum lama diputar mengikuti orientasi baru: kecepatan
                        // dan arah laju terasa nyambung, tapi tetap muncul di gate.
                        Quaternion fromRot = s.rotation;
                        Quaternion toRot = rb.rotation;
                        Vector3 localVelocity = Quaternion.Inverse(fromRot) * s.velocity;
                        Vector3 localAngular = Quaternion.Inverse(fromRot) * s.angular;
                        rb.velocity = toRot * localVelocity;
                        rb.angularVelocity = toRot * localAngular;
                        break;

                    default: // SpawnPoint
                        rb.velocity = Vector3.zero;
                        rb.angularVelocity = Vector3.zero;
                        break;
                }

                rb.WakeUp();
            }
            else if (s.positionMode == SeamlessPositionMode.PreservePosition)
            {
                s.vehicle.transform.SetPositionAndRotation(s.position, s.rotation);
            }

            // SetMovementLocked(false) mengosongkan input → restore SESUDAH itu.
            vc.SetMovementLocked(false, freezeRigidbody: false);
            vc.currentGearIndex = s.gear;
            vc.isReverse = s.reverse;
            vc.throttleInput = s.throttle;
            vc.steerInput = s.steer;

            // Dudukkan player di kursi driver LEBIH DULU (camera, HUD, turret
            // langsung aktif). Kalau sync audio di bawah error, player tetap
            // berada di dalam mobil — bukan tertinggal jalan kaki.
            if (!s.entered)
                ForceEnterSeamless(s);

            EngineAudio audio = s.vehicle.GetComponent<EngineAudio>();
            if (audio != null)
            {
                bool bridgeActive = SandstormTransition.Instance != null
                                 && SandstormTransition.Instance.IsAudioBridgeActive;
                audio.SyncEngineState(s.audioSamples, s.audioClip, bridgeActive);
                if (bridgeActive)
                    SandstormTransition.Instance.NotifyDestinationAudioReady(audio);
            }

            // Kamera instance baru mulai dari yaw 0 → kembalikan sudut pandang lama.
            if (VehicleCamera.Instance != null)
                VehicleCamera.Instance.SetTarget(s.vehicle.transform, s.cameraYaw, s.cameraPitch);

            // Unity sering me-reset Input axis saat scene load. Suapin input yang
            // sedang ditahan sampai badai selesai, baru lepas ke input live.
            _feedInput = true;
            _graceFrames = 12; // ~0.2 detik, cukup buat jembatan axis yang ke-reset

            #if UNITY_EDITOR
            Debug.Log("[BattlefieldManager] Seamless: engine=" + vc.engineRunning
                      + " rpm=" + vc.currentRPM.ToString("F0")
                      + " gear=" + vc.currentGearIndex
                      + " throttle=" + vc.throttleInput.ToString("F2")
                      + " locked=" + vc.movementLocked
                      + " entered=" + s.entered);
            #endif
        }

        private void LateUpdate()
        {
            #if UNITY_EDITOR
            if (_seamless != null && _seamless.vehicle != null && Time.frameCount % 120 == 0)
            {
                VehicleController dbg = _seamless.vehicle.GetComponent<VehicleController>();
                if (dbg != null)
                    Debug.Log("[Drive-DBG] locked=" + dbg.movementLocked
                              + " rawV=" + Input.GetAxis("Vertical").ToString("F2")
                              + " throttle=" + dbg.throttleInput.ToString("F2")
                              + " speed=" + dbg.speedKmh.ToString("F1")
                              + " engine=" + dbg.engineRunning
                              + " feed=" + _feedInput
                              + " activeCar=" + (VehicleEntry.ActiveVehicle != null));
            }
            #endif

            if (!_feedInput || _seamless == null || _seamless.vehicle == null) return;

            // Turun tiap frame, TIDAK cuma saat badai selesai — kalau tidak,
            // input lama dipaksakan selama ~5 detik dan terasa seperti input mati.
            _graceFrames--;
            if (_graceFrames <= 0)
            {
                _feedInput = false;
                return;
            }

            VehicleController vc = _seamless.vehicle.GetComponent<VehicleController>();
            if (vc == null) return;

            // LateUpdate jalan setelah VehicleController.Update, jadi nilai ini
            // yang dipakai FixedUpdate berikutnya.
            float v = _seamless.inputVertical;
            bool reverse = vc.isReverse; // pakai state asli, bukan tebakan dari gear index
            vc.throttleInput = reverse ? Mathf.Max(0f, -v) : Mathf.Max(0f, v);
            vc.brakeInput    = reverse ? Mathf.Max(0f,  v) : Mathf.Max(0f, -v);
            vc.steerInput    = _seamless.inputHorizontal;
            vc.handbrakeInput = _seamless.inputHandbrake;
        }

        private System.Collections.IEnumerator FreezeVehicleAfterSettle(GameObject vehicle)
        {
            if (vehicle == null) yield break;

            Rigidbody rb = vehicle.GetComponent<Rigidbody>();
            var vc = vehicle.GetComponent<VehicleController>();

            // Tunggu mobil jatuh & settle (suspension) sampai rigidbody tidur, maks 4 detik.
            float timeout = 4f;
            float elapsed = 0f;
            while (rb != null && elapsed < timeout && !rb.IsSleeping())
            {
                yield return new WaitForFixedUpdate();
                elapsed += Time.fixedDeltaTime;
            }

            // Player sudah masuk mobil duluan → jangan di-freeze ulang (anti terkunci).
            if (VehicleEntry.ActiveVehicle != null && VehicleEntry.ActiveVehicle.gameObject == vehicle)
                yield break;

            if (vc != null)
                vc.SetMovementLocked(true);
        }

        private GameObject SpawnPlayer(bool useRestoredTransform, Vector3 restoredPosition, Quaternion restoredRotation)
        {
            Transform spawnT = playerSpawnPoint != null ? playerSpawnPoint : vehicleSpawnPoint;

            Vector3 pos;
            Quaternion rot;
            if (useRestoredTransform)
            {
                // Datang dengan jalan kaki lewat badai: posisi terakhir player
                // dipakai apa adanya, tanpa offset spawn mobil.
                pos = restoredPosition;
                rot = restoredRotation;
            }
            else
            {
                pos = spawnT != null ? spawnT.position : Vector3.zero;
                rot = spawnT != null ? spawnT.rotation : Quaternion.identity;

                // Offset player spawn a few meters behind/left of vehicle spawn
                Vector3 offset = (spawnT ? -spawnT.forward * 3f - spawnT.right * 1.5f : new Vector3(-3f, 0f, -3f));
                pos += offset;
            }

            GameObject playerObj;
            if (playerPrefab != null)
            {
                playerObj = Instantiate(playerPrefab, pos, rot);
            }
            else
            {
                playerObj = new GameObject("PlayerCapsule");
                playerObj.transform.position = pos;
                playerObj.transform.rotation = rot;
                playerObj.AddComponent<PlayerController>();
            }

            if (VehicleCamera.Instance != null)
            {
                VehicleCamera.Instance.SetTarget(null);
            }
            else
            {
                Debug.LogWarning("[BattlefieldManager] VehicleCamera.Instance tidak ditemukan!");
            }

            return playerObj;
        }

        private static void ApplyTimeOfDayHandoff(bool hasHandoff, float hour)
        {
            if (!hasHandoff) return;

            TimeOfDayController timeController = FindObjectOfType<TimeOfDayController>();
            if (timeController == null) return;

            timeController.SetTime(hour);
        }
    }
}
