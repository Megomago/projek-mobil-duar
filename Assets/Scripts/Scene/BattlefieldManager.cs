using UnityEngine;

namespace Weapons
{
    public class BattlefieldManager : MonoBehaviour
    {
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

        [Header("=== UI SETTINGS ===")]
        [Tooltip("Wadah HUD di Canvas Battlefield")]
        public RectTransform mainHUDContainer;

        // Snapshot handoff — dipakai karena SceneHandoff di-clear setelah Start.
        private class SeamlessState
        {
            public GameObject vehicle;
            public GameObject player;
            public Quaternion rotation;
            public Vector3 velocity;
            public Vector3 angular;
            public bool engine;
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

            // --- SPAWN PLAYER ---
            GameObject spawnedPlayer = SpawnPlayer();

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

            bool seamless = SceneHandoff.WasDriving;
            if (seamless)
            {
                // Salin dulu. VehicleStatsManager.Start() bisa menimpa engine &
                // fuel setelah Start ini, jadi apply-nya ditunda 1 frame.
                _seamless = new SeamlessState
                {
                    vehicle = spawnedVehicle,
                    player = spawnedPlayer,
                    rotation = SceneHandoff.VehicleRotation,
                    velocity = SceneHandoff.Velocity,
                    angular = SceneHandoff.AngularVelocity,
                    engine = SceneHandoff.EngineRunning,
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
                    StartCoroutine(FreezeVehicleAfterSettle(spawnedVehicle));
                }
            }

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

                        // CalculateAndApplyStats() bisa saja mematikan mesin saat grid
                        // belum lengkap. Pasang ulang state handoff setelah ini.
                        if (_seamless != null && !_seamlessFinished) ApplySeamlessState(full: false);
                    }
                }));
        }

        private System.Collections.IEnumerator ApplySeamlessNextFrame()
        {
            // Tunggu semua Awake/Start (terutama VehicleStatsManager) selesai —
            // kalau tidak, engineRunning=true kita akan ditimpa jadi false.
            yield return null;
            ApplySeamlessState(full: true);
        }

        private System.Collections.IEnumerator KeepSeamlessGuards()
        {
            // Jaga state selama badai reda + grid load. Sengaja TIDAK menyentuh
            // throttle/steer supaya input W/A/D dari player tetap hidup.
            float elapsed = 0f;
            while (_seamless != null && elapsed < 3f)
            {
                elapsed += Time.unscaledDeltaTime;
                ApplySeamlessState(full: false);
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

            // Fuel/baterai ikut dijaga: VehicleStatsManager.Update mematikan mesin
            // kalau fuel 0 (bisa terjadi sebelum grid selesai di-load).
            VehicleStatsManager stats = s.vehicle.GetComponent<VehicleStatsManager>();
            if (stats != null && s.engine)
            {
                stats.currentFuelAmount = Mathf.Max(stats.currentFuelAmount, s.fuel);
                stats.currentBatteryAmount = Mathf.Max(stats.currentBatteryAmount, s.battery);
            }

            // Guard juga dicakup di mode ringan: komponen lain (grid/stats)
            // bisa mengunci movement atau mengubah kinematic setelah apply penuh.
            vc.movementLocked = false;
            Rigidbody guardRb = s.vehicle.GetComponent<Rigidbody>();
            if (guardRb != null && guardRb.isKinematic) guardRb.isKinematic = false;

            vc.engineRunning = s.engine;
            if (!full) return;

            vc.currentRPM = Mathf.Max(vc.currentRPM, s.rpm);

            s.vehicle.transform.rotation = s.rotation;
            Rigidbody rb = s.vehicle.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.isKinematic = false;
                rb.velocity = s.velocity;
                rb.angularVelocity = s.angular;
                rb.WakeUp();
            }

            // SetMovementLocked(false) mengosongkan input → restore SESUDAH itu.
            vc.SetMovementLocked(false, freezeRigidbody: false);
            vc.currentGearIndex = s.gear;
            vc.isReverse = s.reverse;
            vc.throttleInput = s.throttle;
            vc.steerInput = s.steer;

            EngineAudio audio = s.vehicle.GetComponent<EngineAudio>();
            if (audio != null)
            {
                bool bridgeActive = SandstormTransition.Instance != null
                                 && SandstormTransition.Instance.IsAudioBridgeActive;
                audio.SyncEngineState(s.audioSamples, s.audioClip, bridgeActive);
                if (bridgeActive)
                    SandstormTransition.Instance.NotifyDestinationAudioReady(audio);
            }

            // Dudukkan player di kursi driver (camera, HUD, turret langsung aktif).
            if (!s.entered)
            {
                VehicleEntry entry = s.vehicle.GetComponent<VehicleEntry>();
                if (entry != null && s.player != null)
                {
                    entry.ForceEnter(s.player.GetComponent<PlayerController>());
                    s.entered = true;
                }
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

        private GameObject SpawnPlayer()
        {
            Transform spawnT = playerSpawnPoint != null ? playerSpawnPoint : vehicleSpawnPoint;
            Vector3 pos = spawnT != null ? spawnT.position : Vector3.zero;
            Quaternion rot = spawnT != null ? spawnT.rotation : Quaternion.identity;

            // Offset player spawn a few meters behind/left of vehicle spawn
            Vector3 offset = (spawnT ? -spawnT.forward * 3f - spawnT.right * 1.5f : new Vector3(-3f, 0f, -3f));
            pos += offset;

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
    }
}
