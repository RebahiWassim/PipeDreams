using System.Collections.Generic;
using System.IO;
using Unity.AI.Navigation;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.Video;

/// <summary>
/// Builds Assets/Game/Scenes/MainScene.unity from backrooms_level2_cutscene_edition.glb
/// and SawRunner.glb using the SAW_RUNNER_ANIMATION.md pipeline, binding the GLB's
/// 11 CollectibleBook_01..11 objects, EntryDoor_Start, ExitDoor_End, fixture lighting,
/// cutscene-matched concrete/pipe colors, hiding cabinets, and intro cutscene VideoClip.
/// </summary>
public static class BackroomsGameBuilder
{
    const string MapGlbPath = "Assets/Game/Models/backrooms_level2_cutscene_edition.glb";
    const string SawRunnerGlbPath = "Assets/Game/Models/SawRunner.glb";
    const string IntroCutscenePath = "Assets/Game/Video/intro_cutscene.mp4";
    const string ScenePath = "Assets/Game/Scenes/MainScene.unity";
    const string NavMeshAssetPath = "Assets/Game/Scenes/NavMesh_Level2.asset";
    const string MinimapSchemaPath = "Assets/Game/UI/MinimapSchema.png";
    const string ControllerPath = "Assets/Game/Animations/SawRunner.controller";
    const string WalkInPlacePath = "Assets/Game/Animations/SawRunnerWalkInPlace.anim";
    const string MaterialFolder = "Assets/Game/Materials";
    const float SawRunnerClipSpeed = 5.06f;

    [MenuItem("Backrooms/Build Game Scene")]
    public static void Build()
    {
        EnsureFolder("Assets/Game/Scenes");
        EnsureFolder("Assets/Game/Animations");
        EnsureFolder(MaterialFolder);

        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        // Match the cutscene video's grungy olive-concrete atmosphere
        RenderSettings.skybox = null;
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.ExponentialSquared;
        RenderSettings.fogDensity = 0.056f;
        RenderSettings.fogColor = new Color(0.034f, 0.038f, 0.025f);
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.055f, 0.060f, 0.038f);

        GameObject world = new GameObject("BACKROOMS LEVEL 2");

        // 1. Import level GLB and normalize placement
        GameObject mapRoot = ImportMapShell(world, out GameObject mapModel);
        if (mapRoot == null || mapModel == null)
            throw new System.InvalidOperationException("Failed to import level GLB at " + MapGlbPath);

        // 1b. The GLB's translucent SteamPlumes mesh renders as fake light shafts around the lamps.
        RemoveSteamPlumes(mapModel);

        // 2. Repair GLB material brightness/metallic/emission so concrete walls and pipes match the cutscene video
        RepairCutsceneMaterials(mapModel);

        // 3. Extract the GLB's 11 CollectibleBook_01..11, ExitDoor_End, and EntryDoor_Start BEFORE baking colliders/NavMesh
        BookPickup[] books = ExtractGlbBooks(world, mapModel);
        ExitDoor exitDoor = ExtractGlbExitDoor(world, mapModel, out Vector3 exitWorldPos);
        Vector3 entryDoorPos = GetNodeBoundsCenter(mapModel, "EntryDoor_Start");

        // 4. Add MeshColliders to static map geometry and bake NavMesh
        AddMeshColliders(mapModel);
        BakeNavMesh(mapRoot);

        Bounds mapBounds = ComputeBounds(mapRoot);
        Debug.Log($"[BackroomsBuilder] Map bounds center={mapBounds.center} size={mapBounds.size} min={mapBounds.min} max={mapBounds.max}");

        // 4b. Bake the NavMesh footprint into a top-down schema texture for the in-game minimap
        Texture2D minimapSchema = BakeMinimapSchema(mapBounds);

        // 5. Gather connected walkable points from the baked NavMesh
        List<Vector3> walkable = SampleWalkablePoints(mapBounds);
        if (walkable.Count < 14)
            throw new System.InvalidOperationException($"Insufficient connected NavMesh points ({walkable.Count}) in {MapGlbPath}.");

        // 6. Place real Unity PointLights at the GLB's FluorescentLights_Lit and EmergencyLights_Red fixtures
        AddFixtureLighting(world, mapModel, walkable);

        // 7. Determine Player spawn near EntryDoor_Start and SawRunner spawn far across the map
        Vector3 playerPos = FindNearestWalkable(walkable, entryDoorPos, walkable[0]);
        float playerYaw = FindOpenLookYaw(playerPos);
        Vector3 sawRunnerPos = FindFarthestPoint(walkable, new List<Vector3> { playerPos });

        // Keep cabinets well clear of player spawn, exit door, and books
        List<Vector3> avoid = new List<Vector3> { playerPos, exitWorldPos, sawRunnerPos };
        for (int i = 0; i < books.Length; i++)
        {
            if (books[i] != null) avoid.Add(books[i].transform.position);
        }

        List<Vector3> cabinetPositions = new List<Vector3>(6);
        for (int i = 0; i < 6; i++)
        {
            Vector3 p = FindBestCabinetPoint(walkable, avoid);
            if (p != Vector3.zero)
            {
                cabinetPositions.Add(p);
                avoid.Add(p);
            }
        }

        // 8. Build Spawns, Player, Saw Runner, Interactive Cabinets, and Menu Camera
        Material cabinetMat = GetMaterial("CabinetMetal", new Color(0.22f, 0.25f, 0.22f), 0.35f, false);
        Material cabinetDoorMat = GetMaterial("CabinetDoor", new Color(0.28f, 0.31f, 0.28f), 0.38f, false);

        Transform playerSpawn = CreateMarker(world.transform, "PLAYER SPAWN", playerPos + Vector3.up * 0.05f, playerYaw);
        Transform sawSpawn = CreateMarker(world.transform, "SAW RUNNER SPAWN", sawRunnerPos, YawTo(sawRunnerPos, playerPos));

        PlayerController player = CreatePlayer(world, playerSpawn.position, playerYaw);
        SawRunnerAI sawRunner = CreateSawRunner(world, sawSpawn.position, sawSpawn.eulerAngles.y, mapBounds, player);

        List<CabinetController> cabinets = new List<CabinetController>();
        for (int i = 0; i < cabinetPositions.Count; i++)
        {
            float cabYaw = FindOpenLookYaw(cabinetPositions[i]);
            cabinets.Add(CreateCabinet(world, i, cabinetPositions[i], cabYaw, cabinetMat, cabinetDoorMat));
        }

        Camera menuCam = CreateMenuBackdropAndCamera(world, walkable, playerPos, playerYaw, out Transform menuMonsterSpot);

