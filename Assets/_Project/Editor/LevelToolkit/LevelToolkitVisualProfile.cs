using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace ShadowPath.Editor.Levels
{
    internal sealed class LevelToolkitVisualProfile
    {
        private readonly Dictionary<Object, Vector3[]> profiles = new Dictionary<Object, Vector3[]>();

        internal void Clear() => profiles.Clear();

        internal bool TryGet(GameObject visual, out Renderer renderer, out Vector3[] edges)
        {
            renderer = null;
            edges = null;
            if (visual == null) return false;

            // Both alignment states can be inspected while their visual roots are hidden.
            foreach (Renderer candidate in visual.GetComponentsInChildren<Renderer>(true))
            {
                if (candidate is not MeshRenderer && candidate is not SpriteRenderer) continue;
                if (renderer != null) return false;
                renderer = candidate;
            }

            Object asset = renderer switch
            {
                MeshRenderer mesh => mesh.GetComponent<MeshFilter>()?.sharedMesh,
                SpriteRenderer sprite when sprite.drawMode == SpriteDrawMode.Simple => sprite.sprite,
                _ => null
            };
            if (asset == null) return false;
            if (!profiles.TryGetValue(asset, out edges))
            {
                edges = Build(asset);
                profiles.Add(asset, edges);
            }
            return edges.Length > 0;
        }

        internal static Vector3[] ProjectEdges(LevelToolkitProjection projection, GameObject visual, Renderer renderer,
            Vector3[] edges, Vector3 visualScale)
        {
            Transform root = visual.transform;
            Matrix4x4 parent = root.parent != null ? root.parent.localToWorldMatrix : Matrix4x4.identity;
            Matrix4x4 rootMatrix = parent * Matrix4x4.TRS(root.localPosition, root.localRotation, visualScale);
            Matrix4x4 rendererMatrix = Matrix4x4.identity;
            for (Transform node = renderer.transform; node != root; node = node.parent)
                rendererMatrix = Matrix4x4.TRS(node.localPosition, node.localRotation, node.localScale) * rendererMatrix;
            Matrix4x4 matrix = rootMatrix * rendererMatrix;
            if (renderer is SpriteRenderer sprite)
                matrix *= Matrix4x4.Scale(new Vector3(sprite.flipX ? -1f : 1f, sprite.flipY ? -1f : 1f, 1f));

            var projected = new Vector3[edges.Length];
            for (int i = 0; i < edges.Length; i++)
                projected[i] = projection.ToWorld(projection.ToPlane(matrix.MultiplyPoint3x4(edges[i])));
            return projected;
        }

        internal static bool TryFit(LevelToolkitProjection projection, GameObject visual, Renderer renderer,
            Vector3[] edges, Vector2 targetSize, out Vector3 scale, out Vector3[] fit)
        {
            scale = default;
            fit = null;
            Vector3 original = visual.transform.localScale;
            float magnitude = Mathf.Max(Mathf.Abs(original.x), Mathf.Max(Mathf.Abs(original.y), Mathf.Abs(original.z)));
            if (!LevelToolkitProjection.Finite(magnitude) || magnitude <= 0f) return false;

            // Use a normalized copy of the authored scale ratios. Running the fit again uses the same basis.
            Vector3 basis = original / magnitude;
            Vector3[] unitContour = ProjectEdges(projection, visual, renderer, edges, basis);
            Vector2 size = projection.Size(unitContour);
            if (!Positive(size.x) || !Positive(size.y) || !Positive(targetSize.x) || !Positive(targetSize.y)) return false;
            float ratio = Mathf.Min(targetSize.x / size.x, targetSize.y / size.y);
            if (!Positive(ratio)) return false;

            scale = basis * ratio;
            fit = ProjectEdges(projection, visual, renderer, edges, scale);
            return true;
        }

        internal static bool SameContour(Vector3[] first, Vector3[] second, float tolerance, bool ignoreOffset = false)
        {
            Vector3 offset = ignoreOffset ? BoundsCenter(first) - BoundsCenter(second) : Vector3.zero;
            return PointsNearEdges(first, second, offset, tolerance) && PointsNearEdges(second, first, -offset, tolerance);
        }

        private static bool Positive(float value) => value > 0.00001f && LevelToolkitProjection.Finite(value);

        private static Vector3 BoundsCenter(Vector3[] points)
        {
            Vector3 min = points[0], max = points[0];
            foreach (Vector3 point in points)
            {
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
            return (min + max) * .5f;
        }

        private static bool PointsNearEdges(Vector3[] points, Vector3[] segments, Vector3 offset, float tolerance)
        {
            // Also sample edge midpoints, so matching corners alone cannot hide a concave-versus-convex mismatch.
            for (int i = 0; i < points.Length; i += 2)
                if (!NearEdge(points[i] - offset, segments, tolerance)
                    || !NearEdge(points[i + 1] - offset, segments, tolerance)
                    || !NearEdge((points[i] + points[i + 1]) * .5f - offset, segments, tolerance))
                    return false;
            return true;
        }

        private static bool NearEdge(Vector3 point, Vector3[] segments, float tolerance)
        {
            for (int i = 0; i < segments.Length; i += 2)
            {
                Vector3 delta = segments[i + 1] - segments[i];
                float denominator = delta.sqrMagnitude;
                float t = denominator > 0f ? Mathf.Clamp01(Vector3.Dot(point - segments[i], delta) / denominator) : 0f;
                if ((point - (segments[i] + delta * t)).sqrMagnitude <= tolerance * tolerance) return true;
            }
            return false;
        }

        private static Vector3[] Build(Object asset)
        {
            Vector3[] positions;
            int[] triangles;
            if (asset is Mesh mesh && mesh.isReadable)
            {
                positions = mesh.vertices;
                var faceIndices = new List<int>();
                for (int i = 0; i < mesh.subMeshCount; i++)
                    if (mesh.GetTopology(i) == MeshTopology.Triangles)
                        faceIndices.AddRange(mesh.GetTriangles(i));
                triangles = faceIndices.ToArray();
            }
            else if (asset is Sprite sprite)
            {
                Vector2[] vertices = sprite.vertices;
                ushort[] indices = sprite.triangles;
                positions = System.Array.ConvertAll(vertices, point => (Vector3)point);
                triangles = System.Array.ConvertAll(indices, index => (int)index);
            }
            else return System.Array.Empty<Vector3>();

            // Build the XY profile of the front-facing triangles. This preserves the star concavities.
            var result = BuildBoundary(positions, triangles, 1);
            return result.Length > 0 ? result : BuildBoundary(positions, triangles, -1);
        }

        private static Vector3[] BuildBoundary(Vector3[] positions, int[] triangles, int facing)
        {
            var indices = new Dictionary<Vector2, int>();
            var unique = new List<Vector3>();
            var edges = new Dictionary<(int, int), int>();
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                Vector3 a = positions[triangles[i]];
                Vector3 b = positions[triangles[i + 1]];
                Vector3 c = positions[triangles[i + 2]];
                if (Vector3.Cross(b - a, c - a).z * facing <= 0.00000001f) continue;

                int ia = Index(a), ib = Index(b), ic = Index(c);
                Count(ia, ib);
                Count(ib, ic);
                Count(ic, ia);
            }

            var contour = new List<Vector3>();
            foreach (var edge in edges)
            {
                if (edge.Value != 1) continue;
                contour.Add(unique[edge.Key.Item1]);
                contour.Add(unique[edge.Key.Item2]);
            }
            return contour.ToArray();

            int Index(Vector3 position)
            {
                Vector2 xy = position;
                if (indices.TryGetValue(xy, out int index)) return index;
                index = unique.Count;
                unique.Add(position);
                indices.Add(xy, index);
                return index;
            }

            void Count(int a, int b)
            {
                var edge = a < b ? (a, b) : (b, a);
                edges.TryGetValue(edge, out int value);
                edges[edge] = value + 1;
            }
        }
    }
}
