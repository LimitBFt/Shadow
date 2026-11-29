using System;
using System.Collections.Generic;
using ShadowPath.Editor.Interaction;
using ShadowPath.Interaction;
using ShadowPath.Shadow;
using ShadowPath.Stars;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using static ShadowPath.Editor.Levels.LevelToolkitScene;

namespace ShadowPath.Editor.Levels
{
    internal static class LevelToolkitGameplaySetup
    {
        private const string OutlineField = "outline";
        private const string LockedField = "lockedVisual";
        private const string UnlockedField = "unlockedVisual";
        private const string StarVisualField = "starVisual";
        private const string LockedName = "LockedVisual";
        private const string UnlockedName = "UnlockedVisual";

        internal static void SetUpHUD(Scene scene, List<string> notes)
        {
            GameObject selection = Selection.activeGameObject;
            Canvas canvas = selection != null && selection.scene == scene ? selection.GetComponent<Canvas>() : null;
            InteractionModeHUDSetup.EnsureForScene(scene, canvas, out string note);
            if (note != null) notes.Add(note);
        }

        internal static int RepairSelection(Scene scene, List<string> notes)
        {
            const string undoName = "Repair CAST Level Objects";
            var selection = new HashSet<Component>();
            foreach (GameObject candidate in Selection.gameObjects)
            {
                if (candidate.scene != scene) continue;
                Component target = candidate.GetComponentInParent<ShadowStarMatcher>(true);
                if (target == null) target = candidate.GetComponentInParent<RotatableObject>(true);
                if (target == null) target = candidate.GetComponentInParent<InteractionStation>(true);
                if (target != null) selection.Add(target);
            }

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(undoName);
            int changed = 0;
            bool repairHUD = false;
            try
            {
                foreach (Component target in selection)
                {
                    switch (target)
                    {
                        case ShadowStarMatcher matcher:
                            bool visuals = SetUpAlignment(matcher, true, notes);
                            if (LevelToolkitCreation.BindAlignmentSceneReferences(matcher, null, notes, true) || visuals)
                                changed++;
                            break;
                        case RotatableObject rotatable:
                            if (SetUpHighlight(rotatable, true, notes)) changed++;
                            break;
                        case InteractionStation:
                            repairHUD = true;
                            break;
                    }
                }
                if (repairHUD && !InteractionModeHUDSetup.HasUsableHUD(scene))
                {
                    SetUpHUD(scene, notes);
                    if (InteractionModeHUDSetup.HasUsableHUD(scene)) changed++;
                }
                Undo.CollapseUndoOperations(group);
            }
            catch
            {
                Undo.RevertAllDownToGroup(group);
                throw;
            }

            if (selection.Count == 0) notes.Add("Select an Interaction Station, Rotatable Object or Shadow Alignment Star in the active scene.");
            return changed;
        }

        internal static Outline FindHighlightOutline(RotatableObject rotatable, ObjectHighlight highlight)
        {
            Outline assigned = highlight != null
                ? Reference<Outline>(new SerializedObject(highlight), OutlineField) : null;
            return assigned != null ? assigned : rotatable.GetComponent<Outline>();
        }

        internal static bool IsHighlightTarget(RotatableObject rotatable, Outline outline) =>
            outline != null && outline.transform.IsChildOf(rotatable.transform)
            && outline.gameObject.activeInHierarchy
            && HasOutlineGeometry(outline.gameObject);

        internal static bool SetUpHighlight(RotatableObject rotatable, bool withUndo, List<string> notes)
        {
            GameObject root = rotatable.gameObject;
            var highlight = root.GetComponent<ObjectHighlight>();
            Outline outline = FindHighlightOutline(rotatable, highlight);
            bool changed = false;
            if (outline == null)
            {
                Outline[] existing = root.GetComponentsInChildren<Outline>(true);
                if (existing.Length > 1)
                {
                    notes?.Add($"{root.name}: multiple Outlines exist. Assign the intended Outline to the root's ObjectHighlight.");
                    return false;
                }
                outline = existing.Length == 1 ? existing[0] : null;

                if (outline == null)
                {
                    Renderer[] renderers = root.GetComponentsInChildren<Renderer>();
                    GameObject outlineRoot = renderers.Length == 1 ? renderers[0].gameObject : root;
                    if (!HasOutlineGeometry(outlineRoot))
                    {
                        notes?.Add($"{root.name}: QuickOutline needs a renderer and readable meshes. Check its visual hierarchy.");
                        return false;
                    }

                    outline = withUndo ? Undo.AddComponent<Outline>(outlineRoot) : outlineRoot.AddComponent<Outline>();
                    if (withUndo) Undo.RecordObject(outline, "Configure Selection Outline");
                    outline.enabled = false;
                    outline.OutlineMode = Outline.Mode.OutlineAll;
                    outline.OutlineColor = new Color(.99371064f, .95088655f, 0f);
                    outline.OutlineWidth = 10f;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(outline);
                    changed = true;
                }
            }

            if (!IsHighlightTarget(rotatable, outline))
            {
                notes?.Add($"{root.name}: the configured Outline must target readable renderers on this rotatable object.");
                return changed;
            }
            if (highlight == null)
            {
                highlight = withUndo ? Undo.AddComponent<ObjectHighlight>(root) : root.AddComponent<ObjectHighlight>();
                changed = true;
            }
            var settings = new SerializedObject(highlight);
            var property = settings.FindProperty(OutlineField);
            if (property.objectReferenceValue == null)
            {
                property.objectReferenceValue = outline;
                LevelToolkitCreation.Apply(settings, withUndo);
                changed = true;
            }
            return changed;
        }