        // 9. GameManager wiring (including intro cutscene video)
        GameObject gmGo = new GameObject("GAME MANAGER");
        gmGo.transform.SetParent(world.transform, false);
        GameManager gm = gmGo.AddComponent<GameManager>();
        gm.player = player;
        gm.sawRunner = sawRunner;
        gm.menuCamera = menuCam;
        gm.playerSpawn = playerSpawn;
        gm.sawRunnerSpawn = sawSpawn;
        gm.menuMonsterSpot = menuMonsterSpot;
        gm.exitDoor = exitDoor;
        gm.books = books;
        gm.cabinets = cabinets.ToArray();
        gm.introCutscene = AssetDatabase.LoadAssetAtPath<VideoClip>(IntroCutscenePath);
        gm.mapBounds = mapBounds;
        gm.minimapSchema = minimapSchema;

        // 10. Save Scene and Build Settings
        PlayerSettings.productName = "Level 2: Pipe Dreams";
        PlayerSettings.companyName = "S9 Conception Jeux Video";

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.SaveAssets();
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };

        VerifyBuild(gm, playerSpawn.position);
        Debug.Log("[BackroomsBuilder] Scene built and verified at " + ScenePath);
    }

    public static void BuildBatch()
    {
        try
        {
            AssetDatabase.ImportAsset(MapGlbPath, ImportAssetOptions.ForceUpdate);
            Build();
        }
        catch (System.Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
            return;
        }
        EditorApplication.Exit(0);
    }

    [MenuItem("Backrooms/Build Windows Player")]
    public static void BuildWindowsPlayer()
    {
        string outputDir = "builds";
        Directory.CreateDirectory(outputDir);
        string exePath = Path.Combine(outputDir, "Level 2 Pipe Dreams.exe");

        BuildPlayerOptions opts = new BuildPlayerOptions
        {
            scenes = new[] { ScenePath },
            locationPathName = exePath,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None
        };

        BuildReport report = BuildPipeline.BuildPlayer(opts);
        if (report.summary.result != BuildResult.Succeeded)
            throw new System.InvalidOperationException($"Windows player build failed: {report.summary.result} (errors={report.summary.totalErrors})");

        Debug.Log($"[BackroomsBuilder] Windows player built cleanly at {exePath} ({report.summary.totalSize} bytes)");
    }

    public static void BuildWindowsPlayerBatch()
    {
        try
        {
            AssetDatabase.ImportAsset(MapGlbPath, ImportAssetOptions.ForceUpdate);
            Build();
            BuildWindowsPlayer();
        }
        catch (System.Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
            return;
        }
        EditorApplication.Exit(0);
    }

    static GameObject ImportMapShell(GameObject world, out GameObject instance)
    {
        instance = null;
        GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(MapGlbPath);
        if (asset == null) return null;

        GameObject root = new GameObject("LEVEL 2 MAP");
        root.transform.SetParent(world.transform, false);

        instance = PrefabUtility.InstantiatePrefab(asset, world.scene) as GameObject;
        if (instance == null) return null;

        if (PrefabUtility.IsPartOfPrefabInstance(instance))
            PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);

        instance.name = "BackroomsLevel2Model";
        instance.transform.SetParent(root.transform, false);
        instance.transform.localPosition = Vector3.zero;

        Bounds raw = ComputeBounds(instance);
        if (raw.size.y > 0.01f)
        {
            if (raw.size.y > 40f)
                instance.transform.localScale *= 0.01f;
            else if (raw.size.y < 1.2f)
                instance.transform.localScale *= 10f;

            Bounds adjusted = ComputeBounds(instance);
            instance.transform.position -= new Vector3(adjusted.center.x, adjusted.min.y, adjusted.center.z);
        }

        Renderer[] renderers = instance.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            renderers[i].shadowCastingMode = ShadowCastingMode.On;
            renderers[i].receiveShadows = true;
        }

        return root;
    }

    static void RepairCutsceneMaterials(GameObject mapModel)
    {
        Renderer[] renderers = mapModel.GetComponentsInChildren<Renderer>(true);
        Dictionary<Material, Material> cache = new Dictionary<Material, Material>();

        for (int r = 0; r < renderers.Length; r++)
        {
            Material[] mats = renderers[r].sharedMaterials;
            bool changed = false;

            for (int m = 0; m < mats.Length; m++)
            {
                Material src = mats[m];
                if (src == null) continue;
                if (!cache.TryGetValue(src, out Material copy))
                {
                    copy = CreateCutsceneAdjustedMaterial(src);
                    cache[src] = copy;
                }
                if (copy != null && copy != src)
                {
                    mats[m] = copy;
                    changed = true;
                }
            }

            if (changed) renderers[r].sharedMaterials = mats;
        }
    }

    static Material CreateCutsceneAdjustedMaterial(Material src)
    {
        string safe = SafeAssetName(src.name);
        string path = $"{MaterialFolder}/Level2_{safe}.mat";
        AssetDatabase.DeleteAsset(path);

        Material mat = new Material(src);
        mat.name = src.name + "_Cutscene";
        string lower = src.name.ToLowerInvariant();

        // High metallic without reflection probes turns indoor steel/iron black
        if (mat.HasProperty("metallicFactor"))
            mat.SetFloat("metallicFactor", Mathf.Min(mat.GetFloat("metallicFactor"), 0.25f));
        if (mat.HasProperty("_Metallic"))
            mat.SetFloat("_Metallic", Mathf.Min(mat.GetFloat("_Metallic"), 0.25f));

        // Ensure roughness isn't mirror-slick on walls/pipes
        if (lower.Contains("concrete") || lower.Contains("pipe") || lower.Contains("iron") || lower.Contains("crate") || lower.Contains("cabinet"))
        {
            if (mat.HasProperty("roughnessFactor"))
                mat.SetFloat("roughnessFactor", Mathf.Max(mat.GetFloat("roughnessFactor"), 0.65f));
        }

        Texture baseTex = null;
        if (mat.HasProperty("baseColorTexture")) baseTex = mat.GetTexture("baseColorTexture");
        if (baseTex == null && mat.HasProperty("_BaseMap")) baseTex = mat.GetTexture("_BaseMap");
        if (baseTex == null && mat.HasProperty("_MainTex")) baseTex = mat.GetTexture("_MainTex");

        bool isLightGlow = lower.Contains("fluorescentlight_lit") || lower.Contains("emergencyredglow") ||
                           lower.Contains("entrybeacon") || lower.Contains("exitbeacon") || lower.Contains("goldglow");

        if (isLightGlow)
        {
            Color em = Color.white;
            if (mat.HasProperty("emissiveFactor")) em = mat.GetColor("emissiveFactor");
            else if (mat.HasProperty("_EmissionColor")) em = mat.GetColor("_EmissionColor");
            else if (mat.HasProperty("baseColorFactor")) em = mat.GetColor("baseColorFactor");

            Color boosted = em * 2.6f;
            boosted.a = 1f;
            if (mat.HasProperty("emissiveFactor")) mat.SetColor("emissiveFactor", boosted);
            if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", boosted);
            mat.EnableKeyword("_EMISSIVE");
            mat.EnableKeyword("_EMISSION");
        }
        else if (!lower.Contains("puddle") && !lower.Contains("steam"))
        {
            // Restore exact GLB linear-authored base colors on untextured materials (glTFast converts to gamma in Gamma projects)
            Color baseCol = Color.white;
            if (mat.HasProperty("baseColorFactor")) baseCol = mat.GetColor("baseColorFactor");
            else if (mat.HasProperty("_BaseColor")) baseCol = mat.GetColor("_BaseColor");

            if (baseTex == null)
            {
                baseCol = baseCol.linear;
                if (lower.Contains("darkindustrialsteel"))
                    baseCol = new Color(0.08f, 0.09f, 0.09f, 1f);
                else if (lower.Contains("rustedfilingcabinet"))
                    baseCol = new Color(0.14f, 0.16f, 0.14f, 1f);
                else if (lower.Contains("redvalve"))
                    baseCol = new Color(0.38f, 0.05f, 0.04f, 1f);
                else if (lower.Contains("bookleather"))
                    baseCol = new Color(0.32f, 0.06f, 0.05f, 1f);
                baseCol.a = 1f;
                if (mat.HasProperty("baseColorFactor")) mat.SetColor("baseColorFactor", baseCol);
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", baseCol);
            }
            else if (lower.Contains("rustediron") || lower.Contains("corroded"))
            {
                Color pipeTint = new Color(0.46f, 0.40f, 0.34f, 1f);
                if (mat.HasProperty("baseColorFactor")) mat.SetColor("baseColorFactor", pipeTint);
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", pipeTint);
                baseCol = pipeTint;
            }
            else if (lower.Contains("insulated") || lower.Contains("banded"))
            {
                Color insulTint = new Color(0.68f, 0.65f, 0.56f, 1f);
                if (mat.HasProperty("baseColorFactor")) mat.SetColor("baseColorFactor", insulTint);
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", insulTint);
                baseCol = insulTint;
            }
            else if (lower.Contains("concrete") || lower.Contains("floor"))
            {
                Color concreteTint = new Color(0.56f, 0.57f, 0.45f, 1f);
                if (mat.HasProperty("baseColorFactor")) mat.SetColor("baseColorFactor", concreteTint);
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", concreteTint);
                baseCol = concreteTint;
            }
            else if (lower.Contains("wood") || lower.Contains("crate"))
            {
                Color woodTint = new Color(0.68f, 0.62f, 0.54f, 1f);
                if (mat.HasProperty("baseColorFactor")) mat.SetColor("baseColorFactor", woodTint);
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", woodTint);
                baseCol = woodTint;
            }

            // Subtle self-lit bounce matching the cutscene video's moody olive-concrete readability
            float selfLit = lower.Contains("concrete") ? 0.035f : (baseTex != null ? 0.030f : 0.015f);
            Color em = baseCol * selfLit;
            em.a = 1f;

            if (baseTex != null)
            {
                if (mat.HasProperty("emissiveTexture")) mat.SetTexture("emissiveTexture", baseTex);
                if (mat.HasProperty("_EmissionMap")) mat.SetTexture("_EmissionMap", baseTex);
                em = new Color(baseCol.r * selfLit, baseCol.g * selfLit, baseCol.b * selfLit, 1f);
            }

            if (mat.HasProperty("emissiveFactor")) mat.SetColor("emissiveFactor", em);
            if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", em);
            mat.EnableKeyword("_EMISSIVE");
            mat.EnableKeyword("_EMISSION");
        }

        AssetDatabase.CreateAsset(mat, path);
        return AssetDatabase.LoadAssetAtPath<Material>(path);
    }

    static BookPickup[] ExtractGlbBooks(GameObject world, GameObject mapModel)
    {
        BookPickup[] result = new BookPickup[11];

        for (int i = 0; i < 11; i++)
        {
            string prefix = $"CollectibleBook_{i + 1:D2}_";
            Transform cover = FindChildByName(mapModel.transform, prefix + "Cover");
            Transform pages = FindChildByName(mapModel.transform, prefix + "Pages");
            Transform trim = FindChildByName(mapModel.transform, prefix + "GlowTrim");

            if (cover == null)
                throw new System.InvalidOperationException($"Missing GLB book mesh {prefix}Cover in {MapGlbPath}.");

            Bounds b = ComputeBounds(cover.gameObject);
            if (pages != null) b.Encapsulate(ComputeBounds(pages.gameObject));
            if (trim != null) b.Encapsulate(ComputeBounds(trim.gameObject));

            GameObject bookRoot = new GameObject($"BOOK {i + 1:D2}");
            bookRoot.transform.SetParent(world.transform, false);
            bookRoot.transform.position = b.center;

            GameObject visual = new GameObject("Visual");
            visual.transform.SetParent(bookRoot.transform, false);
            visual.transform.position = b.center;

            cover.SetParent(visual.transform, true);
            if (pages != null) pages.SetParent(visual.transform, true);
            if (trim != null) trim.SetParent(visual.transform, true);

            GameObject glow = new GameObject("BookGlow");
            glow.transform.SetParent(visual.transform, false);
            glow.transform.localPosition = new Vector3(0f, 0.22f, 0f);
            Light l = glow.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = new Color(1.0f, 0.78f, 0.35f);
            l.intensity = 0.16f;
            l.range = 1.4f;
            l.shadows = LightShadows.None;

            BoxCollider col = bookRoot.AddComponent<BoxCollider>();
            col.center = new Vector3(0f, 0.14f, 0f);
            col.size = new Vector3(0.75f, 0.70f, 0.75f);

            BookPickup pickup = bookRoot.AddComponent<BookPickup>();
            pickup.bookIndex = i;
            pickup.visualRoot = visual.transform;
            pickup.pickupCollider = col;
            result[i] = pickup;
        }

        return result;
    }

    static ExitDoor ExtractGlbExitDoor(GameObject world, GameObject mapModel, out Vector3 exitWorldPos)
    {
        Transform doorT = FindChildByName(mapModel.transform, "ExitDoor_End");
        Transform lightT = FindChildByName(mapModel.transform, "ExitLight_Green");

        if (doorT == null)
            throw new System.InvalidOperationException($"Missing ExitDoor_End in {MapGlbPath}.");

        Bounds b = ComputeBounds(doorT.gameObject);
        exitWorldPos = new Vector3(b.center.x, b.min.y, b.center.z);

        GameObject root = new GameObject("EXIT DOOR");
        root.transform.SetParent(world.transform, false);
        root.transform.position = exitWorldPos;

        GameObject hinge = new GameObject("DoorHinge");
        hinge.transform.SetParent(root.transform, false);
        Vector3 hingeOffset = b.size.x >= b.size.z
            ? new Vector3(-b.extents.x, 0f, 0f)
            : new Vector3(0f, 0f, -b.extents.z);
        hinge.transform.position = exitWorldPos + hingeOffset;

        doorT.SetParent(hinge.transform, true);
        if (doorT.GetComponent<Collider>() == null)
        {
            BoxCollider col = doorT.gameObject.AddComponent<BoxCollider>();
            // Local bounds match MeshFilter bounds automatically when BoxCollider is added to MeshFilter GO
        }

        Light statusLight = null;
        Renderer statusRen = null;
        if (lightT != null)
        {
            statusRen = lightT.GetComponent<Renderer>();
            Bounds lb = ComputeBounds(lightT.gameObject);
            GameObject lg = new GameObject("ExitStatusLight");
            lg.transform.SetParent(root.transform, false);
            lg.transform.position = lb.center + (lb.center.x > 0 ? Vector3.left * 0.4f : Vector3.right * 0.4f);
            statusLight = lg.AddComponent<Light>();
            statusLight.type = LightType.Point;
            statusLight.color = new Color(0.95f, 0.16f, 0.14f);
            statusLight.intensity = 3.2f;
            statusLight.range = 9f;
            statusLight.shadows = LightShadows.None;
        }

        ExitDoor exitDoor = root.AddComponent<ExitDoor>();
        exitDoor.hinge = hinge.transform;
        exitDoor.statusLight = statusLight;
        exitDoor.statusIndicatorRenderer = statusRen;
        exitDoor.openAngle = 95f;
        return exitDoor;
    }

    static Vector3 GetNodeBoundsCenter(GameObject mapModel, string nodeName)
    {
        Transform t = FindChildByName(mapModel.transform, nodeName);
        if (t == null) return Vector3.zero;
        Bounds b = ComputeBounds(t.gameObject);
        return new Vector3(b.center.x, b.min.y, b.center.z);
    }

    static void RemoveSteamPlumes(GameObject mapModel)
    {
        Transform plumes = FindChildByName(mapModel.transform, "SteamPlumes");
        if (plumes != null)
            UnityEngine.Object.DestroyImmediate(plumes.gameObject);
    }

    static void AddMeshColliders(GameObject root)
    {
        MeshFilter[] filters = root.GetComponentsInChildren<MeshFilter>(true);
        for (int i = 0; i < filters.Length; i++)
        {
            if (filters[i].sharedMesh == null || filters[i].GetComponent<Collider>() != null) continue;
            if (filters[i].name.Contains("SteamPlume")) continue;
            MeshCollider col = filters[i].gameObject.AddComponent<MeshCollider>();
            col.sharedMesh = filters[i].sharedMesh;
            col.convex = false;
        }
    }

    static void BakeNavMesh(GameObject mapRoot)
    {
        NavMeshSurface surface = mapRoot.AddComponent<NavMeshSurface>();
        surface.collectObjects = CollectObjects.Children;
        surface.useGeometry = NavMeshCollectGeometry.RenderMeshes;
        surface.agentTypeID = 0;
        surface.BuildNavMesh();

        if (surface.navMeshData != null)
        {
            AssetDatabase.DeleteAsset(NavMeshAssetPath);
            AssetDatabase.CreateAsset(surface.navMeshData, NavMeshAssetPath);
            surface.navMeshData = AssetDatabase.LoadAssetAtPath<NavMeshData>(NavMeshAssetPath);
            EditorUtility.SetDirty(surface);
        }
    }

    static Texture2D BakeMinimapSchema(Bounds mapBounds, int resolution = 1024)
    {
        EnsureFolder("Assets/Game/UI");

        NavMeshTriangulation tri = NavMesh.CalculateTriangulation();
        Color[] pixels = new Color[resolution * resolution];
        Color floor = new Color(0.64f, 0.70f, 0.58f, 0.34f);
        Color wall = new Color(0f, 0f, 0f, 0f);
        for (int i = 0; i < pixels.Length; i++) pixels[i] = wall;

        Vector3 bmin = mapBounds.min;
        Vector3 bsize = mapBounds.size;
        float cellW = bsize.x / resolution;
        float cellH = bsize.z / resolution;

        for (int t = 0; t < tri.indices.Length; t += 3)
        {
            Vector3 a = tri.vertices[tri.indices[t]];
            Vector3 b = tri.vertices[tri.indices[t + 1]];
            Vector3 c = tri.vertices[tri.indices[t + 2]];

            int x0 = Mathf.Clamp(Mathf.FloorToInt((Mathf.Min(a.x, b.x, c.x) - bmin.x) / cellW), 0, resolution - 1);
            int x1 = Mathf.Clamp(Mathf.CeilToInt((Mathf.Max(a.x, b.x, c.x) - bmin.x) / cellW), 0, resolution - 1);
            int y0 = Mathf.Clamp(Mathf.FloorToInt((Mathf.Min(a.z, b.z, c.z) - bmin.z) / cellH), 0, resolution - 1);
            int y1 = Mathf.Clamp(Mathf.CeilToInt((Mathf.Max(a.z, b.z, c.z) - bmin.z) / cellH), 0, resolution - 1);

            for (int y = y0; y <= y1; y++)
            {
                float wz = bmin.z + (y + 0.5f) * cellH;
                for (int x = x0; x <= x1; x++)
                {
                    float wx = bmin.x + (x + 0.5f) * cellW;
                    if (PointInTriangleXZ(wx, wz, a, b, c))
                        pixels[y * resolution + x] = floor;
                }
            }
        }

        Texture2D tex = new Texture2D(resolution, resolution, TextureFormat.RGBA32, false);
        tex.SetPixels(pixels);
        tex.Apply();

        File.WriteAllBytes(Path.Combine(Application.dataPath, "Game/UI/MinimapSchema.png"), tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(MinimapSchemaPath, ImportAssetOptions.ForceSynchronousImport);

        TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(MinimapSchemaPath);
        importer.textureType = TextureImporterType.Default;
        importer.mipmapEnabled = false;
        importer.filterMode = FilterMode.Point;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.alphaIsTransparency = true;
        importer.maxTextureSize = 1024;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.SaveAndReimport();

        Texture2D schema = AssetDatabase.LoadAssetAtPath<Texture2D>(MinimapSchemaPath);
        if (schema == null)
            throw new System.InvalidOperationException("Failed to create minimap schema at " + MinimapSchemaPath);
        return schema;
    }

    static bool PointInTriangleXZ(float px, float pz, Vector3 a, Vector3 b, Vector3 c)
    {
        float d1 = (px - b.x) * (a.z - b.z) - (a.x - b.x) * (pz - b.z);
        float d2 = (px - c.x) * (b.z - c.z) - (b.x - c.x) * (pz - c.z);
        float d3 = (px - a.x) * (c.z - a.z) - (c.x - a.x) * (pz - a.z);
        bool hasNeg = d1 < 0f || d2 < 0f || d3 < 0f;
        bool hasPos = d1 > 0f || d2 > 0f || d3 > 0f;
        return !(hasNeg && hasPos);
    }

    static void AddFixtureLighting(GameObject world, GameObject mapModel, List<Vector3> walkable)
    {
        GameObject lightsRoot = new GameObject("MAP FIXTURE LIGHTS");
        lightsRoot.transform.SetParent(world.transform, false);

        List<Vector3> whiteClusters = SampleMeshClusters(FindChildByName(mapModel.transform, "FluorescentLights_Lit"), 5.5f);
        List<Vector3> redClusters = SampleMeshClusters(FindChildByName(mapModel.transform, "EmergencyLights_Red"), 5.5f);

        int count = 0;
        for (int i = 0; i < whiteClusters.Count; i++)
        {
            Vector3 p = whiteClusters[i] + Vector3.down * 0.25f;
            CreatePointLight(lightsRoot.transform, $"Fluorescent_{++count}", p, new Color(0.95f, 0.94f, 0.76f), 0.72f, 9.5f);
        }

        for (int i = 0; i < redClusters.Count; i++)
        {
            Vector3 p = redClusters[i] + Vector3.down * 0.25f;
            CreatePointLight(lightsRoot.transform, $"EmergencyRed_{++count}", p, new Color(1.0f, 0.16f, 0.12f), 0.75f, 7.0f);
        }

        // Fill any dark corridor pockets if fixture count was sparse
        if (whiteClusters.Count < 8)
        {
            for (int i = 0; i < walkable.Count && count < 36; i += Mathf.Max(1, walkable.Count / 16))
            {
                Vector3 c = walkable[i];
                CreatePointLight(lightsRoot.transform, $"Fill_{++count}", c + Vector3.up * 2.3f, new Color(0.86f, 0.88f, 0.70f), 0.55f, 9f);
            }
        }
    }

    static List<Vector3> SampleMeshClusters(Transform node, float minSpacing)
    {
        List<Vector3> clusters = new List<Vector3>();
        if (node == null) return clusters;
        MeshFilter mf = node.GetComponent<MeshFilter>();
        if (mf == null || mf.sharedMesh == null) return clusters;

        Vector3[] verts = mf.sharedMesh.vertices;
        float minSq = minSpacing * minSpacing;
        int stride = Mathf.Max(1, verts.Length / 1800);

        for (int i = 0; i < verts.Length; i += stride)
        {
            Vector3 w = node.TransformPoint(verts[i]);
            bool tooClose = false;
            for (int j = 0; j < clusters.Count; j++)
            {
                if (Vector3.SqrMagnitude(w - clusters[j]) < minSq)
                {
                    tooClose = true;
                    break;
                }
            }
            if (!tooClose) clusters.Add(w);
        }
        return clusters;
    }

    static void CreatePointLight(Transform parent, string name, Vector3 pos, Color color, float intensity, float range)
    {
        GameObject lg = new GameObject(name);
        lg.transform.SetParent(parent, false);
        lg.transform.position = pos;
        Light l = lg.AddComponent<Light>();
        l.type = LightType.Point;
        l.color = color;
        l.intensity = intensity;
        l.range = range;
        l.shadows = LightShadows.None;
    }

    static List<Vector3> SampleWalkablePoints(Bounds mapBounds)
    {
        NavMeshTriangulation tri = NavMesh.CalculateTriangulation();
        List<Vector3> rawCenters = new List<Vector3>();

        for (int i = 0; i < tri.indices.Length; i += 3)
        {
            Vector3 a = tri.vertices[tri.indices[i]];
            Vector3 b = tri.vertices[tri.indices[i + 1]];
            Vector3 c = tri.vertices[tri.indices[i + 2]];
            Vector3 center = (a + b + c) / 3f;

            float area = Vector3.Cross(b - a, c - a).magnitude * 0.5f;
            if (area < 0.08f) continue;

            if (Physics.Raycast(center + Vector3.up * 0.4f, Vector3.up, out _, 6.5f, ~0, QueryTriggerInteraction.Ignore) ||
                !Physics.Raycast(center + Vector3.up * 2.5f, Vector3.down, out _, 1.8f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (NavMesh.SamplePosition(center, out NavMeshHit hit, 0.5f, NavMesh.AllAreas))
                {
                    if (HasWalkClearance(hit.position, 0.55f))
                        rawCenters.Add(hit.position);
                }
            }
        }

        List<Vector3> dedup = new List<Vector3>();
        for (int i = 0; i < rawCenters.Count; i++)
        {
            bool tooClose = false;
            for (int j = 0; j < dedup.Count; j++)
            {
                if (Vector3.SqrMagnitude(rawCenters[i] - dedup[j]) < 4.0f) { tooClose = true; break; }
            }
            if (!tooClose) dedup.Add(rawCenters[i]);
        }

        if (dedup.Count == 0) return dedup;

        List<Vector3> bestComponent = new List<Vector3>();
        NavMeshPath path = new NavMeshPath();
        int stepCheck = Mathf.Max(1, dedup.Count / 16);

        for (int s = 0; s < dedup.Count && bestComponent.Count < dedup.Count * 0.55f; s += stepCheck)
        {
            Vector3 seed = dedup[s];
            List<Vector3> comp = new List<Vector3> { seed };
            for (int i = 0; i < dedup.Count; i++)
            {
                if (i == s) continue;
                if (NavMesh.CalculatePath(seed, dedup[i], NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete)
                    comp.Add(dedup[i]);
            }
            if (comp.Count > bestComponent.Count) bestComponent = comp;
        }

        return bestComponent;
    }

    static bool HasWalkClearance(Vector3 floorPos, float radius)
    {
        Vector3 eye = floorPos + Vector3.up * 0.9f;
        Vector3[] dirs = { Vector3.forward, Vector3.back, Vector3.left, Vector3.right };
        for (int i = 0; i < dirs.Length; i++)
        {
            if (Physics.Raycast(eye, dirs[i], radius, ~0, QueryTriggerInteraction.Ignore))
                return false;
        }
        return true;
    }

    static Vector3 FindNearestWalkable(List<Vector3> candidates, Vector3 target, Vector3 fallback)
    {
        Vector3 best = fallback;
        float bestSq = float.MaxValue;
        for (int i = 0; i < candidates.Count; i++)
        {
            float sq = Vector3.SqrMagnitude(candidates[i] - target);
            if (sq < bestSq) { bestSq = sq; best = candidates[i]; }
        }
        return best;
    }

    static Vector3 FindFarthestPoint(List<Vector3> candidates, List<Vector3> existing)
    {
        Vector3 best = candidates[0];
        float bestMinDistSq = -1f;

        for (int i = 0; i < candidates.Count; i++)
        {
            float minSq = float.MaxValue;
            for (int j = 0; j < existing.Count; j++)
            {
                float dSq = Vector3.SqrMagnitude(candidates[i] - existing[j]);
                if (dSq < minSq) minSq = dSq;
            }
            if (minSq > bestMinDistSq) { bestMinDistSq = minSq; best = candidates[i]; }
        }
        return best;
    }

    static Vector3 FindBestCabinetPoint(List<Vector3> candidates, List<Vector3> existing)
    {
        Vector3 best = Vector3.zero;
        float bestScore = -1f;

        for (int i = 0; i < candidates.Count; i++)
        {
            Vector3 p = candidates[i];
            if (!HasWalkClearance(p, 1.35f)) continue;

            float minSq = float.MaxValue;
            for (int j = 0; j < existing.Count; j++)
            {
                float dSq = Vector3.SqrMagnitude(p - existing[j]);
                if (dSq < minSq) minSq = dSq;
            }
            if (minSq > bestScore) { bestScore = minSq; best = p; }
        }
        return best;
    }

    static float FindOpenLookYaw(Vector3 floorPos)
    {
        Vector3 origin = floorPos + Vector3.up * 1.1f;
        float bestDist = -1f;
        float bestYaw = 0f;

        for (int deg = 0; deg < 360; deg += 30)
        {
            Vector3 dir = Quaternion.Euler(0f, deg, 0f) * Vector3.forward;
            float dist = Physics.Raycast(origin, dir, out RaycastHit hit, 25f, ~0, QueryTriggerInteraction.Ignore) ? hit.distance : 25f;
            if (dist > bestDist) { bestDist = dist; bestYaw = deg; }
        }
        return bestYaw;
    }

    static PlayerController CreatePlayer(GameObject world, Vector3 pos, float yaw)
    {
        GameObject go = new GameObject("PLAYER");
        go.transform.SetParent(world.transform, false);
        go.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f));

        CharacterController cc = go.AddComponent<CharacterController>();
        cc.height = 1.8f;
        cc.radius = 0.32f;
        cc.center = new Vector3(0f, 0.9f, 0f);
        cc.stepOffset = 0.35f;
        cc.slopeLimit = 48f;

        GameObject camGo = new GameObject("PlayerCamera");
        camGo.transform.SetParent(go.transform, false);
        camGo.transform.localPosition = new Vector3(0f, 1.56f, 0.1f);
        Camera cam = camGo.AddComponent<Camera>();
        cam.nearClipPlane = 0.08f;
        cam.farClipPlane = 120f;
        cam.fieldOfView = 74f;
        cam.backgroundColor = new Color(0.04f, 0.045f, 0.038f);
        cam.clearFlags = CameraClearFlags.SolidColor;
        camGo.AddComponent<AudioListener>();

        GameObject flashGo = new GameObject("Flashlight");
        flashGo.transform.SetParent(go.transform, false);
        flashGo.transform.localPosition = new Vector3(0.16f, 1.44f, 0.25f);
        Light spot = flashGo.AddComponent<Light>();
        spot.type = LightType.Spot;
        spot.color = new Color(1f, 0.96f, 0.86f);
        spot.intensity = 7.0f;
        spot.range = 32f;
        spot.spotAngle = 58f;
        spot.innerSpotAngle = 32f;
        spot.shadows = LightShadows.Soft;

        PlayerController pc = go.AddComponent<PlayerController>();
        pc.playerCamera = cam;
        pc.flashlight = spot;
        return pc;
    }

    static SawRunnerAI CreateSawRunner(GameObject world, Vector3 pos, float yaw, Bounds mapBounds, PlayerController player)
    {
        GameObject root = new GameObject("SAW RUNNER (CHASER)");
        root.transform.SetParent(world.transform, false);

        GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(SawRunnerGlbPath);
        if (asset == null)
            throw new System.InvalidOperationException("Missing SawRunner GLB at " + SawRunnerGlbPath);

        GameObject visual = PrefabUtility.InstantiatePrefab(asset, world.scene) as GameObject;
        if (PrefabUtility.IsPartOfPrefabInstance(visual))
            PrefabUtility.UnpackPrefabInstance(visual, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        visual.name = "Saw Runner Visual";
        visual.transform.SetParent(root.transform, false);

        Bounds b = ComputeBounds(visual);
        if (b.size.y > 0.01f)
        {
            float scale = 2.25f / b.size.y;
            visual.transform.localScale *= scale;
            b = ComputeBounds(visual);
            visual.transform.position -= new Vector3(b.center.x, b.min.y, b.center.z);
        }

        Animator animator = root.GetComponentInChildren<Animator>(true);
        if (animator != null)
        {
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.runtimeAnimatorController = CreateSawRunnerController();
        }

        MonsterArmSwing swing = root.AddComponent<MonsterArmSwing>();
        swing.swingAngle = 22f;
        swing.frequency = 1.5f;
        swing.referenceSpeed = SawRunnerClipSpeed;

        GameObject glowGo = new GameObject("Presence Light");
        glowGo.transform.SetParent(root.transform, false);
        glowGo.transform.localPosition = new Vector3(0f, 1.45f, 0f);
        Light glow = glowGo.AddComponent<Light>();
        glow.type = LightType.Point;
        glow.color = new Color(1f, 0.16f, 0.12f);
        glow.range = 6.5f;
        glow.intensity = 1.4f;
        glow.shadows = LightShadows.None;

        root.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f));

        NavMeshAgent agent = root.AddComponent<NavMeshAgent>();
        agent.radius = 0.42f;
        agent.height = 1.9f;
        agent.baseOffset = 0f;
        agent.speed = 2.1f;
        agent.angularSpeed = 280f;
        agent.acceleration = 8f;
        agent.autoBraking = false;
        agent.stoppingDistance = 0.35f;
        agent.updateRotation = true;
        agent.obstacleAvoidanceType = ObstacleAvoidanceType.MedQualityObstacleAvoidance;
        agent.enabled = false;

        SawRunnerAI ai = root.AddComponent<SawRunnerAI>();
        ai.player = player;
        ai.animator = animator;
        ai.walkSpeed = 2.1f;
        ai.chaseSpeed = 4.5f;
        ai.loseSightSeconds = 10f;
        ai.clipGroundSpeed = SawRunnerClipSpeed;
        ai.patrolBounds = mapBounds;
        return ai;
    }

    static RuntimeAnimatorController CreateSawRunnerController()
    {
        AnimationClip idle = FindAnimationClip(SawRunnerGlbPath, "|idle");
        AnimationClip walkSource = FindAnimationClip(SawRunnerGlbPath, "|walk");
        if (idle == null || walkSource == null)
            throw new System.InvalidOperationException("SawRunner.glb missing |idle or |walk animation clip.");

        AnimationClip walk = CreateInPlaceClip(walkSource, WalkInPlacePath);

        AssetDatabase.DeleteAsset(ControllerPath);
        AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
        controller.AddParameter("Speed", AnimatorControllerParameterType.Float);
        controller.AddParameter("Cycle", AnimatorControllerParameterType.Float);

        AnimatorStateMachine machine = controller.layers[0].stateMachine;
        AnimatorState idleState = machine.AddState("Idle", new Vector3(260f, 120f, 0f));
        idleState.motion = idle;
        AnimatorState walkState = machine.AddState("Walk", new Vector3(520f, 120f, 0f));
        walkState.motion = walk;
        walkState.speed = 1f;
        walkState.speedParameterActive = true;
        walkState.speedParameter = "Cycle";
        machine.defaultState = idleState;

        AnimatorStateTransition toWalk = idleState.AddTransition(walkState);
        toWalk.hasExitTime = false;
        toWalk.duration = 0.25f;
        toWalk.AddCondition(AnimatorConditionMode.Greater, 0.08f, "Speed");

        AnimatorStateTransition toIdle = walkState.AddTransition(idleState);
        toIdle.hasExitTime = false;
        toIdle.duration = 0.3f;
        toIdle.AddCondition(AnimatorConditionMode.Less, 0.08f, "Speed");

        EditorUtility.SetDirty(controller);
        return controller;
    }

    static AnimationClip FindAnimationClip(string glbPath, string nameSuffix)
    {
        Object[] assets = AssetDatabase.LoadAllAssetsAtPath(glbPath);
        for (int i = 0; i < assets.Length; i++)
        {
            AnimationClip clip = assets[i] as AnimationClip;
            if (clip != null && clip.name.EndsWith(nameSuffix)) return clip;
        }
        return null;
    }

    static AnimationClip CreateInPlaceClip(AnimationClip source, string assetPath)
    {
        AnimationClip clip = new AnimationClip
        {
            name = Path.GetFileNameWithoutExtension(assetPath),
            frameRate = source.frameRate,
            legacy = false
        };

        EditorCurveBinding[] bindings = AnimationUtility.GetCurveBindings(source);
        for (int i = 0; i < bindings.Length; i++)
        {
            AnimationCurve curve = AnimationUtility.GetEditorCurve(source, bindings[i]);
            if (curve == null) continue;
            if (bindings[i].propertyName.StartsWith("m_LocalPosition"))
                RemoveLinearDrift(curve, source.length);
            AnimationUtility.SetEditorCurve(clip, bindings[i], curve);
        }

        AssetDatabase.DeleteAsset(assetPath);
        AssetDatabase.CreateAsset(clip, assetPath);

        AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
        settings.loopTime = true;
        AnimationUtility.SetAnimationClipSettings(clip, settings);
        EditorUtility.SetDirty(clip);
        AssetDatabase.SaveAssets();

        return AssetDatabase.LoadAssetAtPath<AnimationClip>(assetPath);
    }

    static void RemoveLinearDrift(AnimationCurve curve, float length)
    {
        Keyframe[] keys = curve.keys;
        if (keys.Length < 2 || length <= 0.0001f) return;

        float drift = keys[keys.Length - 1].value - keys[0].value;
        if (Mathf.Abs(drift) < 0.0001f) return;

        float slope = drift / length;
        for (int i = 0; i < keys.Length; i++)
        {
            keys[i].value -= slope * keys[i].time;
            keys[i].inTangent -= slope;
            keys[i].outTangent -= slope;
        }
        curve.keys = keys;
    }

    static CabinetController CreateCabinet(GameObject world, int index, Vector3 floorPos, float yaw, Material frameMat, Material doorMat)
    {
        const float w = 1.25f;
        const float h = 2.08f;
        const float d = 1.15f;
        const float wallT = 0.07f;

        GameObject root = new GameObject($"HIDING CABINET {index + 1:D2}");
        root.transform.SetParent(world.transform, false);
        root.transform.SetPositionAndRotation(floorPos, Quaternion.Euler(0f, yaw, 0f));

        GameObject backWall = AddBox(root.transform, "BackWall", new Vector3(0f, h * 0.5f, -d * 0.5f + wallT * 0.5f), new Vector3(w, h, wallT), frameMat);
        GameObject leftWall = AddBox(root.transform, "LeftWall", new Vector3(-w * 0.5f + wallT * 0.5f, h * 0.5f, 0f), new Vector3(wallT, h, d), frameMat);
        GameObject rightWall = AddBox(root.transform, "RightWall", new Vector3(w * 0.5f - wallT * 0.5f, h * 0.5f, 0f), new Vector3(wallT, h, d), frameMat);
        AddBox(root.transform, "Roof", new Vector3(0f, h - wallT * 0.5f, 0f), new Vector3(w, wallT, d), frameMat);
        AddCarvingObstacle(backWall);
        AddCarvingObstacle(leftWall);
        AddCarvingObstacle(rightWall);

        GameObject hinge = new GameObject("DoorHinge");
        hinge.transform.SetParent(root.transform, false);
        hinge.transform.localPosition = new Vector3(-w * 0.5f + wallT, 0f, d * 0.5f - wallT * 0.5f);

        float doorW = w - wallT * 2f;
        AddBox(hinge.transform, "DoorLeaf", new Vector3(doorW * 0.5f, (h - wallT) * 0.5f, 0f), new Vector3(doorW, h - wallT, wallT), doorMat);
        AddBox(hinge.transform, "Handle", new Vector3(doorW - 0.1f, 1.0f, wallT * 0.75f), new Vector3(0.05f, 0.16f, 0.05f), frameMat);

        GameObject triggerGo = new GameObject("InteriorTrigger");
        triggerGo.transform.SetParent(root.transform, false);
        triggerGo.transform.localPosition = new Vector3(0f, h * 0.5f, 0f);
        BoxCollider trig = triggerGo.AddComponent<BoxCollider>();
        trig.isTrigger = true;
        trig.size = new Vector3(w - wallT * 2.2f, h - wallT * 2f, d - wallT * 2.2f);

        CabinetController ctrl = root.AddComponent<CabinetController>();
        ctrl.doorHinge = hinge.transform;
        ctrl.interiorTrigger = trig;
        ctrl.openAngle = -105f;
        return ctrl;
    }

    static void AddCarvingObstacle(GameObject go)
    {
        if (go == null) return;
        NavMeshObstacle obs = go.AddComponent<NavMeshObstacle>();
        obs.shape = NavMeshObstacleShape.Box;
        obs.carving = true;
        obs.carveOnlyStationary = true;
    }

    static Camera CreateMenuBackdropAndCamera(GameObject world, List<Vector3> walkable, Vector3 startPos, float startYaw, out Transform monsterSpot)
    {
        Vector3 forward = Quaternion.Euler(0f, startYaw, 0f) * Vector3.forward;
        float clear = Physics.Raycast(startPos + Vector3.up * 1.2f, forward, out RaycastHit hit, 18f, ~0, QueryTriggerInteraction.Ignore) ? hit.distance : 18f;
        float monsterDist = Mathf.Clamp(clear - 1.5f, 4.5f, 8.5f);
        Vector3 monsterPos = startPos + forward * monsterDist;
        if (NavMesh.SamplePosition(monsterPos, out NavMeshHit hitM, 2.5f, NavMesh.AllAreas))
            monsterPos = hitM.position;

        monsterSpot = CreateMarker(world.transform, "MENU MONSTER SPOT", monsterPos, YawTo(monsterPos, startPos));

        GameObject redGo = new GameObject("MENU CORRIDOR RED LIGHT");
        redGo.transform.SetParent(world.transform, false);
        redGo.transform.position = monsterPos + Vector3.up * 2.1f + forward * 1.0f;
        Light redLight = redGo.AddComponent<Light>();
        redLight.type = LightType.Point;
        redLight.color = new Color(1.0f, 0.14f, 0.10f);
        redLight.intensity = 1.25f;
        redLight.range = 9.5f;
        redLight.shadows = LightShadows.None;

        GameObject camGo = new GameObject("MENU CAMERA");
        camGo.transform.SetParent(world.transform, false);
        camGo.transform.SetPositionAndRotation(startPos + Vector3.up * 1.38f, Quaternion.Euler(2f, startYaw, 0f));
        Camera cam = camGo.AddComponent<Camera>();
        cam.nearClipPlane = 0.08f;
        cam.farClipPlane = 100f;
        cam.fieldOfView = 62f;
        cam.backgroundColor = new Color(0.04f, 0.045f, 0.038f);
        cam.clearFlags = CameraClearFlags.SolidColor;
        camGo.AddComponent<AudioListener>();
        return cam;
    }

    static void VerifyBuild(GameManager gm, Vector3 playerSpawnPos)
    {
        if (gm == null) throw new System.InvalidOperationException("[Verify] Missing GameManager.");
        if (gm.player == null) throw new System.InvalidOperationException("[Verify] Missing PlayerController.");
        if (gm.sawRunner == null) throw new System.InvalidOperationException("[Verify] Missing SawRunnerAI.");
        if (gm.exitDoor == null) throw new System.InvalidOperationException("[Verify] Missing ExitDoor.");
        if (gm.introCutscene == null) throw new System.InvalidOperationException("[Verify] Missing intro_cutscene VideoClip.");
        if (gm.books == null || gm.books.Length != 11) throw new System.InvalidOperationException($"[Verify] Expected 11 books, found {gm.books?.Length ?? 0}.");
        for (int i = 0; i < gm.books.Length; i++)
        {
            if (gm.books[i] == null)
                throw new System.InvalidOperationException($"[Verify] Book {i} is null.");
            MonoScript ms = MonoScript.FromMonoBehaviour(gm.books[i]);
            if (ms == null || string.IsNullOrEmpty(AssetDatabase.GetAssetPath(ms)))
                throw new System.InvalidOperationException($"[Verify] Book {i} MonoScript asset path invalid.");
        }
        MonoScript doorMs = MonoScript.FromMonoBehaviour(gm.exitDoor);
        if (doorMs == null || string.IsNullOrEmpty(AssetDatabase.GetAssetPath(doorMs)))
            throw new System.InvalidOperationException("[Verify] ExitDoor MonoScript asset path invalid.");
        if (gm.cabinets == null || gm.cabinets.Length < 4) throw new System.InvalidOperationException($"[Verify] Expected >= 4 cabinets, found {gm.cabinets?.Length ?? 0}.");

        for (int i = 0; i < gm.cabinets.Length; i++)
        {
            if (gm.cabinets[i].openAngle >= 0f)
                throw new System.InvalidOperationException($"[Verify] Cabinet {i} openAngle must be negative.");
            if (gm.cabinets[i].GetComponentsInChildren<NavMeshObstacle>(true).Length < 3)
                throw new System.InvalidOperationException($"[Verify] Cabinet {i} missing NavMeshObstacles.");
        }

        NavMeshTriangulation tri = NavMesh.CalculateTriangulation();
        if (tri.vertices == null || tri.vertices.Length == 0)
            throw new System.InvalidOperationException("[Verify] Baked NavMesh has 0 vertices.");

        Animator anim = gm.sawRunner.GetComponentInChildren<Animator>(true);
        if (anim == null || anim.runtimeAnimatorController == null)
            throw new System.InvalidOperationException("[Verify] SawRunner Animator or Controller missing.");

        AnimationClip walkClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(WalkInPlacePath);
        if (walkClip == null || !AnimationUtility.GetAnimationClipSettings(walkClip).loopTime)
            throw new System.InvalidOperationException("[Verify] SawRunnerWalkInPlace.anim missing or non-looping.");

        NavMeshPath path = new NavMeshPath();
        for (int i = 0; i < gm.books.Length; i++)
        {
            if (gm.books[i].bookIndex != i)
                throw new System.InvalidOperationException($"[Verify] Book {i} index mismatch: {gm.books[i].bookIndex}");
            if (!NavMesh.SamplePosition(gm.books[i].transform.position, out NavMeshHit hit, 3.5f, NavMesh.AllAreas) ||
                !NavMesh.CalculatePath(playerSpawnPos, hit.position, NavMesh.AllAreas, path) ||
                path.status != NavMeshPathStatus.PathComplete)
            {
                throw new System.InvalidOperationException($"[Verify] Book {i} is unreachable on NavMesh.");
            }
        }

        string[] csFiles = Directory.GetFiles(Application.dataPath, "*.cs", SearchOption.AllDirectories);
        string[] glbFiles = Directory.GetFiles(Application.dataPath, "*.glb", SearchOption.AllDirectories);
        int totalTracked = csFiles.Length + glbFiles.Length;
        Debug.Log($"[Verify] File count: {csFiles.Length} .cs + {glbFiles.Length} .glb = {totalTracked} (limit 12)");
        if (totalTracked > 12)
            throw new System.InvalidOperationException($"[Verify] File budget exceeded: {totalTracked} > 12.");
    }

    static Transform FindChildByName(Transform root, string targetName)
    {
        Transform[] all = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i].name == targetName) return all[i];
        }
        return null;
    }

    static GameObject AddBox(Transform parent, string name, Vector3 localPos, Vector3 size, Material mat)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        go.transform.localScale = size;
        if (mat != null) go.GetComponent<Renderer>().sharedMaterial = mat;
        return go;
    }

    static Transform CreateMarker(Transform parent, string name, Vector3 pos, float yaw)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f));
        return go.transform;
    }

    static float YawTo(Vector3 from, Vector3 to)
    {
        Vector3 d = to - from;
        d.y = 0f;
        return d.sqrMagnitude > 0.001f ? Quaternion.LookRotation(d).eulerAngles.y : 0f;
    }

    static Bounds ComputeBounds(GameObject root)
    {
        Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
        Bounds bounds = new Bounds();
        bool has = false;
        for (int i = 0; i < renderers.Length; i++)
        {
            if (renderers[i] == null) continue;
            if (!has) { bounds = renderers[i].bounds; has = true; }
            else bounds.Encapsulate(renderers[i].bounds);
        }
        return bounds;
    }

    static Material GetMaterial(string name, Color color, float smoothness, bool emissive, Color emissionColor = default)
    {
        string path = $"{MaterialFolder}/{name}.mat";
        Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            mat = new Material(shader) { name = name };
            AssetDatabase.CreateAsset(mat, path);
        }
        mat.color = color;
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
        if (emissive)
        {
            mat.EnableKeyword("_EMISSION");
            if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", emissionColor);
        }
        EditorUtility.SetDirty(mat);
        return mat;
    }

    static string SafeAssetName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        System.Text.StringBuilder builder = new System.Text.StringBuilder(name.Length);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            builder.Append(System.Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }
        return builder.ToString();
    }

    static void EnsureFolder(string assetFolder)
    {
        string[] parts = assetFolder.Split('/');
        string current = parts[0];
        for (int i = 1; i < parts.Length; i++)
        {
            string next = current + "/" + parts[i];
            if (!AssetDatabase.IsValidFolder(next))
                AssetDatabase.CreateFolder(current, parts[i]);
            current = next;
        }
    }
}
