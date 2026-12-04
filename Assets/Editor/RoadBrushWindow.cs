using UnityEngine;
using UnityEditor;
using System.Collections.Generic;

public class RoadBrushWindow : EditorWindow
{
    private bool isActive = false;
    private float brushRadius = 4f;
    private float flattenStrength = 0.35f;
    private float depthOffset = 0.12f;
    private float paintStrength = 0.5f;
    private int roadLayerIndex = 1;

    // --- SISTEM UNDO/REDO UNTUK ALPHAMAP ---
    private class RoadBrushUndoHolder : ScriptableObject
    {
        public int step = 0;
    }

    private class StrokeData
    {
        public List<Terrain> terrains = new List<Terrain>();
        public List<float[,,]> beforeAlphas = new List<float[,,]>();
        public List<float[,,]> afterAlphas = new List<float[,,]>();
    }

    private static RoadBrushUndoHolder undoHolder;
    private static int appliedStep = 0;
    private static Dictionary<int, StrokeData> history = new Dictionary<int, StrokeData>();
    private StrokeData currentStroke = null;

    [MenuItem("Tools/Road Brush")]
    public static void ShowWindow()
    {
        GetWindow<RoadBrushWindow>("Road Brush (Multi-Terrain)");
    }

    private void OnEnable()
    {
        SceneView.duringSceneGui += OnSceneGUI;
        Undo.undoRedoPerformed += OnUndoRedo;

        if (undoHolder == null)
        {
            undoHolder = ScriptableObject.CreateInstance<RoadBrushUndoHolder>();
            undoHolder.hideFlags = HideFlags.HideAndDontSave;
            appliedStep = undoHolder.step;
        }
    }

    private void OnDisable()
    {
        SceneView.duringSceneGui -= OnSceneGUI;
        Undo.undoRedoPerformed -= OnUndoRedo;
    }

    private void OnGUI()
    {
        GUILayout.Space(8);
        isActive = GUILayout.Toggle(isActive, isActive ? "Brush: NYALA [Tekan TAB di Scene]" : "Brush: MATI [Tekan TAB di Scene]", "Button", GUILayout.Height(30));
        GUILayout.Space(10);

        roadLayerIndex = EditorGUILayout.IntField("Road Layer Index", roadLayerIndex);
        brushRadius = EditorGUILayout.Slider("Radius (m)", brushRadius, 1f, 25f);
        flattenStrength = EditorGUILayout.Slider("Flatten Strength", flattenStrength, 0.05f, 1f);
        depthOffset = EditorGUILayout.Slider("Turunin Tanah (m)", depthOffset, 0f, 1f);
        paintStrength = EditorGUILayout.Slider("Paint Strength", paintStrength, 0.05f, 1f);

        EditorGUILayout.HelpBox("Shortcut:\n• Tekan TAB di Scene View untuk On/Off Brush.\n• Ctrl+Z otomatis membatalkan tanah DAN tekstur jalan sekaligus.", MessageType.Info);

        GUILayout.Space(10);
        if (GUILayout.Button("Jahit Semua Robekan (Fix Seams)", GUILayout.Height(28)))
        {
            StitchAllActiveTerrains();
        }
    }

    private void OnSceneGUI(SceneView sv)
    {
        Event e = Event.current;

        // Toggle TAB
        if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Tab)
        {
            isActive = !isActive;
            sv.Repaint();
            Repaint();
            e.Use();
            return;
        }

        if (!isActive) return;

