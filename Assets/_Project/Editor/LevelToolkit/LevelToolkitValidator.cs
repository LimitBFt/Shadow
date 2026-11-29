using System.Collections.Generic;
using ShadowPath.Editor.Interaction;
using ShadowPath.Interaction;
using ShadowPath.Lighting;
using ShadowPath.Player;
using ShadowPath.Shadow;
using ShadowPath.Stars;
using ShadowPath.Tutorial;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using static ShadowPath.Editor.Levels.LevelToolkitScene;

namespace ShadowPath.Editor.Levels
{
    internal sealed class LevelToolkitValidator
    {
        internal readonly struct Issue
        {
            internal readonly MessageType Severity;
            internal readonly string Text;
            internal readonly Component Context;

            internal Issue(MessageType severity, string text, Component context)
            {
                Severity = severity;
                Text = text;
                Context = context;
            }
        }

        private readonly List<Issue> issues = new List<Issue>();
        private readonly List<ShadowSystem> systems;
        private readonly List<StarCollectionManager> managers;
        private readonly List<StarCollectible> stars;
        private readonly List<PlayerController> players;

        internal static List<Issue> Validate(Scene scene) => new LevelToolkitValidator(scene).issues;

        private LevelToolkitValidator(Scene scene)
        {
            systems = Find<ShadowSystem>(scene);
            managers = Find<StarCollectionManager>(scene);
            stars = Find<StarCollectible>(scene);
            players = Find<PlayerController>(scene);
            players.RemoveAll(player => !player.isActiveAndEnabled);

            if (systems.Count == 0)
                Error(null, "The active scene has no Shadow System.");
            else if (!systems.Exists(system => system.isActiveAndEnabled))
                Warn(systems[0], "All Shadow Systems in the active scene are inactive or disabled.");

            foreach (ShadowSystem system in systems)
                if (system.isActiveAndEnabled) CheckSystem(system);
            foreach (ShadowCaster caster in Find<ShadowCaster>(scene))
                if (caster.isActiveAndEnabled) CheckCaster(caster);
            foreach (StarCutoutPanel panel in Find<StarCutoutPanel>(scene))
                if (panel.isActiveAndEnabled) CheckPanel(panel);
            foreach (StarCollectible star in stars)
                if (star.isActiveAndEnabled) CheckStar(star);
            foreach (ShadowStarMatcher matcher in Find<ShadowStarMatcher>(scene))
                if (matcher.isActiveAndEnabled) CheckMatcher(matcher);
            var stations = Find<InteractionStation>(scene);
            var firstActiveStation = stations.Find(station => station.isActiveAndEnabled);
            if (firstActiveStation != null && !InteractionModeHUDSetup.HasUsableHUD(scene))
                Warn(firstActiveStation, "The scene has an active station without a usable Interaction Mode HUD. Use Set Up Interaction Mode HUD.");
            foreach (InteractionStation station in stations)
                if (station.isActiveAndEnabled) CheckStation(station);
            foreach (RotatableObject rotatable in Find<RotatableObject>(scene))
                if (rotatable.isActiveAndEnabled) CheckHighlight(rotatable);
            foreach (TutorialSign sign in Find<TutorialSign>(scene))
                if (sign.isActiveAndEnabled) CheckSign(sign);
            foreach (GoalTrigger goal in Find<GoalTrigger>(scene))
                if (goal.isActiveAndEnabled) CheckGoal(goal);
            foreach (PlayerRespawnController respawn in Find<PlayerRespawnController>(scene))
                if (respawn.isActiveAndEnabled) CheckRespawn(respawn);

            if (issues.Count == 0)
                issues.Add(new Issue(MessageType.Info, "No configuration issues found in the active scene.", null));
        }