        private static bool HasOutlineGeometry(GameObject target)
        {
            if (target.GetComponentInChildren<Renderer>() == null) return false;
            bool hasMesh = false;
            foreach (MeshFilter filter in target.GetComponentsInChildren<MeshFilter>())
            {
                if (filter.sharedMesh == null || !filter.sharedMesh.isReadable) return false;
                hasMesh = true;
            }
            foreach (SkinnedMeshRenderer renderer in target.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (renderer.sharedMesh == null || !renderer.sharedMesh.isReadable) return false;
                hasMesh = true;
            }
            return hasMesh;
        }

        internal static bool IsIndependentVisual(StarCollectible star, GameObject visual, GameObject collected) =>
            visual != null && visual != star.gameObject && visual.transform.IsChildOf(star.transform)
            && !VisualsOverlap(visual, collected);

        internal static bool VisualsOverlap(GameObject first, GameObject second) =>
            first != null && second != null && (first.transform.IsChildOf(second.transform)
                || second.transform.IsChildOf(first.transform));

        internal static bool HasVisualComponents(GameObject visual) =>
            visual.GetComponentInChildren<Renderer>(true) != null
            && visual.GetComponentInChildren<Collider>(true) == null
            && visual.GetComponentInChildren<ShadowCaster>(true) == null;

