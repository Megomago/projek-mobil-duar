using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Operan state kendaraan lintas scene supaya transisi badai terasa seamless.
/// Diisi SandstormTrigger tepat sebelum scene pindah, dibaca BattlefieldManager
/// di scene tujuan, lalu di-clear.
/// </summary>
public static class SceneHandoff
{
    [System.Serializable]
    public class ModuleState
    {
        public string key;
        public bool destroyed;
        public float health;
        public float ammo;
    }

    /// <summary>Key unik satu slot modul: UID + zona + koordinat + rotasi.</summary>
    public static string ModuleKey(string uid, string zone, int x, int y, int rot)
    {
        return (uid ?? "") + "|" + (zone ?? "") + "|" + x + "|" + y + "|" + rot;
    }

    public static bool HasModuleSnapshot;
    public static readonly List<ModuleState> ModuleStates = new List<ModuleState>();

    public static bool WasDriving;

    public static Quaternion VehicleRotation;
    public static Vector3 VehiclePosition;
    public static Vector3 Velocity;
    public static Vector3 AngularVelocity;

    public static bool EngineRunning;
    public static bool LightsOn;
    public static float Rpm;
    public static int GearIndex;
    public static bool IsReverse;
    public static float Throttle;
    public static float Steer;
    public static float Fuel;
    public static float Battery;

    // Kamera (biar sudut pandang nggak loncat saat scene ganti)
    public static float CameraYaw;
    public static float CameraPitch;

    // Posisi player saat jalan kaki melewati badai (biar tidak teleport ke spawn).
    public static bool HasPlayerTransform;
    public static Vector3 PlayerPosition;
    public static Quaternion PlayerRotation;

    // Time-of-day handoff antar Battlefield <-> Corpbattlefield.
    public static bool HasTimeOfDay;
    public static float TimeOfDayHour;

    // Input yang sedang ditahan saat trigger (Unity sering me-reset axis pas load scene)
    public static float InputVertical;
    public static float InputHorizontal;
    public static float InputHandbrake;

    // Audio handoff (2D bridge → 3D EngineAudio di scene tujuan)
    public static EngineAudio ActiveEngineAudio;
    public static int EngineAudioTimeSamples;
    public static AudioClip EngineAudioClip;

    public static void CaptureFromScene()
    {
        Reset();

        VehicleEntry entry = VehicleEntry.ActiveVehicle;

        // Fallback: ActiveVehicle bisa null kalau player belum sempat enter lewat
        // trigger, tapi mobil nyala & dikendarai. Cari VehicleController aktif.
        VehicleController activeVc = null;
        if (entry == null)
        {
            // Batasi ke mobil player saja. Tanpa filter nama, mobil AI/bot yang
            // kebetulan tidak movementLocked bisa ikut ke-capture dan dipindah
            // posisinya ke scene tujuan.
            string selectedForFallback = PlayerPrefs.GetString("SelectedVehicle", "");

            VehicleController[] all = UnityEngine.Object.FindObjectsOfType<VehicleController>();

            // Pass 1: mobil yang namanya cocok dengan pilihan di garasi.
            foreach (VehicleController candidate in all)
            {
                if (candidate == null || !candidate.gameObject.activeInHierarchy) continue;
                if (candidate.movementLocked) continue;
                if (!string.IsNullOrEmpty(selectedForFallback)
                    && candidate.gameObject.name != selectedForFallback) continue;
                activeVc = candidate;
                break;
            }

            // Pass 2: nama bisa beda (rename mobil / save lama). Hanya dipakai
            // kalau ActivePlayer null (= player sedang nonaktif di dalam mobil).
            // Kalau player memang jalan kaki, jangan pilih mobil parkir.
            if (activeVc == null && PlayerController.ActivePlayer == null)
            {
                foreach (VehicleController candidate in all)
                {
                    if (candidate == null || !candidate.gameObject.activeInHierarchy) continue;
                    if (candidate.movementLocked || candidate.isAI) continue;
                    activeVc = candidate;
                    break;
                }
            }
            if (activeVc == null)
            {
                // Jalan kaki: rekam posisi player supaya tidak teleport ke spawn,
                // lalu tetap rekam modul mobil player agar senjata/HP/ammo
                // konsisten di scene tujuan (WasDriving tetap false).
                CapturePlayerTransform();

                string selected = PlayerPrefs.GetString("SelectedVehicle", "");
                if (!string.IsNullOrEmpty(selected))
                {
                    VehicleStatsManager[] allStats = UnityEngine.Object.FindObjectsOfType<VehicleStatsManager>();
                    foreach (VehicleStatsManager sm in allStats)
                    {
                        if (sm == null || sm.isPreviewMode) continue;
                        if (sm.gameObject.name != selected) continue;

                        VehicleController parkedVc = sm.GetComponent<VehicleController>();
                        if (parkedVc != null)
                            LightsOn = parkedVc.lightsOn;

                        CaptureModules(sm.gameObject);
                        return;
                    }
                }
                return;
            }
        }

        GameObject vehicle = entry != null ? entry.gameObject : activeVc.gameObject;
        WasDriving = true;
        VehicleRotation = vehicle.transform.rotation;
        VehiclePosition = vehicle.transform.position;

        Rigidbody rb = vehicle.GetComponent<Rigidbody>();
        if (rb != null)
        {
            Velocity = rb.velocity;
            AngularVelocity = rb.angularVelocity;
        }

        VehicleController vc = activeVc != null ? activeVc : vehicle.GetComponent<VehicleController>();
        if (vc != null)
        {
            EngineRunning = vc.engineRunning;
            LightsOn = vc.lightsOn;
            Rpm = vc.currentRPM;
            GearIndex = vc.currentGearIndex;
            IsReverse = vc.isReverse;
            Throttle = vc.throttleInput;
            Steer = vc.steerInput;
        }

        // Fuel/baterai ikut dibawa: VehicleStatsManager.Start() di scene baru
        // bisa mengosongkannya sebelum grid selesai di-load → mesin mati sendiri.
        VehicleStatsManager stats = vehicle.GetComponent<VehicleStatsManager>();
        if (stats != null)
        {
            Fuel = stats.currentFuelAmount;
            Battery = stats.currentBatteryAmount;
        }

        if (VehicleCamera.Instance != null)
        {
            CameraYaw = VehicleCamera.Instance.CurrentYaw;
            CameraPitch = VehicleCamera.Instance.CurrentPitch;
        }

        InputVertical = Input.GetAxis("Vertical");
        InputHorizontal = Input.GetAxis("Horizontal");
        InputHandbrake = Input.GetKey(KeyCode.Space) ? 1f : 0f;

        TimeOfDayController timeController = UnityEngine.Object.FindObjectOfType<TimeOfDayController>();
        if (timeController != null)
        {
            HasTimeOfDay = true;
            TimeOfDayHour = timeController.timeOfDay;
        }

        CaptureModules(vehicle);

        ActiveEngineAudio = vehicle.GetComponent<EngineAudio>();
        EngineAudioTimeSamples = -1;
        EngineAudioClip = ActiveEngineAudio != null && ActiveEngineAudio.engineAudioSource != null
            ? ActiveEngineAudio.engineAudioSource.clip : null;
    }