        private void CheckSystem(ShadowSystem system)
        {
            var settings = new SerializedObject(system);
            if (Reference<Transform>(settings, "projectionPlane") == null)
                Error(system, "Assign a Projection Plane.");
            if (settings.FindProperty("showGeneratedShadowVisual").boolValue
                && Reference<Material>(settings, "shadowMaterial") == null)
                Warn(system, "Generated Shadow visuals are enabled, but Shadow Material is unassigned.");

            if (AutoDetect(settings))
            {
                Light light = Reference<Light>(settings, "sourceLight");
                if (light == null || (light.type != LightType.Point && light.type != LightType.Spot))
                    Error(system, "Automatic detection requires a Point or Spot Source Light.");
                if (CasterMask(settings) == 0)
                    Error(system, "Shadow Caster Mask is empty. Automatic detection cannot find any caster.");
                return;
            }

            if (Reference<Transform>(settings, "lightSource") == null)
                Error(system, "Manual caster mode requires a Light Source Transform.");

            var seen = new HashSet<Object>();
            SerializedProperty casters = settings.FindProperty("shadowCasters");
            for (int i = 0; i < casters.arraySize; i++)
            {
                Object caster = casters.GetArrayElementAtIndex(i).objectReferenceValue;
                if (caster == null)
                    Warn(system, $"Shadow Casters contains an empty entry at index {i}.");
                else if (!seen.Add(caster))
                    Warn(system, $"Shadow Casters contains a duplicate at index {i}.");
            }
        }

        private void CheckCaster(ShadowCaster caster)
        {
            if (caster.Mode == ShadowCaster.CastMode.SingleSidedSurface)
            {
                caster.InvalidateSurfaceGeometry();
                if (!caster.TryGetSurfaceNormal(out _))
                    Warn(caster, "Single Sided Surface requires a readable planar triangle mesh with consistent front winding. This caster uses Standard projection until the mesh or Cast Mode is corrected.");
            }

            // An active cutout panel builds its own readable mesh at runtime, even with edit preview disabled.
            if (!caster.TryGetComponent(out StarCutoutPanel panel) || !panel.isActiveAndEnabled)
            {
                MeshFilter filter = caster.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable)
                    Error(caster, "Shadow Caster requires a readable Mesh on its own Mesh Filter.");
            }

            if (systems.Exists(system => system.isActiveAndEnabled)
                && !systems.Exists(system => system.isActiveAndEnabled
                    && CanRegisterCaster(new SerializedObject(system), caster)))
                Warn(caster, "No active Shadow System is configured to register this caster. Check its non-trigger Collider and layer, or the manual Shadow Casters list.");
        }

        private void CheckPanel(StarCutoutPanel panel)
        {
            if (!panel.TryGetComponent(out ShadowCaster caster) || !caster.isActiveAndEnabled)
                Warn(panel, "An enabled Shadow Caster is required for this cutout panel to project a gameplay shadow.");

            if (!panel.TryGetComponent(out BoxCollider detection) || !detection.enabled) return;
            foreach (PlayerController player in players)
            {
                var settings = new SerializedObject(player);
                if (IncludesLayer(settings.FindProperty("groundMask").intValue, panel.gameObject.layer))
                    Warn(panel, $"The panel's detection layer is included in {player.name}'s Ground Mask.");
                if (player.TryGetComponent(out PlayerRespawnController respawn) && respawn.isActiveAndEnabled
                    && IncludesLayer(new SerializedObject(respawn).FindProperty("respawnCollisionMask").intValue,
                        panel.gameObject.layer))
                    Warn(panel, $"The panel's detection layer is included in {player.name}'s Respawn Collision Mask.");
            }
        }

        private void CheckStar(StarCollectible star)
        {
            CheckTrigger(star, star.GetComponent<SphereCollider>(), becomesTriggerAtRuntime: true);
            StarCollectionManager manager = ResolveManager(star, "collectionManager");
            if (manager == null)
                Error(star, managers.Count > 1 ? "Assign Collection Manager explicitly. The scene contains multiple managers."
                    : "A Star Collection Manager is required for pickup.");
            else if (!manager.isActiveAndEnabled || manager.gameObject.scene != star.gameObject.scene)
                Error(star, "Collection Manager must be enabled and in the same scene for pickup.");
        }

