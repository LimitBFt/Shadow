using System.Collections.Generic;
using ShadowPath.Shadow;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ShadowPath.Editor.Levels
{
    internal static class LevelToolkitScene
    {
        internal static bool CanWork(Scene scene) =>
            scene.IsValid() && scene.isLoaded && !EditorSceneManager.IsPreviewScene(scene)
            && !EditorApplication.isPlayingOrWillChangePlaymode && PrefabStageUtility.GetCurrentPrefabStage() == null;

        internal static List<T> Find<T>(Scene scene) where T : Component
        {
            var results = new List<T>();
            foreach (GameObject root in scene.GetRootGameObjects())
                results.AddRange(root.GetComponentsInChildren<T>(true));
            return results;
        }

        internal static T Reference<T>(SerializedObject settings, string field) where T : Object =>
            settings.FindProperty(field).objectReferenceValue as T;

        internal static bool AutoDetect(SerializedObject system) =>
            system.FindProperty("autoDetectShadowCasters").boolValue;

        internal static int CasterMask(SerializedObject system) =>
            system.FindProperty("shadowCasterMask").intValue;

        internal static bool IncludesLayer(int mask, int layer) =>
            layer >= 0 && (mask & (1 << layer)) != 0;

        internal static bool CanRegisterCaster(SerializedObject system, ShadowCaster caster)
        {
            if (!AutoDetect(system))
            {
                SerializedProperty casters = system.FindProperty("shadowCasters");
                for (int i = 0; i < casters.arraySize; i++)
                    if (casters.GetArrayElementAtIndex(i).objectReferenceValue == caster) return true;
                return false;
            }

            int mask = CasterMask(system);
            foreach (Collider collider in caster.GetComponentsInChildren<Collider>())
            {
                if (collider.enabled && !collider.isTrigger && IncludesLayer(mask, collider.gameObject.layer)
                    && collider.GetComponentInParent<ShadowCaster>() == caster)
                    return true;
            }
            return false;
        }
    }
}
