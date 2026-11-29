using System;
using System.Collections.Generic;
using ShadowPath.Shadow;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Bookmark = ShadowPath.Editor.Levels.LevelToolkitBookmarkStore.Bookmark;

namespace ShadowPath.Editor.Levels
{
    internal sealed class LevelToolkitBookmarkPanel
    {
        private readonly Dictionary<ShadowSystem, string> systemIds = new Dictionary<ShadowSystem, string>();
        private readonly HashSet<string> existingSystemIds = new HashSet<string>(StringComparer.Ordinal);
        private IReadOnlyList<ShadowSystem> indexedSystems;
        private Scene indexedScene;
        private string indexedPath;
        private string sceneGuid;
        private string activeSceneGuid;
        private string activeSystemId;
        private bool expanded;
        private bool showMissing;
        private string draftName;
        private string draftNote = string.Empty;
        private string search = string.Empty;
        private string editingId;
        private string editedName;
        private string editedNote;
        private string feedback;
        private MessageType feedbackType;
        private Vector2 scroll;
        private Vector2 missingScroll;

        internal void Draw(Scene scene, LevelToolkitShadowPreview preview)
        {
            expanded = EditorGUILayout.Foldout(expanded, "Preview Light Bookmarks", true);
            if (!expanded) return;

            RefreshIdentifiers(scene, preview.Systems);
            ShadowSystem system = preview.ResolveSystem();
            string systemId = system != null && systemIds.TryGetValue(system, out string id) ? id : null;
            if (sceneGuid != activeSceneGuid || systemId != activeSystemId)
            {
                activeSceneGuid = sceneGuid;
                activeSystemId = systemId;
                draftName = null;
                draftNote = string.Empty;
                editingId = feedback = null;
                scroll = missingScroll = Vector2.zero;
            }

            if (string.IsNullOrEmpty(sceneGuid))
            {
                EditorGUILayout.HelpBox("Save this scene before creating persistent preview light bookmarks.", MessageType.Info);
                return;
            }

            var store = LevelToolkitBookmarkStore.Instance;
            if (store.Error != null)
            {
                EditorGUILayout.HelpBox(store.Error, MessageType.Error);
                if (GUILayout.Button("Reload Bookmark File")) store.Reload();
                if (store.Error != null) return;
            }

            Vector3? current = preview.BookmarkPosition(system, true);
            Vector3? virtualPosition = preview.UsesVirtualLight ? current : preview.StoredVirtualLightPosition;
            EditorGUILayout.LabelField("Virtual Light Position",
                virtualPosition.HasValue ? FormatPosition(virtualPosition.Value) : "Unavailable");
            if (!preview.UsesVirtualLight)
                EditorGUILayout.LabelField("Scene Light Position", current.HasValue ? FormatPosition(current.Value) : "Unavailable");

            if (systemId == null)
            {
                EditorGUILayout.HelpBox(system == null
                    ? "Choose an active Shadow System to access its bookmarks."
                    : "Save this scene so the Shadow System has a persistent object ID.", MessageType.Info);
            }
            else
            {
                EditorGUILayout.LabelField("Shadow System", system.name);
                draftName ??= NextPuzzleName(store.Bookmarks);
                draftName = EditorGUILayout.TextField("Bookmark Name", draftName);
                EditorGUILayout.LabelField("Optional Note");
                draftNote = EditorGUILayout.TextArea(draftNote, GUILayout.MinHeight(35f));
                using (new EditorGUI.DisabledScope(!current.HasValue))
                    if (GUILayout.Button("Save Current Position")) Save(store, preview, system);
                if (!preview.UsesVirtualLight)
                    EditorGUILayout.HelpBox("Saving from Scene Light mode asks to switch to Virtual Light and copy the scene light position.", MessageType.Info);
            }

            if (feedback != null) EditorGUILayout.HelpBox(feedback, feedbackType);
            search = EditorGUILayout.TextField("Search by Name", search);

            int missing = 0;
            bool found = false;
            bool canUpdate = preview.UsesVirtualLight && current.HasValue;
            using (var scope = new EditorGUILayout.ScrollViewScope(scroll, GUILayout.MaxHeight(270f)))
            {
                scroll = scope.scrollPosition;
                foreach (Bookmark bookmark in store.Bookmarks)
                {
                    if (bookmark.SceneGuid != sceneGuid) continue;
                    if (!existingSystemIds.Contains(bookmark.ShadowSystemId))
                    {
                        if (MatchesSearch(bookmark)) missing++;
                        continue;
                    }
                    if (bookmark.ShadowSystemId != systemId || !MatchesSearch(bookmark)) continue;
                    found = true;
                    DrawBookmark(store, preview, system, bookmark, true, canUpdate);
                }
            }
            if (!found && systemId != null)
                EditorGUILayout.HelpBox("No bookmarks match this Shadow System and search.", MessageType.Info);

            if (missing <= 0) return;
            showMissing = EditorGUILayout.Foldout(showMissing, $"Missing Shadow Systems in This Scene ({missing})", true);
            if (!showMissing) return;

            EditorGUILayout.HelpBox("These saved positions refer to missing Shadow Systems. Their data is retained.", MessageType.Warning);
            using (var scope = new EditorGUILayout.ScrollViewScope(missingScroll, GUILayout.MaxHeight(230f)))
            {
                missingScroll = scope.scrollPosition;
                foreach (Bookmark bookmark in store.Bookmarks)
                    if (bookmark.SceneGuid == sceneGuid && !existingSystemIds.Contains(bookmark.ShadowSystemId) && MatchesSearch(bookmark))
                        DrawBookmark(store, preview, system, bookmark, false, false);
            }
        }