        private void CheckGoal(GoalTrigger goal)
        {
            CheckTrigger(goal, goal.GetComponent<BoxCollider>());
            var settings = new SerializedObject(goal);
            GoalCompleteUI ui = Reference<GoalCompleteUI>(settings, "goalCompleteUI");
            if (ui == null || !ui.isActiveAndEnabled)
                Error(goal, "Assign an active Goal Complete UI.");

            StarCollectionManager manager = ResolveManager(goal, "starCollectionManager");
            if (manager == null)
            {
                if (managers.Count > 1)
                    Warn(goal, "Assign Star Collection Manager explicitly. The goal skips the star requirement with multiple unassigned managers.");
                else if (stars.Count > 0)
                    Warn(goal, "The scene has stars and no Star Collection Manager. The goal skips the star requirement.");
                return;
            }

            if (manager.RequiredLargeStars == 0) return;
            if (!manager.isActiveAndEnabled)
                Warn(goal, "The assigned Star Collection Manager is inactive or disabled, so it cannot record pickups.");
            if (manager.gameObject.scene != goal.gameObject.scene) return;
            int total = stars.FindAll(star => star.Type == StarCollectible.StarType.Large
                && ResolveManager(star, "collectionManager") == manager).Count;
            if (manager.RequiredLargeStars > total)
                Error(goal, $"Goal requires {manager.RequiredLargeStars} Large Stars, but only {total} in this scene are assigned to this manager or use it as their fallback.");
        }

        private StarCollectionManager ResolveManager(Component owner, string field)
        {
            StarCollectionManager assigned = Reference<StarCollectionManager>(new SerializedObject(owner), field);
            return assigned != null ? assigned : managers.Count == 1 ? managers[0] : null;
        }

        private void CheckMatcher(ShadowStarMatcher matcher)
        {
            var settings = new SerializedObject(matcher);
            StarCollectible local = matcher.GetComponent<StarCollectible>();
            StarCollectible target = Reference<StarCollectible>(settings, "targetStar");
            if (local == null || local.Type != StarCollectible.StarType.Large || (target != null && target != local))
                Error(matcher, "Target Star must be the Large Star on this GameObject.");
            if (local != null) CheckAlignmentVisuals(matcher, local, settings);

            ShadowCaster source = Reference<ShadowCaster>(settings, "sourceShadowCaster");
            ShadowSystem system = Reference<ShadowSystem>(settings, "shadowSystem");
            if (source == null || system == null)
                Error(matcher, "Assign Source Shadow Caster and Shadow System.");
            else if (!system.isActiveAndEnabled || !source.isActiveAndEnabled
                || !CanRegisterCaster(new SerializedObject(system), source))
                Warn(matcher, "The assigned Shadow System cannot currently register the source caster. Check activation, its detection Collider and layer, or the manual list.");

            if (!settings.FindProperty("unlockPermanently").boolValue)
                Error(matcher, "Enable Unlock Permanently to allow the alignment star to unlock.");

            switch ((ShadowStarMatcher.MatchMode)settings.FindProperty("matchMode").intValue)
            {
                case ShadowStarMatcher.MatchMode.HoleCenter:
                    Transform center = Reference<Transform>(settings, "sourceHoleCenter");
                    if (center == null || !center.gameObject.activeInHierarchy)
                        Error(matcher, "Hole Center mode requires an active Source Hole Center.");
                    break;
                case ShadowStarMatcher.MatchMode.OutlinePoints:
                    if (!ValidOutline(settings.FindProperty("sourceOutlinePoints"), source != null ? source.transform : null))
                        Error(matcher, "Source Outline Points must contain ten distinct points under the Source Shadow Caster.");
                    if (!ValidOutline(settings.FindProperty("targetOutlinePoints"), null))
                        Error(matcher, "Target Outline Points must contain ten distinct points in matching index order.");
                    break;
                default:
                    Error(matcher, "Match Mode is invalid.");
                    break;
            }
        }

        private void CheckAlignmentVisuals(ShadowStarMatcher matcher, StarCollectible star, SerializedObject settings)
        {
            if (!star.IsLocked) Error(star, "An alignment star must start with Locked enabled.");

            var starSettings = new SerializedObject(star);
            GameObject locked = Reference<GameObject>(settings, "lockedVisual");
            GameObject unlocked = Reference<GameObject>(settings, "unlockedVisual");
            GameObject collected = Reference<GameObject>(starSettings, "collectedVisual");
            if (!LevelToolkitGameplaySetup.IsIndependentVisual(star, locked, collected)
                || !LevelToolkitGameplaySetup.IsIndependentVisual(star, unlocked, collected)
                || LevelToolkitGameplaySetup.VisualsOverlap(locked, unlocked))
            {
                Error(matcher, "Assign distinct Locked and Unlocked Visual children, separate from the optional Collected Visual.");
                return;
            }

            if (!LevelToolkitGameplaySetup.HasVisualComponents(locked) || !LevelToolkitGameplaySetup.HasVisualComponents(unlocked))
                Error(matcher, "Locked and Unlocked Visuals need renderers and must be free of Colliders and Shadow Casters.");

            Renderer starVisual = Reference<Renderer>(starSettings, "starVisual");
            if (starVisual != null && !starVisual.transform.IsChildOf(locked.transform)
                && !starVisual.transform.IsChildOf(unlocked.transform))
                Warn(star, "The assigned Star Visual is outside both alignment states and will stay separate from their visibility changes.");
        }

