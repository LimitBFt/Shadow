using ShadowPath.Editor.Levels;
using ShadowPath.Interaction;
using ShadowPath.Lighting;
using ShadowPath.Player;
using ShadowPath.Stars;
using ShadowPath.Tutorial;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace ShadowPath.Editor.Interaction
{
    public static class InteractionModeHUDSetup
    {
        [MenuItem("GameObject/ShadowPath/Interaction Mode HUD", false, 10)]
        private static void CreateHUD()
        {
            Canvas canvas = Selection.activeGameObject != null
                ? Selection.activeGameObject.GetComponent<Canvas>() : null;
            if (canvas == null || EditorUtility.IsPersistent(canvas) || !LevelToolkitScene.CanWork(canvas.gameObject.scene)
                || !IsHudCanvas(canvas))
            {
                Debug.LogWarning("Select the normal HUD Canvas before creating Interaction Mode HUD.");
                return;
            }
            InteractionModeHUD hud = EnsureForScene(canvas.gameObject.scene, canvas, out string note);
            if (hud != null) Selection.activeGameObject = hud.gameObject;
            if (note != null) Debug.LogWarning(note, canvas);
        }

        internal static bool HasUsableHUD(Scene scene) =>
            LevelToolkitScene.Find<InteractionModeHUD>(scene).Exists(hud => IsUsable(hud, scene));

        internal static InteractionModeHUD EnsureForScene(Scene scene, Canvas preferredCanvas, out string note)
        {
            note = null;
            var huds = LevelToolkitScene.Find<InteractionModeHUD>(scene);
            InteractionModeHUD existing = huds.Find(hud => IsUsable(hud, scene));
            if (existing != null) return existing;

            var players = LevelToolkitScene.Find<PlayerInteractionController>(scene);
            players.RemoveAll(player => !IsStationPlayer(player, scene));
            if (players.Count != 1)
            {
                note = "Interaction Mode HUD needs an explicit Player Interaction Controller. Verify the active player and HUD binding.";
                return null;
            }

            if (huds.Count > 0)
            {
                if (huds.Count == 1 && IsHudCanvas(huds[0].GetComponentInParent<Canvas>()))
                {
                    var settings = new SerializedObject(huds[0]);
                    var controller = settings.FindProperty("playerInteractionController");
                    if (controller.objectReferenceValue == null)
                        controller.objectReferenceValue = players[0];
                    FillLabel(settings.FindProperty("titleLabel"), huds[0].transform.Find("Title"));
                    FillLabel(settings.FindProperty("controlsLabel"), huds[0].transform.Find("Controls"));
                    settings.ApplyModifiedProperties();
                    if (IsUsable(huds[0], scene)) return huds[0];
                }
                note = "An Interaction Mode HUD already exists. Verify its activation, Canvas, Player and distinct title/controls labels.";
                return null;
            }

            bool needsCanvasSelection = false;
            Canvas canvas = IsHudCanvas(preferredCanvas) && preferredCanvas.gameObject.scene == scene
                ? preferredCanvas : FindHudCanvas(scene, out needsCanvasSelection);
            if (needsCanvasSelection)
            {
                note = "Select the intended screen-space HUD Canvas and click Set Up Interaction Mode HUD.";
                return null;
            }
            TMP_FontAsset font = TMP_Settings.defaultFontAsset;
            if (canvas != null)
                foreach (TMP_Text label in canvas.GetComponentsInChildren<TMP_Text>(true))
                    if (label.font != null) { font = label.font; break; }
            if (font == null)
            {
                note = "Assign a TMP font on the HUD Canvas or in TMP Settings before creating the HUD.";
                return null;
            }

            return CreateHUD(canvas != null ? canvas : CreateCanvas(scene), players[0], font);
        }

        private static Canvas CreateCanvas(Scene scene)
        {
            var owner = new GameObject("HUD Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
            if (owner.scene != scene) SceneManager.MoveGameObjectToScene(owner, scene);
            int uiLayer = LayerMask.NameToLayer("UI");
            if (uiLayer >= 0) owner.layer = uiLayer;
            var canvas = owner.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = owner.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            Undo.RegisterCreatedObjectUndo(owner, "Create HUD Canvas");
            return canvas;
        }

        private static InteractionModeHUD CreateHUD(Canvas canvas, PlayerInteractionController player, TMP_FontAsset font)
        {
            var owner = new GameObject("InteractionModeHUD", typeof(RectTransform),
                typeof(CanvasGroup), typeof(CanvasRenderer), typeof(Image));
            if (owner.scene != canvas.gameObject.scene)
                SceneManager.MoveGameObjectToScene(owner, canvas.gameObject.scene);
            owner.transform.SetParent(canvas.transform, false);
            owner.layer = canvas.gameObject.layer;
            var rect = (RectTransform)owner.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0f);
            rect.pivot = new Vector2(0.5f, 0f);
            rect.anchoredPosition = new Vector2(0f, 70f);
            rect.sizeDelta = new Vector2(800f, 180f);
            Image background = owner.GetComponent<Image>();
            background.color = new Color(0.05f, 0.05f, 0.06f, 0.9f);
            background.raycastTarget = false;
            CanvasGroup visibility = owner.GetComponent<CanvasGroup>();
            visibility.alpha = 0f;
            visibility.interactable = false;
            visibility.blocksRaycasts = false;

            TextMeshProUGUI title = CreateLabel("Title", owner.transform, font, 28f,
                new Vector2(0f, 51f), new Vector2(760f, 40f));
            title.fontStyle = FontStyles.Bold;
            TextMeshProUGUI controls = CreateLabel("Controls", owner.transform, font, 22f,
                new Vector2(0f, -24f), new Vector2(760f, 100f));
            var hud = owner.AddComponent<InteractionModeHUD>();
            var serialized = new SerializedObject(hud);
            serialized.FindProperty("titleLabel").objectReferenceValue = title;
            serialized.FindProperty("controlsLabel").objectReferenceValue = controls;
            serialized.FindProperty("playerInteractionController").objectReferenceValue = player;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            title.text = serialized.FindProperty("selectingTitle").stringValue;
            controls.text = serialized.FindProperty("selectingControls").stringValue;

            Undo.RegisterCreatedObjectUndo(owner, "Create Interaction Mode HUD");
            EditorSceneManager.MarkSceneDirty(canvas.gameObject.scene);
            return hud;
        }

        private static bool IsUsable(InteractionModeHUD hud, Scene scene)
        {
            if (!hud.isActiveAndEnabled || !IsHudCanvas(hud.GetComponentInParent<Canvas>())) return false;
            var settings = new SerializedObject(hud);
            var player = LevelToolkitScene.Reference<PlayerInteractionController>(settings, "playerInteractionController");
            var title = LevelToolkitScene.Reference<TMP_Text>(settings, "titleLabel");
            var controls = LevelToolkitScene.Reference<TMP_Text>(settings, "controlsLabel");
            return IsStationPlayer(player, scene) && title != null && controls != null && title != controls
                && title.isActiveAndEnabled && controls.isActiveAndEnabled
                && title.transform.IsChildOf(hud.transform) && controls.transform.IsChildOf(hud.transform);
        }

        private static bool IsStationPlayer(PlayerInteractionController player, Scene scene)
        {
            if (player == null || !player.isActiveAndEnabled || player.gameObject.scene != scene) return false;
            foreach (PlayerController movement in player.GetComponentsInChildren<PlayerController>())
                if (movement.isActiveAndEnabled && movement.GetComponentInParent<PlayerInteractionController>() == player)
                    return true;
            return false;
        }

        private static bool IsHudCanvas(Canvas canvas) => canvas != null && canvas.isActiveAndEnabled
            && canvas.renderMode != RenderMode.WorldSpace;

        private static Canvas FindHudCanvas(Scene scene, out bool needsSelection)
        {
            needsSelection = false;
            var canvases = LevelToolkitScene.Find<Canvas>(scene);
            canvases.RemoveAll(canvas => !IsHudCanvas(canvas) || canvas.GetComponent<LightGameplayMaskController>() != null);
            if (canvases.Count <= 1) return canvases.Count == 1 ? canvases[0] : null;
            canvases.RemoveAll(canvas => canvas.GetComponentInChildren<StarHUD>(true) == null
                && canvas.GetComponentInChildren<TutorialSignUI>(true) == null
                && canvas.GetComponentInChildren<GoalCompleteUI>(true) == null);
            needsSelection = canvases.Count != 1;
            return canvases.Count == 1 ? canvases[0] : null;
        }

        private static void FillLabel(SerializedProperty property, Transform child)
        {
            if (property.objectReferenceValue == null && child != null)
                property.objectReferenceValue = child.GetComponent<TMP_Text>();
        }

        private static TextMeshProUGUI CreateLabel(string name, Transform parent, TMP_FontAsset font,
            float size, Vector2 position, Vector2 dimensions)
        {
            var owner = new GameObject(name, typeof(RectTransform));
            owner.transform.SetParent(parent, false);
            owner.layer = parent.gameObject.layer;
            var rect = (RectTransform)owner.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = position;
            rect.sizeDelta = dimensions;
            var label = owner.AddComponent<TextMeshProUGUI>();
            label.font = font;
            label.fontSize = size;
            label.color = Color.white;
            label.alignment = TextAlignmentOptions.Center;
            label.raycastTarget = false;
            return label;
        }
    }
}