        private void RefreshIdentifiers(Scene scene, IReadOnlyList<ShadowSystem> systems)
        {
            if (scene == indexedScene && indexedPath == scene.path && ReferenceEquals(systems, indexedSystems)) return;
            indexedScene = scene;
            indexedPath = scene.path;
            indexedSystems = systems;
            sceneGuid = string.IsNullOrEmpty(scene.path) ? null
                : AssetDatabase.AssetPathToGUID(scene.path, AssetPathToGUIDOptions.OnlyExistingAssets);
            systemIds.Clear();
            existingSystemIds.Clear();
            if (string.IsNullOrEmpty(sceneGuid)) return;

            foreach (ShadowSystem system in systems)
            {
                if (system == null) continue;
                GlobalObjectId id = GlobalObjectId.GetGlobalObjectIdSlow(system);
                if (id.targetObjectId == 0 || id.assetGUID.ToString() != sceneGuid
                    || GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) != system) continue;
                string key = id.ToString();
                systemIds.Add(system, key);
                existingSystemIds.Add(key);
            }
        }

        private void Save(LevelToolkitBookmarkStore store, LevelToolkitShadowPreview preview, ShadowSystem system)
        {
            bool switchMode = !preview.UsesVirtualLight;
            if (switchMode && !EditorUtility.DisplayDialog("Save Preview Light Bookmark",
                "Switch to Virtual Light and save a copy of the current scene light position?", "Switch and Save", "Cancel"))
                return;

            Vector3? position = preview.BookmarkPosition(system, true);
            if (!position.HasValue)
            {
                ShowFeedback("The light position is no longer available for this Shadow System.", MessageType.Warning);
                return;
            }

            string name = string.IsNullOrWhiteSpace(draftName) ? NextPuzzleName(store.Bookmarks) : draftName.Trim();
            var bookmark = new Bookmark(Guid.NewGuid().ToString("N"), name, position.Value, sceneGuid, activeSystemId, draftNote.Trim());
            if (!store.Write(bookmark)) return;

            if (switchMode) preview.RestoreBookmarkPosition(system, position.Value, frame: false, enablePreview: false);
            draftName = null;
            draftNote = string.Empty;
            ShowFeedback($"Saved {name}.", MessageType.Info);
        }

        private void DrawBookmark(LevelToolkitBookmarkStore store, LevelToolkitShadowPreview preview,
            ShadowSystem system, Bookmark bookmark, bool canLoad, bool canUpdate)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(bookmark.Name, EditorStyles.boldLabel);
                EditorGUILayout.LabelField("XYZ", FormatPosition(bookmark.Position));
                if (bookmark.Note.Length != 0)
                    EditorGUILayout.LabelField(bookmark.Note, EditorStyles.wordWrappedLabel);
                if (!canLoad)
                    EditorGUILayout.LabelField("Invalid · missing Shadow System", EditorStyles.miniLabel);