        private void CheckHighlight(RotatableObject rotatable)
        {
            ObjectHighlight highlight = rotatable.GetComponent<ObjectHighlight>();
            if (highlight == null)
                Warn(rotatable, "Selection requires Object Highlight on the same GameObject as Rotatable Object.");
            else if (!LevelToolkitGameplaySetup.IsHighlightTarget(rotatable,
                LevelToolkitGameplaySetup.FindHighlightOutline(rotatable, highlight)))
                Warn(rotatable, "Object Highlight needs a usable QuickOutline on this object or its visual hierarchy.");
        }

        private static bool ValidOutline(SerializedProperty array, Transform caster)
        {
            if (array.arraySize != 10) return false;
            var points = new HashSet<Transform>();
            for (int i = 0; i < array.arraySize; i++)
            {
                var point = array.GetArrayElementAtIndex(i).objectReferenceValue as Transform;
                if (point == null || !points.Add(point)
                    || (caster != null && (point == caster || !point.IsChildOf(caster))))
                    return false;
            }
            return true;
        }

        private void CheckStation(InteractionStation station)
        {
            CheckTrigger(station, station.GetComponent<Collider>());
            IReadOnlyList<RotatableObject> targets = station.ControlledObjects;
            if (targets == null || targets.Count == 0)
                Warn(station, "Controlled Objects is empty. Assign the rotatable objects for this station.");
            else
            {
                bool hasSelectableTarget = false;
                for (int i = 0; i < targets.Count; i++)
                {
                    RotatableObject target = targets[i];
                    if (target == null)
                        Warn(station, $"Controlled Objects contains an empty entry at index {i}.");
                    else if (target.isActiveAndEnabled)
                        hasSelectableTarget = true;
                }
                if (!hasSelectableTarget)
                    Warn(station, "None of the assigned Controlled Objects is active and enabled.");
            }

            if (players.Count > 0 && !players.Exists(player =>
                player.GetComponentInParent<PlayerInteractionController>() != null))
                Warn(station, "The active scene players have no Player Interaction Controller on their root or ancestors.");
        }

        private void CheckSign(TutorialSign sign)
        {
            CheckTrigger(sign, sign.GetComponent<BoxCollider>());
            var settings = new SerializedObject(sign);
            TutorialSignUI ui = Reference<TutorialSignUI>(settings, "tutorialUI");
            if (ui == null)
                Error(sign, "Assign the shared Tutorial Sign UI.");
            else
            {
                if (!ui.isActiveAndEnabled)
                    Warn(sign, "The assigned Tutorial Sign UI is inactive or disabled.");
                var uiSettings = new SerializedObject(ui);
                GameObject panel = Reference<GameObject>(uiSettings, "tutorialPanel");
                if (panel == null || ui.transform.IsChildOf(panel.transform)
                    || Reference<Object>(uiSettings, "titleLabel") == null
                    || Reference<Object>(uiSettings, "bodyLabel") == null)
                    Error(ui, "Assign a separate Tutorial Panel and its title and body labels.");
            }

            if ((settings.FindProperty("unlockManualLightControl").boolValue
                || settings.FindProperty("disableLightAutoFollow").boolValue)
                && Reference<LightSourceController>(settings, "lightSourceController") == null)
                Error(sign, "This sign has light actions enabled and needs a Light Source Controller.");

            if (!settings.FindProperty("activateCheckpointOnRead").boolValue) return;
            if (settings.FindProperty("checkpointSpawnMode").intValue == (int)TutorialSign.CheckpointSpawnMode.ManualRespawnPoint
                && Reference<Transform>(settings, "respawnPoint") == null)
                Error(sign, "Manual Respawn Point mode requires a Respawn Point.");
            if (!players.Exists(player => player.TryGetComponent(out PlayerRespawnController respawn) && respawn.isActiveAndEnabled))
                Error(sign, "Checkpoint requires a Player Respawn Controller on the active Player Root.");
        }

