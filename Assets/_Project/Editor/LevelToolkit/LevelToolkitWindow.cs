using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace ShadowPath.Editor.Levels
{
    public sealed class LevelToolkitWindow : EditorWindow
    {
        private static readonly LevelToolkitCreation.Kind[] Kinds =
            (LevelToolkitCreation.Kind[])Enum.GetValues(typeof(LevelToolkitCreation.Kind));

        private static readonly string[] Tabs = { "Create", "Validate", "Shadow Preview", "Star Alignment" };

        private readonly List<string> creationNotes = new List<string>();
        private List<LevelToolkitValidator.Issue> issues;
        private Scene validatedScene;
        private int tab;
        private Vector2 scroll;
        private string creationStatus;
        private bool creationFailed;
        private LevelToolkitShadowPreview preview;

        private void OnEnable() => preview = new LevelToolkitShadowPreview(Repaint);

        private void OnDisable()
        {
            preview?.Dispose();
            preview = null;
        }

        [MenuItem("Tools/CAST/Level Toolkit")]
        private static void Open()
        {
            var window = GetWindow<LevelToolkitWindow>("Level Toolkit");
            window.minSize = new Vector2(465f, 360f);
            window.Show();
        }

        private void OnGUI()
        {
            Scene scene = SceneManager.GetActiveScene();
            int nextTab = GUILayout.Toolbar(tab, Tabs);
            if (nextTab != tab)
            {
                tab = nextTab;
                scroll = Vector2.zero;
            }
            preview.SetAlignmentTab(tab == 3);

            if (!LevelToolkitScene.CanWork(scene))
            {
                EditorGUILayout.HelpBox("Open a level scene in Edit Mode to use the toolkit.", MessageType.Info);
                return;
            }

            EditorGUILayout.LabelField("Active Scene", string.IsNullOrEmpty(scene.name) ? "Untitled" : scene.name);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            try
            {
                switch (tab)
                {
                    case 0: DrawCreate(scene); break;
                    case 1: DrawValidate(scene); break;
                    case 2: preview.DrawControls(scene); break;
                    case 3: preview.DrawAlignment(scene); break;
                }
            }
            finally
            {
                EditorGUILayout.EndScrollView();
            }
        }

        private void DrawCreate(Scene scene)
        {
            foreach (LevelToolkitCreation.Kind kind in Kinds)
            {
                if (!GUILayout.Button(LevelToolkitCreation.Label(kind))) continue;

                RunCreation(() =>
                {
                    LevelToolkitCreation.Create(scene, kind, creationNotes);
                    issues = null;
                    creationStatus = $"Created {LevelToolkitCreation.Label(kind)}.";
                });
            }

            EditorGUILayout.Space();
            if (GUILayout.Button("Set Up Interaction Mode HUD"))
            {
                RunCreation(() =>
                {
                    LevelToolkitGameplaySetup.SetUpHUD(scene, creationNotes);
                    issues = null;
                    creationStatus = creationNotes.Count == 0 ? "Interaction Mode HUD is ready." : null;
                });
            }

            if (GUILayout.Button("Repair Selected Objects"))
            {
                RunCreation(() =>
                {
                    int count = LevelToolkitGameplaySetup.RepairSelection(scene, creationNotes);
                    issues = null;
                    creationStatus = count > 0 ? $"Repaired {count} selected object or HUD configurations."
                        : "No selected object configurations were repaired.";
                });
            }

            if (GUILayout.Button("Create Missing Prefab Templates"))
            {
                RunCreation(() =>
                {
                    int count = LevelToolkitCreation.CreateMissingTemplates();
                    creationStatus = count == 0 ? "All template paths are already in use."
                        : $"Saved {count} Prefab templates in {LevelToolkitCreation.TemplateFolder}.";
                });
            }

            if (!string.IsNullOrEmpty(creationStatus))
                EditorGUILayout.HelpBox(creationStatus, creationFailed ? MessageType.Error : MessageType.Info);
            foreach (string note in creationNotes)
                EditorGUILayout.HelpBox(note, MessageType.Warning);
        }

        private void RunCreation(Action action)
        {
            creationNotes.Clear();
            creationFailed = false;
            try
            {
                action();
            }
            catch (Exception exception)
            {
                creationFailed = true;
                creationStatus = exception.Message;
                Debug.LogException(exception);
            }
        }

        private void DrawValidate(Scene scene)
        {
            if (GUILayout.Button("Validate Current Scene"))
            {
                issues = LevelToolkitValidator.Validate(scene);
                validatedScene = scene;
            }

            if (issues == null || validatedScene != scene) return;

            DrawIssues(MessageType.Error, "Error");
            DrawIssues(MessageType.Warning, "Warning");
            DrawIssues(MessageType.Info, "Info");
        }

        private void DrawIssues(MessageType severity, string heading)
        {
            int count = 0;
            foreach (LevelToolkitValidator.Issue issue in issues)
                if (issue.Severity == severity) count++;
            EditorGUILayout.Space();
            EditorGUILayout.LabelField($"{heading} ({count})", EditorStyles.boldLabel);
            foreach (LevelToolkitValidator.Issue issue in issues)
            {
                if (issue.Severity != severity) continue;
                EditorGUILayout.BeginHorizontal();
                string prefix = issue.Context != null ? $"{issue.Context.name} · " : "";
                EditorGUILayout.HelpBox(prefix + issue.Text, severity);
                if (issue.Context != null && GUILayout.Button("Select", GUILayout.Width(55f)))
                {
                    Object target = issue.Context.gameObject;
                    Selection.activeObject = target;
                    EditorGUIUtility.PingObject(target);
                }
                EditorGUILayout.EndHorizontal();
            }
        }
    }
}