                using (new EditorGUILayout.HorizontalScope())
                using (new EditorGUI.DisabledScope(!canLoad))
                {
                    if (GUILayout.Button("Load")) Load(preview, system, bookmark, false);
                    using (new EditorGUI.DisabledScope(SceneView.lastActiveSceneView == null))
                        if (GUILayout.Button("Load & Frame")) Load(preview, system, bookmark, true);
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Rename / Edit Note"))
                    {
                        editingId = bookmark.Id;
                        editedName = bookmark.Name;
                        editedNote = bookmark.Note;
                    }
                    using (new EditorGUI.DisabledScope(!canUpdate))
                        if (GUILayout.Button("Update Position")) UpdatePosition(store, preview, system, bookmark);
                    if (GUILayout.Button("Delete") && EditorUtility.DisplayDialog("Delete Preview Light Bookmark",
                        $"Permanently delete “{bookmark.Name}”?", "Delete", "Cancel"))
                    {
                        if (store.Write(bookmark, true))
                        {
                            if (editingId == bookmark.Id) editingId = null;
                            ShowFeedback($"Deleted {bookmark.Name}.", MessageType.Info);
                        }
                    }
                }
                if (editingId == bookmark.Id) EditMetadata(store, bookmark);
            }
        }

        private void EditMetadata(LevelToolkitBookmarkStore store, Bookmark bookmark)
        {
            editedName = EditorGUILayout.TextField("Name", editedName);
            EditorGUILayout.LabelField("Note");
            editedNote = EditorGUILayout.TextArea(editedNote, GUILayout.MinHeight(35f));
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(editedName)))
                    if (GUILayout.Button("Save Changes")
                        && store.Write(bookmark.WithMetadata(editedName.Trim(), editedNote.Trim())))
                    {
                        editingId = null;
                        ShowFeedback("Bookmark details saved.", MessageType.Info);
                    }
                if (GUILayout.Button("Cancel")) editingId = null;
            }
        }

        private void Load(LevelToolkitShadowPreview preview, ShadowSystem system, Bookmark bookmark, bool frame)
        {
            if (!preview.RestoreBookmarkPosition(system, bookmark.Position, frame))
                ShowFeedback("The bookmark belongs to a different or unavailable Shadow System.", MessageType.Warning);
            else
                ShowFeedback($"Loaded {bookmark.Name}.", MessageType.Info);
        }

        private void UpdatePosition(LevelToolkitBookmarkStore store, LevelToolkitShadowPreview preview,
            ShadowSystem system, Bookmark bookmark)
        {
            if (!EditorUtility.DisplayDialog("Update Preview Light Bookmark",
                $"Replace the saved position of “{bookmark.Name}” with the current Virtual Light position?", "Update Position", "Cancel")) return;

            Vector3? position = preview.BookmarkPosition(system, false);
            if (!position.HasValue)
            {
                ShowFeedback("Use Virtual Light mode with this Shadow System before updating a saved position.", MessageType.Warning);
                return;
            }
            if (store.Write(bookmark.WithPosition(position.Value)))
                ShowFeedback($"Updated {bookmark.Name}.", MessageType.Info);
        }

        private string NextPuzzleName(IReadOnlyList<Bookmark> bookmarks)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Bookmark bookmark in bookmarks)
                if (bookmark.SceneGuid == sceneGuid && bookmark.ShadowSystemId == activeSystemId)
                    names.Add(bookmark.Name);
            for (int number = 1; ; number++)
            {
                string name = $"Puzzle {number:D2}";
                if (!names.Contains(name)) return name;
            }
        }

        private bool MatchesSearch(Bookmark bookmark) =>
            bookmark.Name.IndexOf(search.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;

        private static string FormatPosition(Vector3 position) => $"{position.x:G9}, {position.y:G9}, {position.z:G9}";

        private void ShowFeedback(string message, MessageType type)
        {
            feedback = message;
            feedbackType = type;
        }
    }
}
