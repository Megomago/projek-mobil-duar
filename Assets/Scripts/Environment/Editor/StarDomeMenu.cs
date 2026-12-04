using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class StarDomeMenu
{
    const string ShaderPath = "Assets/Scripts/Environment/StarDome.shader";

    [MenuItem("GameObject/NNTI/Star Dome", false, 21)]
    static void CreateStarDome(MenuCommand command)
    {
        StarDome existing = Object.FindObjectOfType<StarDome>();

        if (existing != null)
        {
            Selection.activeGameObject = existing.gameObject;
            EditorGUIUtility.PingObject(existing.gameObject);
            return;
        }

        GameObject go = new GameObject("Star Dome");
        GameObjectUtility.SetParentAndAlign(go, command.context as GameObject);
        Undo.RegisterCreatedObjectUndo(go, "Create Star Dome");

        go.AddComponent<MeshFilter>();

        MeshRenderer renderer = go.AddComponent<MeshRenderer>();
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;

        StarDome dome = go.AddComponent<StarDome>();
        dome.starShader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        dome.timeOfDayController = Object.FindObjectOfType<TimeOfDayController>();
        dome.sunLight = CloudDomeMenu.FindSunLight();

        Selection.activeGameObject = go;
        EditorSceneManager.MarkSceneDirty(go.scene);
    }
}
