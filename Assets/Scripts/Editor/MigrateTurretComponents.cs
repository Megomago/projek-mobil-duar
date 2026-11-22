#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Weapons;

/// <summary>
/// Migrasi sekali jalan dari field lama ManualTurretController ke provider baru.
///
/// URUTAN PENTING:
///  1. Source prefab senjata: tambah provider + salin nilai lama.
///  2. Semua prefab: remap override instance (termasuk nested prefab seperti
///     Talon di dalam Sedan AK musuh). Override lama DIPERTAHANKAN untuk rollback;
///     override baru ditambahkan ke provider dan yang baru dipakai saat runtime.
///  3. Scene yang sedang terbuka: perlakukan sama seperti prefab.
///
/// Tidak pernah menulis ke instance di dalam prefab lain secara langsung —
/// semua melewati LoadPrefabContents pada prefab asset source.
/// </summary>
public static class MigrateTurretComponents
{
    private const string Menu = "Tools/Turret Refactor/Migrate Prefabs & Scenes";

    [MenuItem(Menu)]
    public static void Run()
    {
        int sources = MigratePrefabSources();
        AssetDatabase.Refresh();

        int prefabOverrides = RemapPrefabOverrides();
        int sceneOverrides = RemapLoadedScenes();

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log(
            $"[MigrateTurretComponents] source prefab diubah: {sources}, " +
            $"prefab override: {prefabOverrides}, scene override: {sceneOverrides}. " +
            "Simpan scene yang terbuka kalau ada yang berubah.");
    }

