using UnityEngine;

namespace Weapons
{
    /// <summary>Jenis titik bidik yang dihasilkan provider.</summary>
    public enum TurretAimKind
    {
        None,
        Crosshair,
        Module,
        Wheel,
        Body
    }

    /// <summary>
    /// Hasil resolusi bidik yang dikirim ke ManualTurretController.
    /// Struct readonly supaya tidak ada alokasi tiap frame.
    /// </summary>
    public readonly struct TurretAimTarget
    {
        public readonly bool isValid;
        public readonly Vector3 point;
        public readonly TurretAimKind kind;
        public readonly float distance;

        public TurretAimTarget(Vector3 point, TurretAimKind kind, float distance)
        {
            this.isValid = true;
            this.point = point;
            this.kind = kind;
            this.distance = distance;
        }

        /// <summary>default(TurretAimTarget) = tidak ada target.</summary>
        public static TurretAimTarget Invalid => default;
    }

    /// <summary>
    /// Kontrak provider bidik. Provider sengaja PASIF: tidak punya Update/LateUpdate.
    /// ManualTurretController yang memanggil GetAimTarget() di LateUpdate-nya.
    /// </summary>
    public interface ITurretAimProvider
    {
        bool IsActive { get; }
        TurretAimTarget GetAimTarget();
    }
}