    /// <summary>
    /// Rekam posisi/rotasi player saat menyeberang badai dengan jalan kaki.
    /// Dipakai BattlefieldManager supaya player tidak muncul di spawn point.
    /// </summary>
    private static void CapturePlayerTransform()
    {
        PlayerController pc = PlayerController.ActivePlayer;
        if (pc == null)
        {
            PlayerController[] allPlayers = UnityEngine.Object.FindObjectsOfType<PlayerController>();
            if (allPlayers.Length > 0) pc = allPlayers[0];
        }
        if (pc == null) return;

        HasPlayerTransform = true;
        PlayerPosition = pc.transform.position;
        PlayerRotation = pc.transform.rotation;
    }

    /// <summary>
    /// Rekam status modul: loadout di file save dipakai sebagai baseline.
    /// Modul yang tidak lagi terpasang dianggap HANCUR di battle dan akan tetap
    /// dihapus di scene tujuan (tanpa menimpa save garasi).
    /// </summary>
    public static void CaptureModules(GameObject vehicle)
    {
        ModuleStates.Clear();
        HasModuleSnapshot = false;
        if (vehicle == null) return;

        VehicleGridSystem grid = vehicle.GetComponent<VehicleGridSystem>();
        if (grid == null) return;

        var live = new Dictionary<string, ModuleState>();
        foreach (PlacedModule pm in grid.installedModules)
        {
            if (pm == null || pm.moduleTemplate == null) continue;
            string key = ModuleKey(pm.moduleTemplate.UID, pm.zoneName,
                                   pm.gridPosition.x, pm.gridPosition.y, pm.rotationAngle);
            if (live.ContainsKey(key)) continue;

            float hp = pm.currentHealth;
            float ammo = pm.currentAmmoPoint;
            if (pm.spawnedPrefab != null)
            {
                VehicleModuleComponent comp = pm.spawnedPrefab.GetComponentInChildren<VehicleModuleComponent>(true);
                if (comp != null) hp = comp.currentHealth;
            }
            live[key] = new ModuleState { key = key, destroyed = false, health = hp, ammo = ammo };
        }

        GridSaveSystem.SavedGridLayout baseline = GridSaveSystem.ReadGrid(vehicle.name);
        if (baseline != null)
        {
            foreach (GridSaveSystem.SavedModule saved in baseline.modules)
            {
                string key = ModuleKey(saved.moduleUid, saved.zoneName,
                                       saved.gridX, saved.gridY, saved.rotationAngle);
                if (live.TryGetValue(key, out ModuleState state))
                {
                    ModuleStates.Add(state);
                    live.Remove(key);
                }
                else
                {
                    // Ada di loadout garasi tapi tidak ada di mobil battle → hancur.
                    ModuleStates.Add(new ModuleState { key = key, destroyed = true, health = 0f, ammo = 0f });
                }
            }
        }

        // Modul yang dipasang saat battle (tidak ada di save) ikut terbawa.
        foreach (ModuleState leftover in live.Values)
            ModuleStates.Add(leftover);

        HasModuleSnapshot = true;
    }

    public static void Reset()
    {
        WasDriving = false;
        VehicleRotation = Quaternion.identity;
        VehiclePosition = Vector3.zero;
        Velocity = Vector3.zero;
        AngularVelocity = Vector3.zero;
        EngineRunning = false;
        LightsOn = false;
        Rpm = 0f;
        GearIndex = 1;
        IsReverse = false;
        Throttle = 0f;
        Steer = 0f;
        Fuel = 0f;
        Battery = 0f;
        CameraYaw = 0f;
        CameraPitch = 0f;
        HasPlayerTransform = false;
        PlayerPosition = Vector3.zero;
        PlayerRotation = Quaternion.identity;
        HasTimeOfDay = false;
        TimeOfDayHour = 0f;
        InputVertical = 0f;
        InputHorizontal = 0f;
        InputHandbrake = 0f;
        HasModuleSnapshot = false;
        ModuleStates.Clear();
        ActiveEngineAudio = null;
        EngineAudioTimeSamples = -1;
        EngineAudioClip = null;
    }
}