    private static int MigratePrefabSources()
    {
        int changed = 0;
        foreach (string guid in AssetDatabase.FindAssets("t:Prefab"))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            bool dirty = false;

            foreach (ManualTurretController turret in contents.GetComponentsInChildren<ManualTurretController>(true))
                dirty |= MigrateController(turret);

            if (dirty)
            {
                PrefabUtility.SaveAsPrefabAsset(contents, path);
                changed++;
            }
            PrefabUtility.UnloadPrefabContents(contents);
        }
        return changed;
    }

    private static bool MigrateController(ManualTurretController turret)
    {
        bool changed = false;

        bool newPlayer = turret.playerAimProvider == null;
        if (newPlayer)
        {
            turret.playerAimProvider = turret.gameObject.AddComponent<PlayerCrosshairAimProvider>();
            changed = true;
        }

        bool newAI = turret.aiAimProvider == null;
        if (newAI)
        {
            turret.aiAimProvider = turret.gameObject.AddComponent<AITurretAimProvider>();
            changed = true;
        }

        // Hanya salin saat provider baru dibuat, supaya tuning manual afterwards
        // tidak ditimpa kalau utility dijalankan ulang.
        if (newPlayer)
        {
            var p = turret.playerAimProvider;
            p.playerCamera = turret.playerCamera;
            p.aimMask = turret.aimMask;
            p.maxAimDistance = turret.maxAimDistance;
            p.freeLookKey = turret.freeLookKey;
            p.isActive = turret.controlMode == ManualTurretController.TurretControlMode.Player && turret.usePlayerInput;
            EditorUtility.SetDirty(p);
        }

        if (newAI)
        {
            var a = turret.aiAimProvider;
            a.aiTarget = turret.aiTarget;
            a.priority = MapPriority(turret.aiTargetPriority);
            a.activationDistance = turret.aiActivationDistance;
            a.refreshInterval = Mathf.Max(0.05f, turret.aiTargetRefreshInterval);
            a.isActive = turret.controlMode == ManualTurretController.TurretControlMode.AI;
            EditorUtility.SetDirty(a);
        }

        if (changed) EditorUtility.SetDirty(turret);
        return changed;
    }

    private static AITurretAimProvider.AimPriority MapPriority(ManualTurretController.AITargetPriority p)
    {
        switch (p)
        {
            case ManualTurretController.AITargetPriority.Module: return AITurretAimProvider.AimPriority.Module;
            case ManualTurretController.AITargetPriority.Wheel: return AITurretAimProvider.AimPriority.Wheel;
            default: return AITurretAimProvider.AimPriority.Dumb;
        }
    }

    private static int RemapPrefabOverrides()
    {
        int changed = 0;
        foreach (string guid in AssetDatabase.FindAssets("t:Prefab"))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            bool dirty = false;

            foreach (Transform tr in contents.GetComponentsInChildren<Transform>(true))
            {
                GameObject go = tr.gameObject;
                if (!PrefabUtility.IsPartOfPrefabInstance(go)) continue;
                if (PrefabUtility.GetNearestPrefabInstanceRoot(go) != go) continue;
                dirty |= RemapOverrides(go);
            }

            if (dirty)
            {
                PrefabUtility.SaveAsPrefabAsset(contents, path);
                changed++;
            }
            PrefabUtility.UnloadPrefabContents(contents);
        }
        return changed;
    }

    private static int RemapLoadedScenes()
    {
        int changed = 0;
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            Scene scene = SceneManager.GetSceneAt(i);
            if (!scene.isLoaded) continue;

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                {
                    GameObject go = tr.gameObject;
                    if (!PrefabUtility.IsPartOfPrefabInstance(go)) continue;
                    if (PrefabUtility.GetNearestPrefabInstanceRoot(go) != go) continue;

                    if (RemapOverrides(go))
                    {
                        EditorUtility.SetDirty(go);
                        changed++;
                    }
                }
            }
        }
        if (changed > 0) EditorSceneManager.MarkAllScenesDirty();
        return changed;
    }

    /// <summary>
    /// Tambahkan override baru pada provider untuk setiap override lama pada turret.
    /// Override lama sengaja dibiarkan (rollback aman); nilai provider yang dipakai runtime.
    /// </summary>
    private static bool RemapOverrides(GameObject instanceRoot)
    {
        PropertyModification[] mods = PrefabUtility.GetPropertyModifications(instanceRoot);
        if (mods == null || mods.Length == 0) return false;

        // controlMode adalah sumber keputusan final untuk isActive. Kalau ada override
        // controlMode, override usePlayerInput tidak boleh menimpanya.
        bool hasControlMode = false;
        for (int i = 0; i < mods.Length; i++)
        {
            if (mods[i].propertyPath == "controlMode" && mods[i].target is ManualTurretController)
            {
                hasControlMode = true;
                break;
            }
        }

        var list = new List<PropertyModification>(mods);
        bool changed = false;

        for (int i = 0; i < mods.Length; i++)
        {
            PropertyModification m = mods[i];
            var turret = m.target as ManualTurretController;
            if (turret == null) continue;

            // controlMode menyalakan provider yang sesuai. Value enum bisa terbaca
            // sebagai "1", "AI", atau nama lengkap — semua harus diterima.
            if (m.propertyPath == "controlMode")
            {
                bool ai = IsAIValue(m.value);
                if (turret.aiAimProvider != null)
                    list.Add(NewMod(turret.aiAimProvider, "isActive", ai ? "true" : "false", null));
                if (turret.playerAimProvider != null)
                    list.Add(NewMod(turret.playerAimProvider, "isActive", ai ? "false" : "true", null));
                changed = true;
                continue;
            }

            Component target = null;
            string path = m.propertyPath;
            string value = m.value;

            switch (m.propertyPath)
            {
                case "playerCamera":
                case "aimMask":
                case "maxAimDistance":
                case "freeLookKey":
                    target = turret.playerAimProvider;
                    break;

                case "usePlayerInput":
                    if (hasControlMode) continue;
                    target = turret.playerAimProvider;
                    path = "isActive";
                    value = IsTrueValue(m.value) ? "true" : "false";
                    break;

                case "aiTarget":
                    target = turret.aiAimProvider;
                    break;

                case "aiTargetPriority":
                    target = turret.aiAimProvider;
                    path = "priority";
                    break;

                case "aiActivationDistance":
                    target = turret.aiAimProvider;
                    path = "activationDistance";
                    break;

                case "aiTargetRefreshInterval":
                    target = turret.aiAimProvider;
                    path = "refreshInterval";
                    break;

                // aiReturnToNeutral tetap dipakai ManualTurretController (mekanik fold).
                default:
                    continue;
            }

            if (target == null) continue;

            list.Add(NewMod(target, path, value, m.objectReference));
            changed = true;
        }

        if (changed) PrefabUtility.SetPropertyModifications(instanceRoot, list.ToArray());
        return changed;
    }

    /// <summary>Enum controlMode bisa tersimpan sebagai "1" maupun "AI".</summary>
    private static bool IsAIValue(string value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        int number;
        if (int.TryParse(value, out number)) return number == 1;
        return value.ToLower().Contains("ai");
    }

    private static bool IsTrueValue(string value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        return value == "1" || value.ToLower() == "true";
    }

    private static PropertyModification NewMod(Component target, string path, string value, Object objectReference)
    {
        return new PropertyModification
        {
            target = target,
            propertyPath = path,
            value = value,
            objectReference = objectReference
        };
    }
}
#endif
