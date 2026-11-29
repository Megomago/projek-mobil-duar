using UnityEngine;

/// <summary>
/// Operan state kendaraan lintas scene supaya transisi badai terasa seamless.
/// Diisi SandstormTrigger tepat sebelum scene pindah, dibaca BattlefieldManager
/// di scene tujuan, lalu di-clear.
/// </summary>
public static class SceneHandoff
{
    public static bool WasDriving;

    public static Quaternion VehicleRotation;
    public static Vector3 VehiclePosition;
    public static Vector3 Velocity;
    public static Vector3 AngularVelocity;

    public static bool EngineRunning;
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
            VehicleController[] all = UnityEngine.Object.FindObjectsOfType<VehicleController>();
            foreach (VehicleController candidate in all)
            {
                if (candidate == null || !candidate.gameObject.activeInHierarchy) continue;
                if (!candidate.movementLocked) { activeVc = candidate; break; }
            }
            if (activeVc == null) return;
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

        ActiveEngineAudio = vehicle.GetComponent<EngineAudio>();
        EngineAudioTimeSamples = -1;
        EngineAudioClip = ActiveEngineAudio != null && ActiveEngineAudio.engineAudioSource != null
            ? ActiveEngineAudio.engineAudioSource.clip : null;
    }

    public static void Reset()
    {
        WasDriving = false;
        VehicleRotation = Quaternion.identity;
        VehiclePosition = Vector3.zero;
        Velocity = Vector3.zero;
        AngularVelocity = Vector3.zero;
        EngineRunning = false;
        Rpm = 0f;
        GearIndex = 1;
        IsReverse = false;
        Throttle = 0f;
        Steer = 0f;
        Fuel = 0f;
        Battery = 0f;
        CameraYaw = 0f;
        CameraPitch = 0f;
        InputVertical = 0f;
        InputHorizontal = 0f;
        InputHandbrake = 0f;
        ActiveEngineAudio = null;
        EngineAudioTimeSamples = -1;
        EngineAudioClip = null;
    }
}
