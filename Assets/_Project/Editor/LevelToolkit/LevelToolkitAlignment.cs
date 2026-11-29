using System;
using System.Collections.Generic;
using ShadowPath.Shadow;
using ShadowPath.Stars;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ShadowPath.Editor.Levels
{
    internal sealed class LevelToolkitAlignment
    {
        private readonly Vector2[] localHole = new Vector2[StarCutoutPanel.HolePointCount];
        internal readonly Vector3[] Aperture = new Vector3[StarCutoutPanel.HolePointCount];
        private Transform light;
        private Transform plane;
        private StarCutoutPanel source;
        private StarCollectible target;

        internal Transform SceneLightSource => light;
        internal LevelToolkitProjection Projection { get; private set; }
        internal bool HasCenter { get; private set; }
        internal bool HasAperture { get; private set; }
        internal Vector3 Center { get; private set; }
        internal Vector3[] TargetEdges { get; private set; }
        internal Vector3 MatchCenter { get; private set; }
        internal float MatchRadius { get; private set; } = -1f;

        private GameObject locked;
        private GameObject unlocked;
        private Vector3 lockedScale;
        private Vector3 unlockedScale;
        private Vector3 snapPosition;
        private Vector2 projectedSize;
        private float outerRadius;
        private bool hasOuterRadius;
        private bool canSnap;
        private bool canFit;
        private string visualMessage;
        private string centerMessage;
        private string referencesMessage;
        private string bindingMessage;

        internal void Reset()
        {
            light = null;
            plane = null;
            source = null;
            target = null;
            bindingMessage = null;
            HasCenter = HasAperture = false;
            TargetEdges = null;
            MatchRadius = -1f;
        }

        internal void UseSelection(Scene scene, LevelToolkitShadowPreview preview, bool replace)
        {
            GameObject selected = Selection.activeGameObject;
            if (selected != null && selected.scene == scene)
            {
                var selectedStar = selected.GetComponentInParent<StarCollectible>();
                var selectedPanel = selected.GetComponentInParent<StarCutoutPanel>();
                if (selectedStar != null && (target == null || replace)) target = selectedStar;
                if (selectedPanel != null && (source == null || replace)) source = selectedPanel;
                if (selectedPanel != null && (target == null || replace))
                {
                    var matchedStar = FindStarForPanel(selectedPanel, preview.Matchers);
                    if (matchedStar != null) target = matchedStar;
                }
            }

            ShadowSystem system = null;
            if (target != null && target.TryGetComponent(out ShadowStarMatcher matcher))
            {
                var settings = new SerializedObject(matcher);
                system = LevelToolkitScene.Reference<ShadowSystem>(settings, "shadowSystem");
                var caster = LevelToolkitScene.Reference<ShadowCaster>(settings, "sourceShadowCaster");
                var panel = caster != null ? caster.GetComponent<StarCutoutPanel>() : null;
                bool selectedPanel = selected != null && selected.scene == scene
                    && selected.GetComponentInParent<StarCutoutPanel>() != null;
                if (panel != null && (source == null || (replace && !selectedPanel))) source = panel;
            }

            if (system == null)
            {
                if (selected != null && selected.scene == scene)
                    system = selected.GetComponentInParent<ShadowSystem>();
                if (system == null) system = preview.SelectedSystem;
                if (system == null)
                {
                    foreach (ShadowSystem candidate in preview.Systems)
                    {
                        if (!candidate.isActiveAndEnabled) continue;
                        if (system != null)
                        {
                            system = null;
                            break;
                        }
                        system = candidate;
                    }
                }
            }

            var context = LevelToolkitProjection.ForSystem(system, out _);
            if (context.IsValid)
            {
                if (light == null || replace) light = context.LightSource;
                if (plane == null || replace) plane = context.Plane;
            }
        }

        private static StarCollectible FindStarForPanel(StarCutoutPanel panel, IReadOnlyList<ShadowStarMatcher> matchers)
        {
            var caster = panel.GetComponent<ShadowCaster>();
            if (caster == null) return null;
            StarCollectible target = null;
            foreach (ShadowStarMatcher matcher in matchers)
            {
                if (!matcher.isActiveAndEnabled) continue;
                var settings = new SerializedObject(matcher);
                if (LevelToolkitScene.Reference<ShadowCaster>(settings, "sourceShadowCaster") != caster) continue;
                var star = matcher.GetComponent<StarCollectible>();
                if (star == null) continue;
                if (target != null) return null;
                target = star;
            }
            return target;
        }

        internal void Draw(Scene scene, LevelToolkitShadowPreview preview)
        {
            EditorGUILayout.HelpBox(preview.UsesVirtualLight
                ? "Virtual Light drives the measurements and alignment actions. Auto Bind uses the real scene light and Shadow System."
                : "Scene Light drives the measurements and alignment actions. Enable Shadow Preview to see the aperture and target in Scene View.",
                MessageType.Info);
            EditorGUI.BeginChangeCheck();
            light = Field(preview.UsesVirtualLight ? "Runtime Light Source" : "Light Source", light, scene);
            plane = Field("Projection Plane", plane, scene);
            source = Field("Source Panel", source, scene);
            target = Field("Target Star", target, scene);
            if (EditorGUI.EndChangeCheck())
            {
                bindingMessage = null;
                preview.RefreshAlignment();
            }
            if (GUILayout.Button("Use Selection / Matcher"))
            {
                UseSelection(scene, preview, true);
                bindingMessage = null;
                preview.RefreshAlignment();
            }

            if (HasCenter) EditorGUILayout.LabelField("Projected Center", Center.ToString("F3"));
            if (HasAperture)
            {
                EditorGUILayout.LabelField("Projected Width", projectedSize.x.ToString("F3"));
                EditorGUILayout.LabelField("Projected Height", projectedSize.y.ToString("F3"));
                if (hasOuterRadius) EditorGUILayout.LabelField("Projected Outer Radius", outerRadius.ToString("F3"));
            }
            else if (source != null && Projection.IsValid)
                EditorGUILayout.HelpBox("The hole center or one of the ten hole vertices could not be projected beyond the panel.", MessageType.Warning);

            if (canFit)
            {
                EditorGUILayout.LabelField("Suggested Visual Scale");
                EditorGUILayout.LabelField("Locked", lockedScale.ToString("F4"));
                EditorGUILayout.LabelField("Unlocked", unlockedScale.ToString("F4"));
            }
            if (visualMessage != null) EditorGUILayout.HelpBox(visualMessage, MessageType.Warning);
            if (centerMessage != null) EditorGUILayout.HelpBox(centerMessage, MessageType.Warning);
            if (referencesMessage != null) EditorGUILayout.HelpBox(referencesMessage, MessageType.Info);

            using (new EditorGUI.DisabledScope(!canSnap))
                if (GUILayout.Button("Snap Target to Projected Center")) Edit(scene, preview, true, false);
            using (new EditorGUI.DisabledScope(!canFit))
                if (GUILayout.Button("Fit Target Visual Size")) Edit(scene, preview, false, true);
            using (new EditorGUI.DisabledScope(!canSnap || !canFit))
                if (GUILayout.Button("Align Position & Size")) Edit(scene, preview, true, true);
            using (new EditorGUI.DisabledScope(!Projection.IsValid || source == null || !TryMatcher(out _, out _)))
                if (GUILayout.Button("Auto Bind Matcher References"))
                {
                    Bind(scene, preview);
                    preview.RefreshAlignment();
                }
            if (bindingMessage != null) EditorGUILayout.HelpBox(bindingMessage, MessageType.Info);
        }

        private static T Field<T>(string label, T current, Scene scene) where T : Component
        {
            var value = (T)EditorGUILayout.ObjectField(label, current, typeof(T), true);
            return value == null || value.gameObject.scene == scene ? value : current;
        }

        internal void Refresh(LevelToolkitVisualProfile profiles, Vector3? previewLightPosition, Action<Transform> track = null)
        {
            Projection = new LevelToolkitProjection(light, plane, previewLightPosition);
            HasCenter = HasAperture = canSnap = canFit = hasOuterRadius = false;
            TargetEdges = null;
            MatchRadius = -1f;
            visualMessage = centerMessage = referencesMessage = null;
            if (!Projection.IsValid) return;
            track?.Invoke(light);
            track?.Invoke(plane);

            if (source != null)
            {
                track?.Invoke(source.transform);
                track?.Invoke(source.transform.Find("HoleCenter"));
                HasCenter = Projection.TryProject(Projection.HoleCenter(source), out Vector3 projectedCenter, true);
                Center = projectedCenter;
                HasAperture = Projection.TryProjectHole(source, localHole, Aperture, out _);
                if (HasAperture)
                {
                    projectedSize = Projection.Size(Aperture);
                    hasOuterRadius = Projection.IsParallel(source) && Projection.TryOuterRadius(Aperture, Center, out outerRadius);
                }
            }

            if (target == null) return;
            track?.Invoke(target.transform);
            bool hasMatcher = TryMatcher(out _, out SerializedObject settings);
            var centerOverride = hasMatcher ? LevelToolkitScene.Reference<Transform>(settings, "targetCenterOverride") : null;
            track?.Invoke(centerOverride);
            Vector3 targetCenter = centerOverride != null ? centerOverride.position : target.transform.position;
            MatchCenter = Projection.ToWorld(Projection.ToPlane(targetCenter));
            if (hasMatcher)
            {
                MatchRadius = settings.FindProperty("matchRadius").floatValue;
                if (!LevelToolkitProjection.Finite(MatchRadius)) MatchRadius = -1f;
            }

            if (HasCenter && (centerOverride == null || centerOverride.IsChildOf(target.transform)))
            {
                snapPosition = target.transform.position + (Center - MatchCenter);
                canSnap = true;
            }
            if (centerOverride != null && !centerOverride.IsChildOf(target.transform))
                centerMessage = "Target Center Override is outside the star. Moving the root cannot move the match center.";

            if (!hasMatcher)
            {
                visualMessage = "Fit Size and Auto Bind require a Hole Center Matcher on the target star.";
                return;
            }
            var lockedVisual = LevelToolkitScene.Reference<GameObject>(settings, "lockedVisual");
            var unlockedVisual = LevelToolkitScene.Reference<GameObject>(settings, "unlockedVisual");
            if (source != null)
            {
                var configured = LevelToolkitScene.Reference<ShadowSystem>(settings, "shadowSystem");
                var current = LevelToolkitProjection.ForSystem(configured, out _);
                if (current.LightSource != light || current.Plane != plane
                    || LevelToolkitScene.Reference<ShadowCaster>(settings, "sourceShadowCaster") != source.GetComponent<ShadowCaster>()
                    || LevelToolkitScene.Reference<Transform>(settings, "sourceHoleCenter") != source.transform.Find("HoleCenter"))
                    referencesMessage = "The Matcher uses different or incomplete source references. Use Auto Bind to apply these fields.";
            }
            locked = lockedVisual;
            unlocked = unlockedVisual;

            bool hasLocked = profiles.TryGet(locked, out Renderer lockedRenderer, out Vector3[] lockedEdges);
            bool hasUnlocked = profiles.TryGet(unlocked, out Renderer unlockedRenderer, out Vector3[] unlockedEdges);
            if (hasLocked) track?.Invoke(lockedRenderer.transform);
            if (hasUnlocked) track?.Invoke(unlockedRenderer.transform);
            if (hasLocked)
                TargetEdges = LevelToolkitVisualProfile.ProjectEdges(Projection, locked, lockedRenderer, lockedEdges, locked.transform.localScale);
            else if (hasUnlocked)
                TargetEdges = LevelToolkitVisualProfile.ProjectEdges(Projection, unlocked, unlockedRenderer, unlockedEdges, unlocked.transform.localScale);

            var starSettings = new SerializedObject(target);
            var collected = LevelToolkitScene.Reference<GameObject>(starSettings, "collectedVisual");
            if (!LevelToolkitGameplaySetup.IsIndependentVisual(target, locked, collected)
                || !LevelToolkitGameplaySetup.IsIndependentVisual(target, unlocked, collected)
                || LevelToolkitGameplaySetup.VisualsOverlap(locked, unlocked) || !hasLocked || !hasUnlocked
                || !LevelToolkitGameplaySetup.HasVisualComponents(locked) || !LevelToolkitGameplaySetup.HasVisualComponents(unlocked))
            {
                visualMessage = "Fit needs two independent visual-only branches, each with one readable MeshRenderer or Simple SpriteRenderer.";
                return;
            }

            // Changing a visual scale must never move the match sample.
            if (centerOverride != null && (centerOverride.IsChildOf(locked.transform) || centerOverride.IsChildOf(unlocked.transform)))
            {
                visualMessage = "Move Target Center Override outside the visual branches before fitting size.";
                return;
            }

            if (!HasAperture) return;
            if (!LevelToolkitVisualProfile.TryFit(Projection, locked, lockedRenderer, lockedEdges, projectedSize, out lockedScale, out var lockedFit)
                || !LevelToolkitVisualProfile.TryFit(Projection, unlocked, unlockedRenderer, unlockedEdges, projectedSize, out unlockedScale, out var unlockedFit))
            {
                visualMessage = "Could not fit degenerate visual geometry or scale.";
                return;
            }

            float tolerance = Mathf.Max(0.0001f, Mathf.Max(projectedSize.x, projectedSize.y) * .001f);
            if (!LevelToolkitVisualProfile.SameContour(lockedFit, unlockedFit, tolerance))
            {
                visualMessage = "The two states would have different world-space outlines after fitting. Match their geometry and visual transforms first.";
                return;
            }

            canFit = true;
            if (!Projection.IsParallel(source))
                visualMessage = "The panel is tilted. Uniform scaling fits within the projected width and height. Perspective distortion remains.";
            else if (!LevelToolkitVisualProfile.SameContour(lockedFit, ToEdges(Aperture), tolerance, true))
                visualMessage = "The outlines differ in orientation or proportions. Uniform scaling fits within the projected width and height.";
        }

        internal static Vector3[] ToEdges(Vector3[] loop)
        {
            var edges = new Vector3[loop.Length * 2];
            for (int i = 0; i < loop.Length; i++)
            {
                edges[i * 2] = loop[i];
                edges[i * 2 + 1] = loop[(i + 1) % loop.Length];
            }
            return edges;
        }

        private bool TryMatcher(out ShadowStarMatcher matcher, out SerializedObject settings)
        {
            matcher = target != null ? target.GetComponent<ShadowStarMatcher>() : null;
            settings = matcher != null ? new SerializedObject(matcher) : null;
            return settings != null && settings.FindProperty("matchMode").intValue == (int)ShadowStarMatcher.MatchMode.HoleCenter;
        }

        private void Edit(Scene scene, LevelToolkitShadowPreview preview, bool position, bool size)
        {
            if (!LevelToolkitScene.CanWork(scene)) return;
            // Re-evaluate before recording to avoid using a transform from a previous Scene View repaint.
            preview.RefreshAlignment();
            if ((position && !canSnap) || (size && !canFit)) return;
            const string action = "Align Shadow Star";
            var changes = new List<Transform>(3);
            if (position && (target.transform.position - snapPosition).sqrMagnitude > 0.0000000001f)
                changes.Add(target.transform);
            if (size)
            {
                if ((locked.transform.localScale - lockedScale).sqrMagnitude > 0.0000000001f) changes.Add(locked.transform);
                if ((unlocked.transform.localScale - unlockedScale).sqrMagnitude > 0.0000000001f) changes.Add(unlocked.transform);
            }
            if (changes.Count == 0) return;
            Undo.RecordObjects(changes.ToArray(), action);
            foreach (Transform transform in changes)
            {
                if (transform == target.transform) transform.position = snapPosition;
                else transform.localScale = transform == locked.transform ? lockedScale : unlockedScale;
                PrefabUtility.RecordPrefabInstancePropertyModifications(transform);
            }
            preview.RefreshAlignment();
        }

        private void Bind(Scene scene, LevelToolkitShadowPreview preview)
        {
            if (!LevelToolkitScene.CanWork(scene) || !TryMatcher(out _, out SerializedObject settings) || source == null) return;
            var caster = source.GetComponent<ShadowCaster>();
            Transform center = source.transform.Find("HoleCenter");
            if (caster == null || !caster.isActiveAndEnabled || center == null || !center.gameObject.activeInHierarchy)
            {
                bindingMessage = "The source panel needs an active Shadow Caster and HoleCenter child.";
                return;
            }

            ShadowSystem existing = LevelToolkitScene.Reference<ShadowSystem>(settings, "shadowSystem");
            ShadowSystem system = Matches(existing) ? existing : Matches(preview.SelectedSystem) ? preview.SelectedSystem : null;
            if (system == null)
            {
                foreach (ShadowSystem candidate in preview.Systems)
                {
                    if (!Matches(candidate)) continue;
                    if (system != null)
                    {
                        bindingMessage = "Multiple Shadow Systems use these references. Choose one under Shadow Preview.";
                        return;
                    }
                    system = candidate;
                }
            }
            if (system == null)
            {
                bindingMessage = "No active Shadow System uses the chosen Light Source and Projection Plane.";
                return;
            }

            settings.FindProperty("shadowSystem").objectReferenceValue = system;
            settings.FindProperty("targetStar").objectReferenceValue = target;
            settings.FindProperty("sourceShadowCaster").objectReferenceValue = caster;
            settings.FindProperty("sourceHoleCenter").objectReferenceValue = center;
            Undo.SetCurrentGroupName("Bind Shadow Star Matcher");
            LevelToolkitCreation.Apply(settings, true);
            bindingMessage = "Matcher references are bound. Verify the source caster is registered under the chosen Shadow System.";

            bool Matches(ShadowSystem candidate)
            {
                if (candidate == null || !candidate.isActiveAndEnabled || candidate.gameObject.scene != scene) return false;
                var context = LevelToolkitProjection.ForSystem(candidate, out _);
                return context.IsValid && context.LightSource == light && context.Plane == plane;
            }
        }
    }
}