        private void CheckRespawn(PlayerRespawnController respawn)
        {
            var settings = new SerializedObject(respawn);
            LightGameplayArea area = Reference<LightGameplayArea>(settings, "lightGameplayArea");
            if (area == null && respawn.TryGetComponent(out PlayerController player))
                area = Reference<LightGameplayArea>(new SerializedObject(player), "lightGameplayArea");
            Transform plane = null;
            Transform light = null;
            Light projectionLight = null;
            if (area != null)
            {
                var areaSettings = new SerializedObject(area);
                plane = Reference<Transform>(areaSettings, "projectionPlane");
                light = Reference<Transform>(areaSettings, "lightSource");
                projectionLight = Reference<Light>(areaSettings, "spotLight");
            }

            if (plane == null || light == null || !light.TryGetComponent<LightSourceController>(out _))
                Error(respawn, "Checkpoint snapshots require a Gameplay Area with a Projection Plane and Light Source Controller.");

            SerializedProperty snapshotSystems = settings.FindProperty("shadowSystems");
            if (snapshotSystems.arraySize == 0)
                Error(respawn, "Assign the Shadow Systems used by checkpoint snapshots.");
            for (int i = 0; i < snapshotSystems.arraySize; i++)
            {
                var system = snapshotSystems.GetArrayElementAtIndex(i).objectReferenceValue as ShadowSystem;
                if (system == null || !system.isActiveAndEnabled)
                {
                    Error(respawn, $"Checkpoint Shadow Systems entry {i} is missing or inactive.");
                    continue;
                }

                var shadow = new SerializedObject(system);
                Transform runtimeLight = Reference<Transform>(shadow, "lightSource");
                Light casterLight = Reference<Light>(shadow, "sourceLight");
                if (runtimeLight == null && AutoDetect(shadow) && casterLight != null) runtimeLight = casterLight.transform;
                if (plane != null && light != null && (Reference<Transform>(shadow, "projectionPlane") != plane
                    || runtimeLight != light || (AutoDetect(shadow) && casterLight != projectionLight)))
                    Error(respawn, $"Checkpoint Shadow Systems entry {i} must use the Gameplay Area's light and Projection Plane.");
            }

            SerializedProperty objects = settings.FindProperty("checkpointObjects");
            for (int i = 0; i < objects.arraySize; i++)
            {
                var rotatable = objects.GetArrayElementAtIndex(i).objectReferenceValue as RotatableObject;
                if (rotatable == null || (area != null && rotatable.gameObject.scene != area.gameObject.scene))
                    Error(respawn, $"Checkpoint Objects entry {i} is missing or belongs to another scene.");
            }

            if (settings.FindProperty("useLevelLowerBound").boolValue
                && plane == null && Reference<Transform>(settings, "projectionPlane") == null)
                Warn(respawn, "The enabled Level Lower Bound needs a Projection Plane.");
        }

        private void CheckTrigger(Component owner, Collider collider, bool becomesTriggerAtRuntime = false)
        {
            if (collider == null || !collider.enabled || (!collider.isTrigger && !becomesTriggerAtRuntime))
            {
                Error(owner, "Requires an enabled Trigger Collider.");
                return;
            }

            if (players.Count != 1 || !players[0].TryGetComponent(out CapsuleCollider capsule)
                || collider.includeLayers.value != 0 || collider.excludeLayers.value != 0
                || capsule.includeLayers.value != 0 || capsule.excludeLayers.value != 0
                || (capsule.attachedRigidbody != null && (capsule.attachedRigidbody.includeLayers.value != 0
                    || capsule.attachedRigidbody.excludeLayers.value != 0))
                || (collider.attachedRigidbody != null && (collider.attachedRigidbody.includeLayers.value != 0
                    || collider.attachedRigidbody.excludeLayers.value != 0)))
                return;

            if (Physics.GetIgnoreLayerCollision(collider.gameObject.layer, capsule.gameObject.layer))
                Warn(owner, "The Physics Layer Collision Matrix blocks this trigger and the Player Capsule.");
        }

        private void Error(Component owner, string text) => issues.Add(new Issue(MessageType.Error, text, owner));

        private void Warn(Component owner, string text) => issues.Add(new Issue(MessageType.Warning, text, owner));
    }
}
