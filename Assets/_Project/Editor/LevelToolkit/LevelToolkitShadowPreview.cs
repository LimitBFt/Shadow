using System;
using System.Collections.Generic;
using ShadowPath.Lighting;
using ShadowPath.Shadow;
using ShadowPath.Stars;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace ShadowPath.Editor.Levels
{
    internal sealed class LevelToolkitShadowPreview : IDisposable
    {
        private enum Scope { SelectedCasters, AllCasters }
        private enum LightMode { SceneLight, VirtualLight }

        private readonly struct CasterOutline
        {
            internal readonly Vector3[] Points;
            internal readonly bool Registered;

            internal CasterOutline(Vector3[] points, bool registered)
            {
                Points = points;
                Registered = registered;
            }
        }

        private readonly struct HoleOutline
        {
            internal readonly Vector3[] Points;
            internal readonly Vector3 Center;
            internal HoleOutline(Vector3[] points, Vector3 center)
            {
                Points = points;
                Center = center;
            }
        }

        private readonly struct MatchOutline
        {
            internal readonly float Radius;
            internal readonly Vector3 Center;
            internal readonly Vector3[] Edges;
            internal MatchOutline(float radius, Vector3 center, Vector3[] edges)
            {
                Radius = radius;
                Center = center;
                Edges = edges;
            }
        }

        private static readonly Color ShadowColor = new Color(.29f, .59f, 1f, .95f);
        private static readonly Color UnregisteredColor = new Color(.65f, .69f, .75f, .7f);
        private static readonly Color HoleColor = new Color(.4f, 1f, .77f, 1f);
        private static readonly Color StarColor = new Color(1f, .72f, .24f, 1f);
        private static readonly Color VirtualLightColor = new Color(.24f, .72f, 1f);
        private readonly LevelToolkitLightPreview lightPreview = new LevelToolkitLightPreview();
        private readonly LevelToolkitBookmarkPanel bookmarks = new LevelToolkitBookmarkPanel();
        private readonly LevelToolkitVisualProfile profiles = new LevelToolkitVisualProfile();
        private readonly Dictionary<Mesh, Vector3[]> vertices = new Dictionary<Mesh, Vector3[]>();
        private readonly Dictionary<Transform, Matrix4x4> trackedTransforms = new Dictionary<Transform, Matrix4x4>();
        private readonly List<CasterOutline> outlines = new List<CasterOutline>();
        private readonly List<HoleOutline> holes = new List<HoleOutline>();
        private readonly List<MatchOutline> matches = new List<MatchOutline>();
        private readonly HashSet<ShadowCaster> includedCasters = new HashSet<ShadowCaster>();
        private readonly HashSet<ShadowCaster> runtimeCasters = new HashSet<ShadowCaster>();
        private readonly List<Vector2> projected = new List<Vector2>();
        private readonly List<Vector2> hull = new List<Vector2>();
        private readonly Vector2[] holeLocal = new Vector2[StarCutoutPanel.HolePointCount];
        private readonly Vector3[] triangle = new Vector3[3];
        private readonly Action repaintWindow;
        private List<ShadowCaster> casters = new List<ShadowCaster>();
        private List<ShadowStarMatcher> matchers = new List<ShadowStarMatcher>();
        private List<LightGameplayArea> areas = new List<LightGameplayArea>();
        private Collider[] hits = Array.Empty<Collider>();
        private Scene scene;
        private Scope scope;
        private LightMode lightMode = LightMode.VirtualLight;
        private Vector3? previewLightPosition;
        private ShadowSystem previewLightSystem;
        private LevelToolkitProjection sceneProjection;
        private bool enabled;
        private bool alignmentTab;
        private bool dirtyIndex = true;
        private bool dirtyGeometry = true;
        private bool fillAlignment = true;
        private bool saturation;
        private LevelToolkitProjection projection;
        private string status;

        internal List<ShadowSystem> Systems { get; private set; } = new List<ShadowSystem>();
        internal IReadOnlyList<ShadowStarMatcher> Matchers => matchers;
        internal ShadowSystem SelectedSystem { get; private set; }
        internal LevelToolkitAlignment Alignment { get; } = new LevelToolkitAlignment();
        internal bool UsesVirtualLight => lightMode == LightMode.VirtualLight;
        internal Vector3? StoredVirtualLightPosition => previewLightPosition;
        private Vector3? LightPositionOverride => UsesVirtualLight ? previewLightPosition : null;

        internal LevelToolkitShadowPreview(Action repaintWindow)
        {
            this.repaintWindow = repaintWindow;
            EditorApplication.update += Update;
            EditorApplication.hierarchyChanged += InvalidateIndex;
            EditorApplication.projectChanged += InvalidateAssets;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            Selection.selectionChanged += OnSelectionChanged;
            Undo.undoRedoPerformed += InvalidateIndex;
            EditorSceneManager.sceneSaved += OnSceneSaved;
            ObjectChangeEvents.changesPublished += OnObjectChanges;
            SceneView.duringSceneGui += DrawScene;
        }

        public void Dispose()
        {
            EditorApplication.update -= Update;
            EditorApplication.hierarchyChanged -= InvalidateIndex;
            EditorApplication.projectChanged -= InvalidateAssets;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            Selection.selectionChanged -= OnSelectionChanged;
            Undo.undoRedoPerformed -= InvalidateIndex;
            EditorSceneManager.sceneSaved -= OnSceneSaved;
            ObjectChangeEvents.changesPublished -= OnObjectChanges;
            SceneView.duringSceneGui -= DrawScene;
            SceneView.RepaintAll();
        }

        internal void SetAlignmentTab(bool showAlignment)
        {
            if (alignmentTab == showAlignment) return;
            alignmentTab = showAlignment;
            dirtyGeometry = true;
            if (showAlignment) fillAlignment = true;
            SceneView.RepaintAll();
        }

        internal void DrawControls(Scene current)
        {
            PrepareIndex(current);
            EditorGUILayout.HelpBox("Geometric preview only, not URP shadow rendering. Blue marks casters in the current Edit Mode physics query or manual list. Gray shows the other projections. Teal traces the real aperture separately from the convex caster hull.", MessageType.Info);
            EditorGUI.BeginChangeCheck();
            enabled = EditorGUILayout.Toggle("Preview Enable", enabled);
            scope = (Scope)EditorGUILayout.EnumPopup("Casters", scope);
            var system = (ShadowSystem)EditorGUILayout.ObjectField("Shadow System", SelectedSystem, typeof(ShadowSystem), true);
            if (system == null || (system.gameObject.scene == current && system.isActiveAndEnabled)) SelectedSystem = system;
            if (EditorGUI.EndChangeCheck())
            {
                RefreshLightContext(out _);
                dirtyGeometry = true;
                SceneView.RepaintAll();
            }
            DrawLightControls();
            if (enabled && status != null) EditorGUILayout.HelpBox(status, MessageType.Warning);
            if (enabled && projection.IsValid && lightPreview.Status != null)
                EditorGUILayout.HelpBox(lightPreview.Status, MessageType.Info);
            EditorGUILayout.Space();
            bookmarks.Draw(current, this);
        }

        internal void DrawAlignment(Scene current)
        {
            PrepareIndex(current);
            if (fillAlignment)
            {
                Alignment.UseSelection(scene, this, false);
                fillAlignment = false;
                RefreshAlignment();
            }
            EditorGUI.BeginChangeCheck();
            enabled = EditorGUILayout.Toggle("Preview Enable", enabled);
            if (EditorGUI.EndChangeCheck())
            {
                dirtyGeometry = true;
                SceneView.RepaintAll();
            }
            DrawLightControls();
            Alignment.Draw(current, this);
        }

        private void DrawLightControls()
        {
            var mode = (LightMode)EditorGUILayout.EnumPopup("Preview Light Mode", lightMode);
            if (mode != lightMode)
            {
                lightMode = mode;
                RefreshAlignment();
                repaintWindow();
            }
            if (!UsesVirtualLight) return;

            EditorGUILayout.HelpBox("Virtual Light is a geometry-only editing tool. Distances to the scene player are hypothetical.", MessageType.Info);
            if (previewLightPosition is Vector3 position)
            {
                Vector3 input = EditorGUILayout.Vector3Field("Preview Light Position", position);
                SetPreviewLightPosition(input);
            }
            else
                EditorGUILayout.HelpBox("Enable the preview with a configured Shadow System, or assign a Light Source in Star Alignment to initialize the position.", MessageType.Info);

            if (GUILayout.Button("Copy Scene Light Position"))
            {
                RefreshLightContext(out _);
                Transform reference = SceneLightReference();
                if (reference != null) SetPreviewLightPosition(reference.position);
            }

            GameObject selected = Selection.activeGameObject;
            var context = alignmentTab && Alignment.Projection.IsValid ? Alignment.Projection : sceneProjection;
            using (new EditorGUI.DisabledScope(selected == null || selected.scene != scene || !context.IsValid
                || !previewLightPosition.HasValue))
                if (GUILayout.Button("Move Preview Light to Selection"))
                    MoveLightToSelection(context, selected);

            using (new EditorGUI.DisabledScope(SceneView.lastActiveSceneView == null || !previewLightPosition.HasValue))
                if (GUILayout.Button("Frame Preview Light")) FramePreviewLight();
        }

        private void FramePreviewLight()
        {
            SceneView view = SceneView.lastActiveSceneView;
            if (view != null && previewLightPosition is Vector3 position)
                view.Frame(new Bounds(position, Vector3.one * 2f), false);
        }

        internal Vector3? BookmarkPosition(ShadowSystem system, bool allowSceneLight)
        {
            if (!CanUseBookmark(system) || (!UsesVirtualLight && !allowSceneLight)) return null;
            if (UsesVirtualLight && ReferenceEquals(previewLightSystem, system) && previewLightPosition.HasValue)
                return previewLightPosition;

            RefreshLightContext(out _);
            if (UsesVirtualLight) return previewLightPosition;
            return sceneProjection.LightSource != null && LevelToolkitBookmarkStore.IsFinite(sceneProjection.LightPosition)
                ? sceneProjection.LightPosition : null;
        }

        internal bool RestoreBookmarkPosition(ShadowSystem system, Vector3 position, bool frame, bool enablePreview = true)
        {
            if (!CanUseBookmark(system) || !LevelToolkitBookmarkStore.IsFinite(position)) return false;
            RefreshLightContext(out _);
            lightMode = LightMode.VirtualLight;
            if (enablePreview) enabled = true;
            SetPreviewLightPosition(position);
            dirtyGeometry = true;
            repaintWindow();
            SceneView.RepaintAll();
            if (frame) FramePreviewLight();
            return true;
        }

        private bool CanUseBookmark(ShadowSystem system) => system != null && system.gameObject.scene == scene
            && scene == SceneManager.GetActiveScene()
            && LevelToolkitScene.CanWork(scene) && system == ResolveSystem();

        private void MoveLightToSelection(LevelToolkitProjection context, GameObject selected)
        {
            const float clearance = .5f;
            var caster = selected.GetComponentInParent<ShadowCaster>();
            Transform anchor = caster != null ? caster.transform : selected.transform;
            float depth = Vector3.Dot(previewLightPosition.Value - context.Origin, context.Normal);
            float realDepth = Vector3.Dot(context.LightSource.position - context.Origin, context.Normal);
            float anchorDepth = Vector3.Dot(anchor.position - context.Origin, context.Normal);
            float side = Mathf.Abs(depth) > 0.0001f ? Mathf.Sign(depth) : realDepth > 0f ? 1f : -1f;
            if (caster != null && Mathf.Abs(anchorDepth) > 0.0001f) side = Mathf.Sign(anchorDepth);
            float requiredDepth = anchorDepth * side;
            if (caster != null && caster.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null)
            {
                Bounds local = filter.sharedMesh.bounds;
                Matrix4x4 matrix = filter.transform.localToWorldMatrix;
                float extent = Mathf.Abs(Vector3.Dot(context.Normal, matrix.MultiplyVector(Vector3.right * local.extents.x)))
                    + Mathf.Abs(Vector3.Dot(context.Normal, matrix.MultiplyVector(Vector3.up * local.extents.y)))
                    + Mathf.Abs(Vector3.Dot(context.Normal, matrix.MultiplyVector(Vector3.forward * local.extents.z)));
                requiredDepth = Mathf.Max(requiredDepth,
                    Vector3.Dot(matrix.MultiplyPoint3x4(local.center) - context.Origin, context.Normal) * side + extent);
            }
            foreach (Renderer renderer in anchor.GetComponentsInChildren<Renderer>())
                requiredDepth = Mathf.Max(requiredDepth, OutermostDepth(renderer.bounds));
            foreach (Collider collider in anchor.GetComponentsInChildren<Collider>())
                if (collider.enabled) requiredDepth = Mathf.Max(requiredDepth, OutermostDepth(collider.bounds));

            float safeDepth = Mathf.Max(Mathf.Abs(depth), Mathf.Max(clearance, requiredDepth + clearance));
            Vector3 center = context.ToWorld(context.ToPlane(anchor.position));
            SetPreviewLightPosition(center + context.Normal * (side * safeDepth));

            float OutermostDepth(Bounds bounds)
            {
                Vector3 n = context.Normal;
                Vector3 extent = bounds.extents;
                return Vector3.Dot(bounds.center - context.Origin, n) * side
                    + Mathf.Abs(n.x) * extent.x + Mathf.Abs(n.y) * extent.y + Mathf.Abs(n.z) * extent.z;
            }
        }

        private void SetPreviewLightPosition(Vector3 position)
        {
            if ((previewLightPosition is Vector3 previous && previous.Equals(position)) || !LevelToolkitProjection.Finite(position.x)
                || !LevelToolkitProjection.Finite(position.y) || !LevelToolkitProjection.Finite(position.z)) return;
            previewLightPosition = position;
            if (alignmentTab) Alignment.Refresh(profiles, LightPositionOverride);
            dirtyGeometry = true;
            repaintWindow();
            SceneView.RepaintAll();
        }

        internal void RefreshAlignment()
        {
            RefreshLightContext(out _);
            Alignment.Refresh(profiles, LightPositionOverride);
            dirtyGeometry = true;
            SceneView.RepaintAll();
        }

        private void InvalidateIndex() => dirtyIndex = dirtyGeometry = true;
        private void OnSceneSaved(Scene savedScene)
        {
            if (savedScene == scene) InvalidateIndex();
        }

        private void InvalidateAssets()
        {
            profiles.Clear();
            vertices.Clear();
            foreach (ShadowCaster caster in casters)
                if (caster != null) caster.InvalidateSurfaceGeometry();
            dirtyGeometry = true;
        }

        private void OnSelectionChanged()
        {
            fillAlignment = true;
            dirtyGeometry = true;
        }

        private void OnPlayModeChanged(PlayModeStateChange state)
        {
            InvalidateIndex();
            SceneView.RepaintAll();
        }

        private void OnObjectChanges(ref ObjectChangeEventStream stream)
        {
            dirtyGeometry = true;
            for (int i = 0; i < stream.length; i++)
            {
                ObjectChangeKind kind = stream.GetEventType(i);
                if (kind == ObjectChangeKind.ChangeGameObjectOrComponentProperties) continue;
                if (kind == ObjectChangeKind.ChangeAssetObjectProperties)
                {
                    InvalidateAssets();
                    continue;
                }
                dirtyIndex = true;
            }
        }

        private void PrepareIndex(Scene current)
        {
            if (scene != current)
            {
                scene = current;
                SelectedSystem = null;
                sceneProjection = default;
                previewLightPosition = null;
                previewLightSystem = null;
                Alignment.Reset();
                InvalidateAssets();
                InvalidateIndex();
                fillAlignment = true;
            }
            if (!dirtyIndex) return;
            Systems = LevelToolkitScene.Find<ShadowSystem>(scene);
            casters = LevelToolkitScene.Find<ShadowCaster>(scene);
            matchers = LevelToolkitScene.Find<ShadowStarMatcher>(scene);
            areas = LevelToolkitScene.Find<LightGameplayArea>(scene);
            dirtyIndex = false;
        }

        private void Update()
        {
            Scene current = SceneManager.GetActiveScene();
            if ((!enabled && !alignmentTab) || !LevelToolkitScene.CanWork(current)) return;
            if (!dirtyGeometry && !dirtyIndex && scene == current && !TransformsChanged()) return;

            PrepareIndex(current);
            trackedTransforms.Clear();
            if (fillAlignment && alignmentTab)
            {
                Alignment.UseSelection(scene, this, false);
                fillAlignment = false;
            }
            ShadowSystem system = RefreshLightContext(out Light detectionLight);
            if (alignmentTab) Alignment.Refresh(profiles, LightPositionOverride, Track);
            if (enabled) RebuildPreview(system, detectionLight);
            dirtyGeometry = false;
            repaintWindow();
            if (enabled) SceneView.RepaintAll();
        }

        private void Track(Transform transform)
        {
            if (transform != null) trackedTransforms[transform] = transform.localToWorldMatrix;
        }

        private bool TransformsChanged()
        {
            foreach (var entry in trackedTransforms)
                if (entry.Key == null || entry.Key.localToWorldMatrix != entry.Value) return true;
            return false;
        }

        internal ShadowSystem ResolveSystem()
        {
            if (SelectedSystem != null && SelectedSystem.isActiveAndEnabled) return SelectedSystem;
            ShadowSystem system = null;
            foreach (ShadowSystem candidate in Systems)
            {
                if (candidate == null || !candidate.isActiveAndEnabled) continue;
                if (system != null) return null;
                system = candidate;
            }
            return system;
        }

        private ShadowSystem RefreshLightContext(out Light detectionLight)
        {
            ShadowSystem system = ResolveSystem();
            sceneProjection = LevelToolkitProjection.ForSystem(system, out detectionLight);
            // The effective Shadow System identifies the window's virtual pose, even when selected implicitly.
            if (!ReferenceEquals(previewLightSystem, system))
            {
                previewLightSystem = system;
                previewLightPosition = null;
            }
            Transform reference = SceneLightReference();
            if (UsesVirtualLight && !previewLightPosition.HasValue && reference != null)
                previewLightPosition = reference.position;
            return system;
        }

        private Transform SceneLightReference() =>
            sceneProjection.LightSource != null ? sceneProjection.LightSource : Alignment.SceneLightSource;

        private void RebuildPreview(ShadowSystem system, Light detectionLight)
        {
            outlines.Clear();
            holes.Clear();
            matches.Clear();
            includedCasters.Clear();
            status = null;
            projection = sceneProjection.WithLightPosition(LightPositionOverride);
            if (!projection.IsValid)
            {
                status = "Choose an active Shadow System with a valid projection light and plane.";
                return;
            }

            Track(projection.LightSource);
            Track(projection.Plane);
            var settings = new SerializedObject(system);
            RefreshRegistration(settings, detectionLight);
            if (saturation) status = "The preview query reached the configured caster buffer limit. Results can be incomplete.";
            lightPreview.Refresh(projection, detectionLight,
                LevelToolkitScene.Reference<Light>(settings, "sourceLight"), areas, Track);

            GameObject[] selection = Selection.gameObjects;
            foreach (ShadowStarMatcher matcher in matchers)
            {
                if (!matcher.isActiveAndEnabled) continue;
                var matcherSettings = new SerializedObject(matcher);
                var source = LevelToolkitScene.Reference<ShadowCaster>(matcherSettings, "sourceShadowCaster");
                if (scope == Scope.SelectedCasters && InSelection(matcher.transform, selection) && source != null
                    && source.gameObject.scene == scene)
                    includedCasters.Add(source);
            }
            float epsilon = settings.FindProperty("hullEpsilon").floatValue;
            foreach (ShadowCaster caster in casters)
            {
                if (!caster.isActiveAndEnabled || (scope == Scope.SelectedCasters
                    && !includedCasters.Contains(caster) && !InSelection(caster.transform, selection))) continue;
                includedCasters.Add(caster);
                BuildCaster(caster, epsilon);
            }

            foreach (ShadowStarMatcher matcher in matchers)
                if (matcher.isActiveAndEnabled)
                    BuildMatch(matcher, system, selection);
        }

        private void RefreshRegistration(SerializedObject system, Light detectionLight)
        {
            runtimeCasters.Clear();
            saturation = false;
            if (!LevelToolkitScene.AutoDetect(system))
            {
                SerializedProperty list = system.FindProperty("shadowCasters");
                for (int i = 0; i < list.arraySize; i++)
                    if (list.GetArrayElementAtIndex(i).objectReferenceValue is ShadowCaster caster && caster != null)
                        runtimeCasters.Add(caster);
                return;
            }

            int size = Mathf.Max(8, system.FindProperty("detectionBufferSize").intValue);
            if (hits.Length != size) hits = new Collider[size];
            int count = scene.GetPhysicsScene().OverlapSphere(projection.LightPosition, detectionLight.range, hits,
                LevelToolkitScene.CasterMask(system), QueryTriggerInteraction.Ignore);
            saturation = count == hits.Length;
            for (int i = 0; i < count; i++)
            {
                Collider collider = hits[i];
                if (collider != null && collider.GetComponentInParent<ShadowCaster>() is ShadowCaster caster && caster != null)
                    runtimeCasters.Add(caster);
                hits[i] = null;
            }
        }

        private void BuildCaster(ShadowCaster caster, float epsilon)
        {
            projected.Clear();
            Track(caster.transform);
            if (!caster.AllowsProjection(projection.LightPosition, out _)) return;
            epsilon = caster.ProjectionHullEpsilon(epsilon);
            if (caster.TryGetComponent(out StarCutoutPanel panel) && panel.isActiveAndEnabled)
            {
                Vector3 half = panel.GeometrySize * .5f;
                for (int i = 0; i < 8; i++)
                    AddProjected(panel.transform, new Vector3((i & 1) == 0 ? -half.x : half.x,
                        (i & 2) == 0 ? -half.y : half.y, (i & 4) == 0 ? -half.z : half.z));

                var aperture = new Vector3[StarCutoutPanel.HolePointCount];
                Track(panel.transform.Find("HoleCenter"));
                if (projection.TryProjectHole(panel, holeLocal, aperture, out Vector3 center))
                    holes.Add(new HoleOutline(aperture, center));
            }
            else
            {
                MeshFilter filter = caster.GetComponent<MeshFilter>();
                Mesh mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null || !mesh.isReadable) return;
                if (!vertices.TryGetValue(mesh, out Vector3[] points))
                {
                    points = mesh.vertices;
                    vertices.Add(mesh, points);
                }
                foreach (Vector3 vertex in points) AddProjected(filter.transform, vertex);
            }

            if (ConvexHull2D.Calculate(projected, hull, epsilon) != ConvexHullResult.Success) return;
            var loop = new Vector3[hull.Count];
            for (int i = 0; i < hull.Count; i++) loop[i] = projection.ToWorld(hull[i]);
            outlines.Add(new CasterOutline(loop, runtimeCasters.Contains(caster)));
        }

        private void AddProjected(Transform transform, Vector3 point)
        {
            if (projection.TryProject(transform.TransformPoint(point), out Vector3 world))
                projected.Add(projection.ToPlane(world));
        }

        private void BuildMatch(ShadowStarMatcher matcher, ShadowSystem system, GameObject[] selection)
        {
            var settings = new SerializedObject(matcher);
            if (settings.FindProperty("matchMode").intValue != (int)ShadowStarMatcher.MatchMode.HoleCenter) return;
            var configuredSystem = LevelToolkitScene.Reference<ShadowSystem>(settings, "shadowSystem");
            if (configuredSystem != null && configuredSystem != system) return;
            var caster = LevelToolkitScene.Reference<ShadowCaster>(settings, "sourceShadowCaster");
            if (scope == Scope.SelectedCasters && (caster == null || !includedCasters.Contains(caster))
                && !InSelection(matcher.transform, selection)) return;
            var target = LevelToolkitScene.Reference<StarCollectible>(settings, "targetStar");
            if (target == null) target = matcher.GetComponent<StarCollectible>();
            if (target == null) return;

            var overrideCenter = LevelToolkitScene.Reference<Transform>(settings, "targetCenterOverride");
            Track(overrideCenter != null ? overrideCenter : target.transform);
            Vector3 position = overrideCenter != null ? overrideCenter.position : target.transform.position;
            float radius = settings.FindProperty("matchRadius").floatValue;
            Vector3[] edges = null;
            GameObject visual = LevelToolkitScene.Reference<GameObject>(settings, "lockedVisual");
            bool hasVisual = profiles.TryGet(visual, out Renderer renderer, out Vector3[] localEdges);
            if (!hasVisual)
            {
                visual = LevelToolkitScene.Reference<GameObject>(settings, "unlockedVisual");
                hasVisual = profiles.TryGet(visual, out renderer, out localEdges);
            }
            if (hasVisual)
            {
                Track(renderer.transform);
                edges = LevelToolkitVisualProfile.ProjectEdges(projection, visual, renderer, localEdges, visual.transform.localScale);
            }

            matches.Add(new MatchOutline(radius, projection.ToWorld(projection.ToPlane(position)), edges));
        }

        private static bool InSelection(Transform item, GameObject[] selection)
        {
            foreach (GameObject candidate in selection)
                if (candidate != null && (item.IsChildOf(candidate.transform) || candidate.transform.IsChildOf(item)))
                    return true;
            return false;
        }

        private void DrawScene(SceneView view)
        {
            if (!enabled || scene != SceneManager.GetActiveScene()
                || !LevelToolkitScene.CanWork(scene)) return;

            if (LightPositionOverride is Vector3 position)
            {
                using (new Handles.DrawingScope(VirtualLightColor))
                {
                    EditorGUI.BeginChangeCheck();
                    Vector3 moved = Handles.PositionHandle(position, Quaternion.identity);
                    if (EditorGUI.EndChangeCheck()) SetPreviewLightPosition(moved);
                }
            }
            if (Event.current.type != EventType.Repaint) return;

            CompareFunction previousDepth = Handles.zTest;
            Color previousColor = Handles.color;
            Handles.zTest = CompareFunction.Always;
            try
            {
                if (LightPositionOverride is Vector3 marker)
                {
                    Handles.color = VirtualLightColor;
                    float size = HandleUtility.GetHandleSize(marker);
                    if (view.camera != null)
                        Handles.DrawWireDisc(marker, view.camera.transform.forward, size * .15f, 2f);
                    Handles.Label(marker + Vector3.up * size * .22f, "Virtual Preview Light");
                }
                if (projection.IsValid)
                {
                    foreach (CasterOutline outline in outlines)
                    {
                        Color color = outline.Registered ? ShadowColor : UnregisteredColor;
                        Handles.color = new Color(color.r, color.g, color.b, .13f);
                        Handles.DrawAAConvexPolygon(outline.Points);
                        DrawLoop(outline.Points, color);
                    }
                    foreach (HoleOutline hole in holes) DrawHole(hole.Points, hole.Center);
                    foreach (MatchOutline match in matches) DrawMatch(projection, match.Center, match.Radius, match.Edges);
                    lightPreview.Draw(projection);
                }

                if (!alignmentTab || !Alignment.Projection.IsValid) return;
                if (Alignment.HasAperture) DrawHole(Alignment.Aperture, Alignment.Center);
                else if (Alignment.HasCenter) DrawCenter(Alignment.Center);
                DrawMatch(Alignment.Projection, Alignment.MatchCenter, Alignment.MatchRadius, Alignment.TargetEdges);
            }
            finally
            {
                Handles.color = previousColor;
                Handles.zTest = previousDepth;
            }
        }

        private void DrawHole(Vector3[] loop, Vector3 center)
        {
            Handles.color = new Color(HoleColor.r, HoleColor.g, HoleColor.b, .12f);
            triangle[0] = center;
            for (int i = 0; i < loop.Length; i++)
            {
                triangle[1] = loop[i];
                triangle[2] = loop[(i + 1) % loop.Length];
                Handles.DrawAAConvexPolygon(triangle);
            }
            DrawLoop(loop, HoleColor);
            DrawCenter(center);
        }

        private static void DrawCenter(Vector3 center)
        {
            Handles.color = HoleColor;
            Handles.DotHandleCap(0, center, Quaternion.identity, HandleUtility.GetHandleSize(center) * .045f, EventType.Repaint);
            Handles.Label(center, "Projected hole center");
        }

        private static void DrawLoop(Vector3[] loop, Color color)
        {
            Handles.color = color;
            for (int i = 0; i < loop.Length; i++)
                Handles.DrawLine(loop[i], loop[(i + 1) % loop.Length], 2f);
        }

        private static void DrawMatch(LevelToolkitProjection context, Vector3 center, float radius, Vector3[] edges)
        {
            Handles.color = StarColor;
            if (edges != null)
                for (int i = 0; i < edges.Length; i += 2) Handles.DrawLine(edges[i], edges[i + 1], 2f);
            if (!LevelToolkitProjection.Finite(radius) || radius < 0f) return;
            if (radius > 0f) Handles.DrawWireDisc(center, context.Normal, radius, 2f);
            Handles.DotHandleCap(0, center, Quaternion.identity, HandleUtility.GetHandleSize(center) * .035f, EventType.Repaint);
            Handles.Label(center + context.Right * radius, $"Match Radius · {radius:F2} m");
        }
    }
}