        internal static bool SetUpAlignment(ShadowStarMatcher matcher, bool withUndo, List<string> notes,
            bool renameLegacyVisual = false)
        {
            var star = matcher.GetComponent<StarCollectible>();
            var starSettings = new SerializedObject(star);
            var matchSettings = new SerializedObject(matcher);
            GameObject collected = Reference<GameObject>(starSettings, "collectedVisual");
            GameObject locked = Reference<GameObject>(matchSettings, LockedField);
            GameObject unlocked = Reference<GameObject>(matchSettings, UnlockedField);
            bool duplicateLocked = false;
            bool duplicateUnlocked = false;
            if (locked == null) locked = FindNamedVisual(star.transform, LockedName, out duplicateLocked);
            if (unlocked == null) unlocked = FindNamedVisual(star.transform, UnlockedName, out duplicateUnlocked);

            Renderer original = Reference<Renderer>(starSettings, StarVisualField);
            GameObject legacy = original != null && original.transform.parent == star.transform
                && original.name == "Visual" && original is MeshRenderer ? original.gameObject : null;
            bool duplicateLegacy = false;
            if (original == null && unlocked == null)
                legacy = FindNamedVisual(star.transform, "Visual", out duplicateLegacy);
            if (unlocked == null && legacy != locked && IsIndependentVisual(star, legacy, collected))
                unlocked = legacy;

            bool invalid = duplicateLocked || duplicateUnlocked || duplicateLegacy
                || (locked != null && (!IsIndependentVisual(star, locked, collected) || !HasVisualComponents(locked)))
                || (unlocked != null && (!IsIndependentVisual(star, unlocked, collected) || !HasVisualComponents(unlocked)))
                || VisualsOverlap(locked, unlocked)
                || (original != null && original.gameObject != legacy
                    && !VisualsOverlap(locked, original.gameObject) && !VisualsOverlap(unlocked, original.gameObject));
            if (invalid || (locked == null && unlocked == null && HasUnassignedVisuals(star, collected)))
            {
                notes?.Add($"{star.name}: verify the existing visual objects and links. Use two distinct visual-only children.");
                return false;
            }

            if (locked == null || unlocked == null)
            {
                GameObject reference = locked != null ? locked : unlocked;
                MeshFilter referenceMesh = reference != null ? reference.GetComponent<MeshFilter>() : null;
                if (reference != null && (referenceMesh == null || referenceMesh.sharedMesh == null))
                {
                    notes?.Add($"{star.name}: assign the missing visual manually to match its existing model.");
                    return false;
                }
                Mesh mesh = referenceMesh != null ? referenceMesh.sharedMesh
                    : AssetDatabase.LoadAssetAtPath<Mesh>("Assets/_Project/Art/StarShadowCaster.asset");
                Material black = locked == null ? AssetDatabase.LoadAssetAtPath<Material>(
                    AssetDatabase.GUIDToAssetPath("b16787a87883bf14d94f2ef1e9299112")) : null;
                Material gold = unlocked == null ? AssetDatabase.LoadAssetAtPath<Material>(
                    "Assets/_Project/Materials/MAT_Goal.mat") : null;
                if (mesh == null || (locked == null && black == null) || (unlocked == null && gold == null))
                {
                    if (!withUndo) throw new InvalidOperationException("The existing alignment star mesh or materials are missing.");
                    notes?.Add($"{star.name}: the existing alignment star mesh or materials are missing.");
                    return false;
                }

                Transform pose = reference != null ? reference.transform : null;
                if (locked == null) locked = CreateAlignmentVisual(star, LockedName, mesh, black, pose, true, withUndo);
                if (unlocked == null) unlocked = CreateAlignmentVisual(star, UnlockedName, mesh, gold, pose, false, withUndo);
            }

            starSettings.FindProperty("starType").enumValueIndex = (int)StarCollectible.StarType.Large;
            starSettings.FindProperty("locked").boolValue = true;
            var visual = starSettings.FindProperty(StarVisualField);
            if (original == null || original.gameObject == legacy)
                visual.objectReferenceValue = locked.GetComponentInChildren<Renderer>(true);
            var target = matchSettings.FindProperty("targetStar");
            if (target.objectReferenceValue == null) target.objectReferenceValue = star;
            matchSettings.FindProperty(LockedField).objectReferenceValue = locked;
            matchSettings.FindProperty(UnlockedField).objectReferenceValue = unlocked;

            bool changed = LevelToolkitCreation.Apply(starSettings, withUndo);
            changed |= LevelToolkitCreation.Apply(matchSettings, withUndo);
            changed |= SetVisualActive(locked, true, withUndo);
            changed |= SetVisualActive(unlocked, false, withUndo);

            if (unlocked == legacy && legacy.TryGetComponent(out MeshRenderer legacyRenderer)
                && legacyRenderer.shadowCastingMode != ShadowCastingMode.Off)
            {
                if (withUndo) Undo.RecordObject(legacyRenderer, "Disable Star Visual Shadow Casting");
                legacyRenderer.shadowCastingMode = ShadowCastingMode.Off;
                PrefabUtility.RecordPrefabInstancePropertyModifications(legacyRenderer);
                changed = true;
            }
            if (renameLegacyVisual && unlocked == legacy && star.transform.Find(UnlockedName) == null)
            {
                Undo.RecordObject(legacy, "Name Unlocked Star Visual");
                legacy.name = UnlockedName;
                PrefabUtility.RecordPrefabInstancePropertyModifications(legacy);
                changed = true;
            }
            return changed;
        }

        private static bool HasUnassignedVisuals(StarCollectible star, GameObject collected)
        {
            foreach (Renderer renderer in star.GetComponentsInChildren<Renderer>(true))
                if (!VisualsOverlap(renderer.gameObject, collected)) return true;
            return false;
        }

        private static GameObject FindNamedVisual(Transform root, string childName, out bool duplicate)
        {
            duplicate = false;
            GameObject match = null;
            foreach (Transform child in root)
            {
                if (child.name != childName) continue;
                if (match != null)
                {
                    duplicate = true;
                    return null;
                }
                match = child.gameObject;
            }
            return match;
        }

        private static GameObject CreateAlignmentVisual(StarCollectible star, string name, Mesh mesh, Material material,
            Transform pose, bool active, bool withUndo)
        {
            GameObject visual = LevelToolkitCreation.NewObject(star.gameObject.scene, name);
            visual.layer = star.gameObject.layer;
            Transform transform = visual.transform;
            transform.SetParent(pose != null ? pose.parent : star.transform, false);
            transform.SetLocalPositionAndRotation(pose != null ? pose.localPosition : Vector3.zero,
                pose != null ? pose.localRotation : Quaternion.identity);
            transform.localScale = pose != null ? pose.localScale : Vector3.one * .55f;
            visual.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = visual.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            visual.SetActive(active);
            if (withUndo) Undo.RegisterCreatedObjectUndo(visual, "Create Alignment Star Visual");
            return visual;
        }

        private static bool SetVisualActive(GameObject visual, bool active, bool withUndo)
        {
            if (visual.activeSelf == active) return false;
            if (withUndo) Undo.RecordObject(visual, "Set Initial Alignment Star Visual");
            visual.SetActive(active);
            PrefabUtility.RecordPrefabInstancePropertyModifications(visual);
            return true;
        }
    }
}
