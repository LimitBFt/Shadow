using System;
using System.Collections.Generic;
using ShadowPath.Editor.Stars;
using ShadowPath.Interaction;
using ShadowPath.Lighting;
using ShadowPath.Player;
using ShadowPath.Shadow;
using ShadowPath.Stars;
using ShadowPath.Tutorial;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace ShadowPath.Editor.Levels
{
    internal static class LevelToolkitCreation
    {
        internal enum Kind
        {
            BasicPlatform, ShadowCaster, RotatableObject, InteractionStation, SmallStar,
            LargeStar, ShadowAlignmentStar, StarCutoutPanel, TutorialSign, Checkpoint, Goal, OneSidedShadowPlane
        }

        private const string PrefabFolder = "Assets/_Project/Prefabs";
        internal const string TemplateFolder = PrefabFolder + "/LevelToolkit";
        private const string LevelRootName = "CAST Level";
        private const string MaterialFolder = "Assets/_Project/Materials/";
        private static readonly Kind[] TemplateKinds =
        {
            Kind.SmallStar, Kind.LargeStar, Kind.ShadowAlignmentStar,
            Kind.ShadowCaster, Kind.RotatableObject, Kind.InteractionStation
        };

        internal static string Label(Kind kind) => kind == Kind.OneSidedShadowPlane
            ? "One-Sided Shadow Plane" : ObjectNames.NicifyVariableName(kind.ToString());

        internal static void Create(Scene scene, Kind kind, List<string> notes)
        {
            if (!LevelToolkitScene.CanWork(scene)) return;
            GameObject selected = Selection.activeGameObject;
            if (selected != null && (selected.scene != scene || EditorUtility.IsPersistent(selected)))
                selected = null;

            string label = Label(kind);
            string undoName = "Create " + label;
            string path = TemplatePath(kind);
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab != null && !MatchesKind(prefab, kind))
                throw new InvalidOperationException($"{path} is missing the components or settings required for {label}.");

            bool usesShadows = kind is Kind.ShadowAlignmentStar or Kind.ShadowCaster
                or Kind.RotatableObject or Kind.StarCutoutPanel or Kind.OneSidedShadowPlane;
            ShadowSystem system = usesShadows ? FindUnique<ShadowSystem>(scene, "Shadow System", notes) : null;
            var settings = system != null ? new SerializedObject(system) : null;
            Transform plane = settings != null
                ? LevelToolkitScene.Reference<Transform>(settings, "projectionPlane") : null;

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(undoName);
            GameObject root = null;
            bool registered = false;
            try
            {
                root = prefab != null
                    ? (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene)
                    : NewObject(scene, kind == Kind.ShadowAlignmentStar ? kind.ToString() : label);
                if (root == null) throw new InvalidOperationException($"Could not instantiate {path}.");
                if (prefab == null) Build(root, kind);
                if (prefab != null && kind == Kind.InteractionStation)
                    SetStationControlDepth(root.GetComponent<InteractionStation>());
                if (prefab != null && kind == Kind.StarCutoutPanel)
                    StarCutoutPanelSetup.ApplyNewPanelDefaults(root.GetComponent<StarCutoutPanel>());

                Vector3 position = GetPosition(scene, selected, kind);
                Quaternion rotation = root.transform.rotation;
                if (kind == Kind.StarCutoutPanel)
                {
                    if (plane != null) rotation = plane.rotation;
                    Light light = settings != null ? LevelToolkitScene.Reference<Light>(settings, "sourceLight") : null;
                    if (selected == null && StarCutoutPanelSetup.TryGetPlacement(plane, light, out Vector3 panelPosition))
                        position = panelPosition;
                    else
                        notes.Add("Verify the cutout panel sits between the light and Projection Plane and faces the plane.");
                }
                else if (kind == Kind.OneSidedShadowPlane && prefab == null)
                {
                    var context = LevelToolkitProjection.ForSystem(system, out _);
                    if (context.IsValid && root.GetComponent<ShadowCaster>().TryGetSurfaceNormal(out Vector3 normal))
                    {
                        float lightDepth = Vector3.Dot(context.LightPosition - context.Origin, context.Normal);
                        if (selected == null && Mathf.Abs(lightDepth) > 0.000001f)
                            position = (context.LightPosition + context.ToWorld(context.ToPlane(context.LightPosition))) * .5f;
                        float side = Vector3.Dot(context.LightPosition - position, context.Normal);
                        rotation = Quaternion.FromToRotation(normal, side >= 0f ? context.Normal : -context.Normal);
                    }
                }

                root.transform.SetPositionAndRotation(position, rotation);
                ConfigureCaster(root, settings, kind, prefab == null, notes);
                BindSceneReferences(root, kind, selected, system, notes);
                Transform parent = GetLevelRoot(scene, undoName);
                root.name = GameObjectUtility.GetUniqueNameForSibling(parent, root.name);
                if (prefab != null)
                {
                    PrefabUtility.RecordPrefabInstancePropertyModifications(root);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(root.transform);
                }
                Undo.RegisterCreatedObjectUndo(root, undoName);
                registered = true;
                Undo.SetTransformParent(root.transform, parent, undoName);
                if (prefab != null) PrefabUtility.RecordPrefabInstancePropertyModifications(root.transform);
                if (prefab != null && kind == Kind.RotatableObject)
                    LevelToolkitGameplaySetup.SetUpHighlight(root.GetComponent<RotatableObject>(), true, notes);
                if (prefab != null && kind == Kind.ShadowAlignmentStar)
                    LevelToolkitGameplaySetup.SetUpAlignment(root.GetComponent<ShadowStarMatcher>(), true, notes,
                        renameLegacyVisual: true);
                if (kind == Kind.InteractionStation) LevelToolkitGameplaySetup.SetUpHUD(scene, notes);
                Undo.CollapseUndoOperations(undoGroup);
                Selection.activeGameObject = root;
            }
            catch
            {
                if (!registered && root != null) Object.DestroyImmediate(root);
                Undo.RevertAllDownToGroup(undoGroup);
                throw;
            }
        }

        internal static int CreateMissingTemplates()
        {
            if (!AssetDatabase.IsValidFolder(PrefabFolder))
                AssetDatabase.CreateFolder("Assets/_Project", "Prefabs");
            if (!AssetDatabase.IsValidFolder(TemplateFolder))
                AssetDatabase.CreateFolder(PrefabFolder, "LevelToolkit");
            if (!AssetDatabase.IsValidFolder(TemplateFolder))
                throw new InvalidOperationException($"Could not create {TemplateFolder}.");

            int created = 0;
            Scene preview = EditorSceneManager.NewPreviewScene();
            try
            {
                foreach (Kind kind in TemplateKinds)
                {
                    string path = TemplatePath(kind);
                    if (AssetDatabase.LoadMainAssetAtPath(path) != null || System.IO.File.Exists(path)) continue;

                    GameObject root = NewObject(preview, kind == Kind.ShadowAlignmentStar ? kind.ToString() : Label(kind));
                    Build(root, kind);
                    PrefabUtility.SaveAsPrefabAsset(root, path, out bool success);
                    if (!success) throw new InvalidOperationException($"Could not save {path}.");
                    created++;
                }
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(preview);
            }
            return created;
        }

        private static string TemplatePath(Kind kind) =>
            $"{TemplateFolder}/{(kind == Kind.ShadowCaster ? "BasicShadowCaster" : kind.ToString())}.prefab";

        private static bool MatchesKind(GameObject prefab, Kind kind)
        {
            return kind switch
            {
                Kind.BasicPlatform => Array.Exists(prefab.GetComponentsInChildren<Collider>(), collider => !collider.isTrigger),
                Kind.ShadowCaster => prefab.GetComponent<ShadowCaster>() != null,
                Kind.OneSidedShadowPlane => prefab.TryGetComponent(out ShadowCaster surface)
                    && surface.Mode == ShadowCaster.CastMode.SingleSidedSurface && surface.TryGetSurfaceNormal(out _),
                Kind.RotatableObject => prefab.GetComponent<RotatableObject>() != null
                    && prefab.GetComponent<ShadowCaster>() != null,
                Kind.InteractionStation => prefab.GetComponent<InteractionStation>() != null,
                Kind.SmallStar or Kind.LargeStar or Kind.ShadowAlignmentStar => MatchesStar(prefab, kind),
                Kind.StarCutoutPanel => prefab.GetComponent<StarCutoutPanel>() != null
                    && prefab.GetComponent<ShadowCaster>() != null,
                Kind.TutorialSign or Kind.Checkpoint => prefab.TryGetComponent(out TutorialSign sign)
                    && new SerializedObject(sign).FindProperty("activateCheckpointOnRead").boolValue == (kind == Kind.Checkpoint),
                Kind.Goal => prefab.GetComponent<GoalTrigger>() != null,
                _ => false
            };
        }

        private static bool MatchesStar(GameObject prefab, Kind kind)
        {
            if (!prefab.TryGetComponent(out StarCollectible star)) return false;
            StarCollectible.StarType expected = kind == Kind.SmallStar
                ? StarCollectible.StarType.Small : StarCollectible.StarType.Large;
            return star.Type == expected
                && (prefab.GetComponent<ShadowStarMatcher>() != null) == (kind == Kind.ShadowAlignmentStar);
        }

        private static void Build(GameObject root, Kind kind)
        {
            if (kind == Kind.OneSidedShadowPlane)
            {
                BuildOneSidedPlane(root);
                return;
            }
            if (kind == Kind.StarCutoutPanel)
            {
                StarCutoutPanelSetup.ConfigurePanel(root, Material("StarCutoutPanel"));
                return;
            }

            if (kind == Kind.SmallStar || kind == Kind.LargeStar || kind == Kind.ShadowAlignmentStar)
            {
                BuildStar(root, kind);
                return;
            }

            bool caster = kind == Kind.ShadowCaster || kind == Kind.RotatableObject;
            bool solid = caster || kind == Kind.BasicPlatform;
            Vector3 size = kind switch
            {
                Kind.BasicPlatform => new Vector3(4f, .5f, 2f),
                Kind.InteractionStation => new Vector3(2f, 2f, 2f),
                Kind.Goal => new Vector3(2f, 2.5f, 2f),
                Kind.TutorialSign or Kind.Checkpoint => new Vector3(1.75f, 2f, 2f),
                _ => Vector3.one
            };
            var collider = root.AddComponent<BoxCollider>();
            collider.isTrigger = !solid;
            collider.size = size;
            Mesh cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");

            if (caster)
            {
                root.AddComponent<MeshFilter>().sharedMesh = cube;
                root.AddComponent<ShadowCaster>();
                if (kind == Kind.RotatableObject)
                {
                    var rotation = new SerializedObject(root.AddComponent<RotatableObject>());
                    rotation.FindProperty("enableDebugInput").boolValue = false;
                    rotation.ApplyModifiedPropertiesWithoutUndo();
                }
            }

            switch (kind)
            {
                case Kind.InteractionStation:
                    SetStationControlDepth(root.AddComponent<InteractionStation>());
                    AddVisual(root, cube, new Vector3(1.2f, .25f, .5f), "MAT_Interaction");
                    break;
                case Kind.TutorialSign:
                case Kind.Checkpoint:
                    TutorialSign sign = root.AddComponent<TutorialSign>();
                    bool checkpoint = kind == Kind.Checkpoint;
                    var signSettings = new SerializedObject(sign);
                    signSettings.FindProperty("activateCheckpointOnRead").boolValue = checkpoint;
                    signSettings.FindProperty("tutorialTitle").stringValue = checkpoint ? "CHECKPOINT" : "TUTORIAL";
                    signSettings.FindProperty("tutorialText").stringValue = checkpoint ? "Close this sign to set your checkpoint." : "";
                    signSettings.FindProperty("signVisual").objectReferenceValue =
                        AddVisual(root, cube, new Vector3(1f, 1f, .2f), "MAT_TutorialSign_Movement").gameObject;
                    signSettings.ApplyModifiedPropertiesWithoutUndo();
                    break;
                case Kind.Goal:
                    root.AddComponent<GoalTrigger>();
                    AddVisual(root, cube, new Vector3(1.5f, 2f, .35f), "MAT_Goal");
                    break;
                default:
                    AddVisual(root, cube, size);
                    break;
            }
            if (kind == Kind.RotatableObject)
                LevelToolkitGameplaySetup.SetUpHighlight(root.GetComponent<RotatableObject>(), false, null);
        }

        private static void BuildOneSidedPlane(GameObject root)
        {
            Mesh quad = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
            root.AddComponent<MeshFilter>().sharedMesh = quad;
            var caster = root.AddComponent<ShadowCaster>();
            if (!caster.TryGetSurfaceNormal(out _))
                throw new InvalidOperationException("The built-in Quad is missing or is unsuitable for single-sided projection.");

            var settings = new SerializedObject(caster);
            settings.FindProperty("castMode").enumValueIndex = (int)ShadowCaster.CastMode.SingleSidedSurface;
            Apply(settings);

            Material material = AssetDatabase.LoadAssetAtPath<Material>(MaterialFolder + "StarCutoutPanel.mat");
            if (material == null || !material.HasProperty("_Cull") || material.GetInt("_Cull") != (int)CullMode.Back)
                throw new InvalidOperationException("One-Sided Shadow Plane requires the project's back-face culled StarCutoutPanel material.");
            var renderer = root.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.On;

            var detection = root.AddComponent<BoxCollider>();
            detection.center = quad.bounds.center;
            Vector3 size = quad.bounds.size;
            detection.size = Vector3.Max(size, Vector3.one * .02f);
            detection.isTrigger = false;
            detection.excludeLayers = ~0;
            detection.layerOverridePriority = 100;
        }

        private static void SetStationControlDepth(InteractionStation station)
        {
            var settings = new SerializedObject(station);
            var size = settings.FindProperty("controlAreaSize");
            Vector3 dimensions = size.vector3Value;
            dimensions.z = 20f;
            size.vector3Value = dimensions;
            Apply(settings);
        }

        private static void BuildStar(GameObject root, Kind kind)
        {
            bool small = kind == Kind.SmallStar;
            bool alignment = kind == Kind.ShadowAlignmentStar;
            var star = root.AddComponent<StarCollectible>();
            var trigger = root.GetComponent<SphereCollider>();
            trigger.isTrigger = true;
            trigger.radius = small ? .35f : .6f;

            if (alignment)
            {
                var matcher = root.AddComponent<ShadowStarMatcher>();
                var matchSettings = new SerializedObject(matcher);
                matchSettings.FindProperty("matchMode").enumValueIndex = (int)ShadowStarMatcher.MatchMode.HoleCenter;
                matchSettings.FindProperty("unlockPermanently").boolValue = true;
                Apply(matchSettings);
                LevelToolkitGameplaySetup.SetUpAlignment(matcher, false, null);
                return;
            }

            Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>("Assets/_Project/Art/StarShadowCaster.asset");
            if (mesh == null) throw new InvalidOperationException("The project's Star Shadow Caster mesh asset is missing.");
            var visual = AddVisual(root, mesh, Vector3.one * (small ? .32f : .55f), "MAT_Goal");
            var starSettings = new SerializedObject(star);
            starSettings.FindProperty("starType").enumValueIndex = (int)(small
                ? StarCollectible.StarType.Small : StarCollectible.StarType.Large);
            starSettings.FindProperty("starVisual").objectReferenceValue = visual;
            starSettings.ApplyModifiedPropertiesWithoutUndo();
        }

        private static MeshRenderer AddVisual(GameObject root, Mesh mesh, Vector3 scale, string material = null)
        {
            GameObject visual = NewObject(root.scene, "Visual");
            visual.transform.SetParent(root.transform, false);
            visual.transform.localScale = scale;
            visual.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = visual.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = Material(material);
            return renderer;
        }

        private static Material Material(string assetName)
        {
            Material assigned = assetName != null
                ? AssetDatabase.LoadAssetAtPath<Material>(MaterialFolder + assetName + ".mat") : null;
            return assigned != null ? assigned : GraphicsSettings.currentRenderPipeline?.defaultMaterial
                ?? AssetDatabase.GetBuiltinExtraResource<Material>("Default-Material.mat");
        }

        internal static GameObject NewObject(Scene scene, string name)
        {
            if (EditorSceneManager.IsPreviewScene(scene))
            {
                GameObject preview = ObjectFactory.CreateGameObject(scene, HideFlags.None, name);
                preview.transform.SetParent(null, false);
                if (preview.scene != scene)
                {
                    Object.DestroyImmediate(preview);
                    throw new InvalidOperationException("Could not create the template in the isolated preview scene.");
                }
                return preview;
            }
            var root = new GameObject(name);
            if (root.scene != scene) SceneManager.MoveGameObjectToScene(root, scene);
            return root;
        }

        private static Transform GetLevelRoot(Scene scene, string undoName)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
                if (root.name == LevelRootName && root.activeSelf && root.layer == 0
                    && root.GetComponents<Component>().Length == 1 && !root.CompareTag("EditorOnly")
                    && !PrefabUtility.IsPartOfPrefabInstance(root))
                    return root.transform;

            GameObject folder = NewObject(scene, LevelRootName);
            Undo.RegisterCreatedObjectUndo(folder, undoName);
            return folder.transform;
        }

        private static Vector3 GetPosition(Scene scene, GameObject selected, Kind kind)
        {
            float spacing = kind switch
            {
                Kind.BasicPlatform => 4.5f,
                Kind.StarCutoutPanel => 3.5f,
                _ => 2.5f
            };
            Vector3 offset = Vector3.right * spacing;
            if (selected != null)
            {
                Transform anchor = selected.transform;
                if (anchor.root.name == LevelRootName && anchor != anchor.root)
                {
                    while (anchor.parent != anchor.root) anchor = anchor.parent;
                    return anchor.position + offset;
                }
                return anchor.position;
            }

            if (SceneView.lastActiveSceneView != null)
                return SceneView.lastActiveSceneView.pivot;

            PlayerController player = FindUnique<PlayerController>(scene, null, null);
            return player != null ? player.transform.position + offset : offset;
        }

        private static void ConfigureCaster(GameObject root, SerializedObject system, Kind kind,
            bool generated, List<string> notes)
        {
            if (!root.TryGetComponent(out ShadowCaster caster)) return;
            int occluder = LayerMask.NameToLayer("Occluder");
            bool usesDetectionOnlyCollider = kind is Kind.StarCutoutPanel or Kind.OneSidedShadowPlane;
            int preferred = usesDetectionOnlyCollider && occluder >= 0 ? occluder : 0;
            if (generated)
            {
                if (system != null && LevelToolkitScene.AutoDetect(system))
                {
                    int mask = LevelToolkitScene.CasterMask(system);
                    int alternative = preferred == 0 ? occluder : 0;
                    if (!LevelToolkitScene.IncludesLayer(mask, preferred) && LevelToolkitScene.IncludesLayer(mask, alternative))
                    {
                        if (usesDetectionOnlyCollider)
                            notes.Add("Shadow Caster Mask excludes Occluder. Configure a detection layer outside the Player ground and respawn masks.");
                        else
                            preferred = alternative;
                    }
                }
                root.layer = preferred;
                Transform visual = root.transform.Find("Visual");
                if (visual != null) visual.gameObject.layer = preferred;
            }
            if (system == null || LevelToolkitScene.CanRegisterCaster(system, caster)) return;

            notes.Add(LevelToolkitScene.AutoDetect(system)
                ? "The Shadow System needs a non-trigger caster collider on a layer in Shadow Caster Mask."
                : "Add this caster to the Shadow System's manual Shadow Casters list.");
        }

        private static void BindSceneReferences(GameObject root, Kind kind, GameObject selected,
            ShadowSystem system, List<string> notes)
        {
            Scene scene = root.scene;
            if (root.TryGetComponent(out StarCollectible star))
                Bind(star, "collectionManager", "Star Collection Manager", null,
                    () => FindUnique<StarCollectionManager>(scene, "Star Collection Manager", notes));

            if (root.TryGetComponent(out ShadowStarMatcher matcher))
                BindAlignmentSceneReferences(matcher, selected, notes, false, system);

            if (root.TryGetComponent(out InteractionStation station)
                && (station.ControlledObjects == null || station.ControlledObjects.Count == 0))
            {
                RotatableObject target = selected != null ? selected.GetComponentInParent<RotatableObject>() : null;
                if (target != null && target.isActiveAndEnabled)
                {
                    var stationSettings = new SerializedObject(station);
                    SerializedProperty list = stationSettings.FindProperty("controlledObjects");
                    list.arraySize = 1;
                    list.GetArrayElementAtIndex(0).objectReferenceValue = target;
                    Apply(stationSettings);
                }
                else
                    notes.Add("Assign Controlled Objects or use the station's Auto Collect Controlled Objects command.");
            }

            if (root.TryGetComponent(out TutorialSign sign))
            {
                Bind(sign, "tutorialUI", "Tutorial Sign UI", null,
                    () => FindUnique<TutorialSignUI>(scene, "Tutorial Sign UI", notes));
                var signSettings = new SerializedObject(sign);
                if (signSettings.FindProperty("unlockManualLightControl").boolValue
                    || signSettings.FindProperty("disableLightAutoFollow").boolValue)
                    Bind(sign, "lightSourceController", "Light Source Controller", null,
                        () => FindUnique<LightSourceController>(scene, "Light Source Controller", notes));
                if (kind == Kind.Checkpoint)
                    notes.Add("Verify the Player Respawn Controller's Gameplay Area and checkpoint snapshot references.");
                else
                    notes.Add("Enter the tutorial title and text in the Inspector.");
            }

            if (root.TryGetComponent(out GoalTrigger goal))
            {
                Bind(goal, "starCollectionManager", "Star Collection Manager", null,
                    () => FindUnique<StarCollectionManager>(scene, "Star Collection Manager", notes));
                Bind(goal, "goalCompleteUI", "Goal Complete UI", null,
                    () => FindUnique<GoalCompleteUI>(scene, "Goal Complete UI", notes));
                Bind(goal, "starHUD", "Star HUD", null,
                    () => FindUnique<StarHUD>(scene, "Star HUD", notes, optional: true));
            }
        }

        internal static bool BindAlignmentSceneReferences(ShadowStarMatcher matcher, GameObject selected,
            List<string> notes, bool withUndo, ShadowSystem system = null)
        {
            Scene scene = matcher.gameObject.scene;
            var settings = new SerializedObject(matcher);
            var systemProperty = settings.FindProperty("shadowSystem");
            if (systemProperty.objectReferenceValue == null)
                systemProperty.objectReferenceValue = withUndo ? FindUnique<ShadowSystem>(scene, "Shadow System", notes) : system;

            if (settings.FindProperty("matchMode").intValue == (int)ShadowStarMatcher.MatchMode.HoleCenter)
            {
                var sourceProperty = settings.FindProperty("sourceShadowCaster");
                var source = sourceProperty.objectReferenceValue as ShadowCaster;
                var center = settings.FindProperty("sourceHoleCenter");
                if (source == null)
                {
                    var existingCenter = center.objectReferenceValue as Transform;
                    source = existingCenter != null ? existingCenter.GetComponentInParent<ShadowCaster>()
                        : FindSourceCaster(scene, selected, notes);
                    if (source != null) sourceProperty.objectReferenceValue = source;
                    else notes.Add($"{matcher.name}: assign Source Shadow Caster.");
                }
                if (source != null && center.objectReferenceValue == null)
                {
                    Transform holeCenter = source.transform.Find("HoleCenter");
                    if (holeCenter != null) center.objectReferenceValue = holeCenter;
                    else notes.Add($"{matcher.name}: assign Source Hole Center.");
                }
            }
            else if (!withUndo)
                notes.Add("Assign the source caster and ordered outline points for this alignment puzzle.");

            bool changed = Apply(settings, withUndo);
            if (withUndo && matcher.TryGetComponent(out StarCollectible star))
            {
                var starSettings = new SerializedObject(star);
                var manager = starSettings.FindProperty("collectionManager");
                if (manager.objectReferenceValue == null)
                {
                    var unique = FindUnique<StarCollectionManager>(scene, "Star Collection Manager", notes);
                    if (unique != null)
                    {
                        manager.objectReferenceValue = unique;
                        changed |= Apply(starSettings, true);
                    }
                }
            }
            return changed;
        }

        private static ShadowCaster FindSourceCaster(Scene scene, GameObject selected, List<string> notes)
        {
            var panel = selected != null ? selected.GetComponentInParent<StarCutoutPanel>() : null;
            if (panel == null || !panel.isActiveAndEnabled)
                panel = FindUnique<StarCutoutPanel>(scene, "Star Cutout Panel", notes);
            return panel != null ? panel.GetComponent<ShadowCaster>() : null;
        }

        private static T FindUnique<T>(Scene scene, string label, List<string> notes, bool optional = false) where T : Behaviour
        {
            List<T> candidates = LevelToolkitScene.Find<T>(scene);
            if (candidates.Count == 1 && candidates[0].isActiveAndEnabled) return candidates[0];
            if (notes == null) return null;
            if (candidates.Count > 1)
                notes.Add($"Multiple {label} components exist. Choose the intended reference in the Inspector.");
            else if (candidates.Count == 1 && !optional)
                notes.Add($"The scene's {label} is inactive or disabled. Verify the intended reference.");
            else if (candidates.Count == 0 && !optional)
                notes.Add($"No {label} exists in this scene.");
            return null;
        }

        private static T Bind<T>(Component component, string field, string label, List<string> notes,
            Func<T> resolve) where T : Object
        {
            var settings = new SerializedObject(component);
            SerializedProperty property = settings.FindProperty(field);
            if (property.objectReferenceValue is T assigned && assigned != null) return assigned;
            T candidate = resolve();
            if (candidate != null)
            {
                property.objectReferenceValue = candidate;
                Apply(settings);
            }
            else if (notes != null)
            {
                notes.Add($"Assign {label} on {ObjectNames.NicifyVariableName(component.GetType().Name)}.");
            }
            return candidate;
        }

        internal static bool Apply(SerializedObject settings, bool withUndo = false)
        {
            bool changed = withUndo ? settings.ApplyModifiedProperties() : settings.ApplyModifiedPropertiesWithoutUndo();
            if (changed && PrefabUtility.IsPartOfPrefabInstance(settings.targetObject))
                PrefabUtility.RecordPrefabInstancePropertyModifications(settings.targetObject);
            return changed;
        }
    }
}
