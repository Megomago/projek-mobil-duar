#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using Weapons;

[InitializeOnLoad]
public static class DebugAITargetTest
{
    static DebugAITargetTest()
    {
        EditorApplication.delayCall += RunTest;
    }

    [MenuItem("Tools/Debug AI Aim Test")]
    public static void RunTest()
    {
        Debug.Log("========== STARTING DEBUG AI AIM TEST ==========");

        // Load prefabs
        GameObject enemyPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Pre mobil/Sedan AK musuh/Sedan AK musuh.prefab");
        GameObject prospectPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Pre mobil/Sedan AK/Sedan AK.prefab");
        GameObject landmaxPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Pre mobil/Van MBG/Grandmax.prefab");

        if (enemyPrefab == null || prospectPrefab == null || landmaxPrefab == null)
        {
            Debug.LogError("Gagal memuat salah satu prefab!");
            return;
        }

        GameObject enemy = Object.Instantiate(enemyPrefab, new Vector3(337.59f, 0.37f, 188.26f), Quaternion.identity);
        GameObject prospect = Object.Instantiate(prospectPrefab, new Vector3(179.13f, 0.46f, 191.63f), Quaternion.identity);
        GameObject landmax = Object.Instantiate(landmaxPrefab, new Vector3(179.13f, 0.46f, 191.63f), Quaternion.identity);

        try
        {
            TestVehicleAim(enemy, prospect, "PROSPECT (Sedan AK)");
            TestVehicleAim(enemy, landmax, "LANDMAX (Grandmax)");
        }
        catch (System.Exception ex)
        {
            Debug.LogError($"Exception in test: {ex}");
        }
        finally
        {
            Object.DestroyImmediate(enemy);
            Object.DestroyImmediate(prospect);
            Object.DestroyImmediate(landmax);
        }

        Debug.Log("========== END DEBUG AI AIM TEST ==========");
    }

    private static void TestVehicleAim(GameObject enemy, GameObject targetVehicle, string label)
    {
        Debug.Log($"\n--- TESTING: {label} ---");

        VehicleEntry entry = targetVehicle.GetComponentInChildren<VehicleEntry>(true);
        Debug.Log($"VehicleEntry: {(entry != null ? entry.gameObject.name : "NULL")}");

        TargetAimSnapshot snapshot = TargetAimSnapshot.EnsureOn(targetVehicle.transform);
        TurretAimTarget bodyAim = snapshot.GetBodyPoint(enemy.transform.position);
        Debug.Log($"Body Center World: {bodyAim.point}, isValid: {bodyAim.isValid}, dist: {bodyAim.distance}");

        bool hasMod = snapshot.TryGetModulePoint(enemy.transform.position, out TurretAimTarget modAim);
        Debug.Log($"TryGetModulePoint: hasMod={hasMod}, point={modAim.point}, kind={modAim.kind}");

        bool hasWheel = snapshot.TryGetWheelPoint(enemy.transform.position, out TurretAimTarget wheelAim);
        Debug.Log($"TryGetWheelPoint: hasWheel={hasWheel}, point={wheelAim.point}");

        Collider[] cols = targetVehicle.GetComponentsInChildren<Collider>(true);
        Debug.Log($"Total colliders on target: {cols.Length}");
        foreach (var c in cols)
        {
            bool pass = c.enabled && !c.isTrigger && !(c is WheelCollider);
            bool dyn = IsUnderDynamicSource(c.transform);
            Debug.Log($"  Col: {c.gameObject.name} ({c.GetType().Name}) enabled={c.enabled} trigger={c.isTrigger} passFilter={pass} dynSource={dyn} boundsCenter={c.bounds.center}");
        }

        ManualTurretController turret = enemy.GetComponentInChildren<ManualTurretController>(true);
        if (turret != null)
        {
            AITurretAimProvider aiProv = turret.aiAimProvider;
            if (aiProv == null) aiProv = enemy.GetComponentInChildren<AITurretAimProvider>(true);
            Debug.Log($"Turret: {turret.gameObject.name}, aiAimProvider priority: {(aiProv != null ? aiProv.priority.ToString() : "NULL")}");

            if (aiProv != null)
            {
                aiProv.aiTarget = targetVehicle.transform;
                aiProv.isActive = true;
                TurretAimTarget targetAim = aiProv.GetAimTarget();
                Debug.Log($"aiProv.GetAimTarget: point={targetAim.point}, kind={targetAim.kind}, LastRawAimPoint={aiProv.LastRawAimPoint}");
            }
        }
    }

    private static bool IsUnderDynamicSource(Transform t)
    {
        if (t == null) return false;
        if (t.GetComponentInParent<WheelHealth>() != null) return true;
        if (t.GetComponentInParent<WheelEffects>() != null) return true;
        return t.GetComponentInParent<Weapons.ManualTurretController>() != null;
    }
}
#endif