        if (e.type == EventType.Layout)
            HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));

        Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
        if (!Physics.Raycast(ray, out RaycastHit hit)) return;

        Terrain hitTerrain = hit.collider.GetComponent<Terrain>();
        if (hitTerrain == null) return;

        Handles.color = new Color(1f, 0.5f, 0f, 0.9f);
        Handles.DrawWireDisc(hit.point, hit.normal, brushRadius);

        if (e.type == EventType.MouseMove || e.type == EventType.MouseDrag)
            sv.Repaint();

        // MOUSE DOWN: Mulai stroke & rekam kondisi awal
        if (e.type == EventType.MouseDown && e.button == 0 && !e.alt)
        {
            currentStroke = new StrokeData();
            List<Terrain> affectedTerrains = GetAffectedTerrains(hit.point, brushRadius);

            foreach (var t in affectedTerrains)
            {
                Undo.RegisterCompleteObjectUndo(t.terrainData, "Road Brush Stroke");
                RecordInitialAlpha(t);
            }

            ApplyBrushMulti(affectedTerrains, hit.point);
            e.Use();
        }
        // MOUSE DRAG: Lanjutkan stroke
        else if (e.type == EventType.MouseDrag && e.button == 0 && !e.alt && currentStroke != null)
        {
            List<Terrain> affectedTerrains = GetAffectedTerrains(hit.point, brushRadius);

            foreach (var t in affectedTerrains)
            {
                if (!currentStroke.terrains.Contains(t))
                {
                    Undo.RegisterCompleteObjectUndo(t.terrainData, "Road Brush Stroke");
                    RecordInitialAlpha(t);
                }
            }

            ApplyBrushMulti(affectedTerrains, hit.point);
            e.Use();
        }
        // MOUSE UP: Stroke selesai, simpan state akhir ke sistem Undo
        else if (e.type == EventType.MouseUp && e.button == 0 && currentStroke != null)
        {
            for (int i = 0; i < currentStroke.terrains.Count; i++)
            {
                Terrain t = currentStroke.terrains[i];
                if (t != null && t.terrainData != null)
                {
                    int amRes = t.terrainData.alphamapResolution;
                    currentStroke.afterAlphas.Add(t.terrainData.GetAlphamaps(0, 0, amRes, amRes));
                }
            }

            Undo.RegisterCompleteObjectUndo(undoHolder, "Road Brush Stroke");
            undoHolder.step++;
            appliedStep = undoHolder.step;
            history[appliedStep] = currentStroke;
            currentStroke = null;

            // Batasi memory history maks 25 stroke
            if (history.Count > 25)
            {
                int minKey = int.MaxValue;
                foreach (var k in history.Keys) if (k < minKey) minKey = k;
                history.Remove(minKey);
            }
        }
    }

    private void RecordInitialAlpha(Terrain t)
    {
        if (currentStroke == null || currentStroke.terrains.Contains(t)) return;
        currentStroke.terrains.Add(t);
        int amRes = t.terrainData.alphamapResolution;
        currentStroke.beforeAlphas.Add(t.terrainData.GetAlphamaps(0, 0, amRes, amRes));
    }

    private void OnUndoRedo()
    {
        if (undoHolder == null) return;

        // UNDO (Ctrl+Z)
        if (undoHolder.step < appliedStep)
        {
            while (appliedStep > undoHolder.step)
            {
                if (history.TryGetValue(appliedStep, out StrokeData stroke))
                {
                    for (int i = 0; i < stroke.terrains.Count; i++)
                    {
                        Terrain t = stroke.terrains[i];
                        if (t != null && t.terrainData != null && i < stroke.beforeAlphas.Count)
                        {
                            t.terrainData.SetAlphamaps(0, 0, stroke.beforeAlphas[i]);
                        }
                    }
                }
                appliedStep--;
            }
            SceneView.RepaintAll();
        }
        // REDO (Ctrl+Y)
        else if (undoHolder.step > appliedStep)
        {
            while (appliedStep < undoHolder.step)
            {
                appliedStep++;
                if (history.TryGetValue(appliedStep, out StrokeData stroke))
                {
                    for (int i = 0; i < stroke.terrains.Count; i++)
                    {
                        Terrain t = stroke.terrains[i];
                        if (t != null && t.terrainData != null && i < stroke.afterAlphas.Count)
                        {
                            t.terrainData.SetAlphamaps(0, 0, stroke.afterAlphas[i]);
                        }
                    }
                }
            }
            SceneView.RepaintAll();
        }
    }

    private List<Terrain> GetAffectedTerrains(Vector3 worldPos, float radius)
    {
        List<Terrain> list = new List<Terrain>();
        Bounds brushBounds = new Bounds(new Vector3(worldPos.x, 0f, worldPos.z), new Vector3(radius * 2f, 10000f, radius * 2f));

        foreach (Terrain t in Terrain.activeTerrains)
        {
            if (t == null || t.terrainData == null) continue;
            Vector3 tPos = t.transform.position;
            Vector3 tSize = t.terrainData.size;
            Bounds tBounds = new Bounds(tPos + tSize * 0.5f, tSize);
            tBounds.Expand(0.2f);

            if (brushBounds.Intersects(tBounds))
                list.Add(t);
        }
        return list;
    }

    private void ApplyBrushMulti(List<Terrain> terrains, Vector3 worldPos)
    {
        if (terrains.Count == 0) return;

        // 1. Target World Y
        float rimSumY = 0f;
        int rimCount = 0;
        int numSamples = 16;
        for (int i = 0; i < numSamples; i++)
        {
            float angle = i * Mathf.PI * 2f / numSamples;
            float rx = worldPos.x + Mathf.Cos(angle) * (brushRadius * 0.85f);
            float rz = worldPos.z + Mathf.Sin(angle) * (brushRadius * 0.85f);

            foreach (var t in terrains)
            {
                Vector3 tp = t.transform.position;
                Vector3 ts = t.terrainData.size;
                if (rx >= tp.x && rx <= tp.x + ts.x && rz >= tp.z && rz <= tp.z + ts.z)
                {
                    rimSumY += t.SampleHeight(new Vector3(rx, 0, rz)) + tp.y;
                    rimCount++;
                    break;
                }
            }
        }
        float targetWorldY = (rimCount > 0 ? (rimSumY / rimCount) : worldPos.y) - depthOffset;

        // 2. Modifikasi Ketinggian & Cat
        foreach (Terrain t in terrains)
        {
            TerrainData data = t.terrainData;
            Vector3 tPos = t.transform.position;
            Vector3 tSize = data.size;

            float minX = worldPos.x - brushRadius;
            float maxX = worldPos.x + brushRadius;
            float minZ = worldPos.z - brushRadius;
            float maxZ = worldPos.z + brushRadius;

            // Heightmap
            int hmRes = data.heightmapResolution;
            int sx = Mathf.Clamp(Mathf.FloorToInt(((minX - tPos.x) / tSize.x) * (hmRes - 1)), 0, hmRes - 1);
            int sz = Mathf.Clamp(Mathf.FloorToInt(((minZ - tPos.z) / tSize.z) * (hmRes - 1)), 0, hmRes - 1);
            int ex = Mathf.Clamp(Mathf.CeilToInt(((maxX - tPos.x) / tSize.x) * (hmRes - 1)), 0, hmRes - 1);
            int ez = Mathf.Clamp(Mathf.CeilToInt(((maxZ - tPos.z) / tSize.z) * (hmRes - 1)), 0, hmRes - 1);
            int w = ex - sx + 1;
            int h = ez - sz + 1;

            if (w > 0 && h > 0)
            {
                float[,] heights = data.GetHeights(sx, sz, w, h);
                for (int z = 0; z < h; z++)
                {
                    float wz = tPos.z + ((sz + z) / (float)(hmRes - 1)) * tSize.z;
                    float dz = wz - worldPos.z;

                    for (int x = 0; x < w; x++)
                    {
                        float wx = tPos.x + ((sx + x) / (float)(hmRes - 1)) * tSize.x;
                        float dx = wx - worldPos.x;
                        float distSq = dx * dx + dz * dz;
                        if (distSq >= brushRadius * brushRadius) continue;

                        float dist = Mathf.Sqrt(distSq) / brushRadius;
                        float falloff = Mathf.SmoothStep(0f, 1f, 1f - dist);

                        float currentWorldY = tPos.y + heights[z, x] * tSize.y;
                        float newWorldY = Mathf.Lerp(currentWorldY, targetWorldY, falloff * flattenStrength);
                        heights[z, x] = Mathf.Clamp01((newWorldY - tPos.y) / tSize.y);
                    }
                }
                data.SetHeights(sx, sz, heights);
            }

            // Alphamap
            int numLayers = data.alphamapLayers;
            if (roadLayerIndex >= 0 && roadLayerIndex < numLayers)
            {
                int amRes = data.alphamapResolution;
                int asx = Mathf.Clamp(Mathf.FloorToInt(((minX - tPos.x) / tSize.x) * (amRes - 1)), 0, amRes - 1);
                int asz = Mathf.Clamp(Mathf.FloorToInt(((minZ - tPos.z) / tSize.z) * (amRes - 1)), 0, amRes - 1);
                int aex = Mathf.Clamp(Mathf.CeilToInt(((maxX - tPos.x) / tSize.x) * (amRes - 1)), 0, amRes - 1);
                int aez = Mathf.Clamp(Mathf.CeilToInt(((maxZ - tPos.z) / tSize.z) * (amRes - 1)), 0, amRes - 1);
                int aw = aex - asx + 1;
                int ah = aez - asz + 1;

                if (aw > 0 && ah > 0)
                {
                    float[,,] alphas = data.GetAlphamaps(asx, asz, aw, ah);
                    for (int z = 0; z < ah; z++)
                    {
                        float wz = tPos.z + ((asz + z) / (float)(amRes - 1)) * tSize.z;
                        float dz = wz - worldPos.z;

                        for (int x = 0; x < aw; x++)
                        {
                            float wx = tPos.x + ((asx + x) / (float)(amRes - 1)) * tSize.x;
                            float dx = wx - worldPos.x;
                            float distSq = dx * dx + dz * dz;
                            if (distSq >= brushRadius * brushRadius) continue;

                            float dist = Mathf.Sqrt(distSq) / brushRadius;
                            float falloff = Mathf.SmoothStep(0f, 1f, 1f - dist);

                            float oldRoad = alphas[z, x, roadLayerIndex];
                            float newRoad = Mathf.Lerp(oldRoad, 1f, falloff * paintStrength);
                            float remainOld = 1f - oldRoad;
                            float remainNew = 1f - newRoad;

                            for (int l = 0; l < numLayers; l++)
                            {
                                if (l == roadLayerIndex) alphas[z, x, l] = newRoad;
                                else alphas[z, x, l] = remainOld > 0.0001f ? alphas[z, x, l] * (remainNew / remainOld) : 0f;
                            }
                        }
                    }
                    data.SetAlphamaps(asx, asz, alphas);
                }
            }
        }

        // 3. Jahit Perbatasan
        for (int i = 0; i < terrains.Count; i++)
        {
            for (int j = i + 1; j < terrains.Count; j++)
            {
                StitchPair(terrains[i], terrains[j]);
            }
        }
    }

    private static void StitchPair(Terrain t1, Terrain t2)
    {
        TerrainData d1 = t1.terrainData;
        TerrainData d2 = t2.terrainData;
        Vector3 p1 = t1.transform.position;
        Vector3 p2 = t2.transform.position;

        if (Mathf.Abs((p1.x + d1.size.x) - p2.x) < 0.15f && Mathf.Abs(p1.z - p2.z) < 0.15f)
        {
            int hmRes = d1.heightmapResolution;
            if (hmRes == d2.heightmapResolution)
            {
                float[,] edge1 = d1.GetHeights(hmRes - 1, 0, 1, hmRes);
                float[,] edge2 = d2.GetHeights(0, 0, 1, hmRes);
                for (int z = 0; z < hmRes; z++)
                {
                    float avg = (edge1[z, 0] + edge2[z, 0]) * 0.5f;
                    edge1[z, 0] = avg;
                    edge2[z, 0] = avg;
                }
                d1.SetHeights(hmRes - 1, 0, edge1);
                d2.SetHeights(0, 0, edge2);
            }

            int amRes = d1.alphamapResolution;
            if (amRes == d2.alphamapResolution && d1.alphamapLayers == d2.alphamapLayers)
            {
                float[,,] a1 = d1.GetAlphamaps(amRes - 1, 0, 1, amRes);
                float[,,] a2 = d2.GetAlphamaps(0, 0, 1, amRes);
                int layers = d1.alphamapLayers;
                for (int z = 0; z < amRes; z++)
                {
                    for (int l = 0; l < layers; l++)
                    {
                        float avg = (a1[z, 0, l] + a2[z, 0, l]) * 0.5f;
                        a1[z, 0, l] = avg;
                        a2[z, 0, l] = avg;
                    }
                }
                d1.SetAlphamaps(amRes - 1, 0, a1);
                d2.SetAlphamaps(0, 0, a2);
            }
        }

        if (Mathf.Abs((p1.z + d1.size.z) - p2.z) < 0.15f && Mathf.Abs(p1.x - p2.x) < 0.15f)
        {
            int hmRes = d1.heightmapResolution;
            if (hmRes == d2.heightmapResolution)
            {
                float[,] edge1 = d1.GetHeights(0, hmRes - 1, hmRes, 1);
                float[,] edge2 = d2.GetHeights(0, 0, hmRes, 1);
                for (int x = 0; x < hmRes; x++)
                {
                    float avg = (edge1[0, x] + edge2[0, x]) * 0.5f;
                    edge1[0, x] = avg;
                    edge2[0, x] = avg;
                }
                d1.SetHeights(0, hmRes - 1, edge1);
                d2.SetHeights(0, 0, edge2);
            }

            int amRes = d1.alphamapResolution;
            if (amRes == d2.alphamapResolution && d1.alphamapLayers == d2.alphamapLayers)
            {
                float[,,] a1 = d1.GetAlphamaps(0, amRes - 1, amRes, 1);
                float[,,] a2 = d2.GetAlphamaps(0, 0, amRes, 1);
                int layers = d1.alphamapLayers;
                for (int x = 0; x < amRes; x++)
                {
                    for (int l = 0; l < layers; l++)
                    {
                        float avg = (a1[0, x, l] + a2[0, x, l]) * 0.5f;
                        a1[0, x, l] = avg;
                        a2[0, x, l] = avg;
                    }
                }
                d1.SetAlphamaps(0, amRes - 1, a1);
                d2.SetAlphamaps(0, 0, a2);
            }
        }
    }

    private static void StitchAllActiveTerrains()
    {
        Terrain[] terrains = Terrain.activeTerrains;
        for (int i = 0; i < terrains.Length; i++)
        {
            for (int j = i + 1; j < terrains.Length; j++)
            {
                StitchPair(terrains[i], terrains[j]);
            }
        }
        Debug.Log($"[RoadBrush] Berhasil menjahit perbatasan di {terrains.Length} Terrain aktif!");
    }
}
