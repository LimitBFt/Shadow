using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace ShadowPath.Editor.Levels
{
    internal sealed class LevelToolkitBookmarkStore
    {
        internal const string RelativePath = "UserSettings/CASTPreviewLightBookmarks.json";
        private const int CurrentVersion = 1;

        [Serializable]
        internal sealed class Bookmark
        {
            [SerializeField] private string id;
            [SerializeField] private string name;
            [SerializeField] private Vector3 position;
            [SerializeField] private string sceneGuid;
            [SerializeField] private string shadowSystemId;
            [SerializeField] private string note;

            internal string Id => id;
            internal string Name => name;
            internal Vector3 Position => position;
            internal string SceneGuid => sceneGuid;
            internal string ShadowSystemId => shadowSystemId;
            internal string Note => note ?? string.Empty;

            internal Bookmark(string id, string name, Vector3 position, string sceneGuid, string shadowSystemId, string note)
            {
                this.id = id;
                this.name = name;
                this.position = position;
                this.sceneGuid = sceneGuid;
                this.shadowSystemId = shadowSystemId;
                this.note = note;
            }

            internal Bookmark WithPosition(Vector3 value) => new Bookmark(id, name, value, sceneGuid, shadowSystemId, note);

            internal Bookmark WithMetadata(string title, string text) =>
                new Bookmark(id, title, position, sceneGuid, shadowSystemId, text);
        }

        [Serializable]
        private sealed class Document
        {
            [SerializeField] private int version;
            [SerializeField] private List<Bookmark> bookmarks;

            internal int Version => version;
            internal List<Bookmark> Bookmarks => bookmarks;

            internal Document(List<Bookmark> bookmarks)
            {
                version = CurrentVersion;
                this.bookmarks = bookmarks;
            }
        }

        private static LevelToolkitBookmarkStore instance;
        internal static LevelToolkitBookmarkStore Instance => instance ??= new LevelToolkitBookmarkStore();

        private readonly string path = Path.Combine(Directory.GetParent(Application.dataPath).FullName, RelativePath);
        private List<Bookmark> bookmarks = new List<Bookmark>();
        private string loadedText;
        internal IReadOnlyList<Bookmark> Bookmarks => bookmarks;
        internal string Error { get; private set; }

        private LevelToolkitBookmarkStore() => Reload();

        internal void Reload()
        {
            try
            {
                string text = ReadFile();
                var entries = new List<Bookmark>();
                if (text != null)
                {
                    Document document = JsonUtility.FromJson<Document>(text);
                    if (document == null || document.Version != CurrentVersion || document.Bookmarks == null)
                        throw new InvalidDataException("The bookmark file format or version is invalid.");
                    entries = document.Bookmarks;
                    var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (Bookmark bookmark in entries)
                    {
                        if (!IsValid(bookmark) || !ids.Add(bookmark.Id))
                            throw new InvalidDataException("The bookmark file contains invalid data or duplicate IDs.");
                    }
                }
                bookmarks = entries;
                loadedText = text;
                Error = null;
            }
            catch (Exception exception) when (IsFileError(exception))
            {
                Error = $"Could not load {RelativePath}. {exception.Message}";
            }
        }

        internal bool Write(Bookmark bookmark, bool delete = false)
        {
            if (Error != null) return false;
            if (!IsValid(bookmark))
            {
                Error = "Could not save the bookmark because its name, context or position is invalid.";
                return false;
            }
            var candidate = new List<Bookmark>(bookmarks);
            int index = candidate.FindIndex(saved => saved.Id == bookmark.Id);
            if (delete)
            {
                if (index < 0) return false;
                candidate.RemoveAt(index);
            }
            else if (index >= 0) candidate[index] = bookmark;
            else candidate.Add(bookmark);

            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                // Keep changes staged in memory until the replacement has succeeded.
                string current = ReadFile();
                if (!string.Equals(current, loadedText, StringComparison.Ordinal))
                    throw new IOException("The file changed outside this window. Reload the bookmark file before saving again.");

                string text = JsonUtility.ToJson(new Document(candidate), true);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(temporary, text);
                if (current == null) File.Move(temporary, path);
                else File.Replace(temporary, path, null);

                bookmarks = candidate;
                loadedText = text;
                return true;
            }
            catch (Exception exception) when (IsFileError(exception))
            {
                Error = $"Could not save {RelativePath}. {exception.Message}";
                return false;
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception exception) when (IsFileError(exception)) { Debug.LogWarning(exception.Message); }
            }
        }

        private string ReadFile()
        {
            try { return File.ReadAllText(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private static bool IsValid(Bookmark bookmark) => bookmark != null && Guid.TryParseExact(bookmark.Id, "N", out _)
            && !string.IsNullOrWhiteSpace(bookmark.Name) && Guid.TryParseExact(bookmark.SceneGuid, "N", out _)
            && !string.IsNullOrEmpty(bookmark.ShadowSystemId)
            && GlobalObjectId.TryParse(bookmark.ShadowSystemId, out GlobalObjectId system)
            && system.targetObjectId != 0 && system.assetGUID.ToString() == bookmark.SceneGuid && IsFinite(bookmark.Position);

        internal static bool IsFinite(Vector3 position) => LevelToolkitProjection.Finite(position.x)
            && LevelToolkitProjection.Finite(position.y) && LevelToolkitProjection.Finite(position.z);

        private static bool IsFileError(Exception exception) => exception is IOException or UnauthorizedAccessException
            or System.Security.SecurityException or ArgumentException or InvalidOperationException or NotSupportedException;
    }
}
