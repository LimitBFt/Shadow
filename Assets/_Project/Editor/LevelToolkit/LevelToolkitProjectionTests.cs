#if SHADOWPATH_ENABLE_EDITMODE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using ShadowPath.Editor.Stars;
using ShadowPath.Stars;
using UnityEngine;

namespace ShadowPath.Editor.Levels
{
    public sealed class LevelToolkitProjectionTests
    {
        [Test]
        public void VirtualProjectionUsesAnIndependentPositionAndKeepsSceneReferences()
        {
            var light = new GameObject("Light");
            var wall = new GameObject("Wall");
            try
            {
                light.transform.position = Vector3.back * 10f;
                Vector3 virtualPosition = new Vector3(2f, 0f, -10f);
                Vector3 sample = Vector3.back * 5f;
                var scene = new LevelToolkitProjection(light.transform, wall.transform);
                var preview = scene.WithLightPosition(virtualPosition);

                Assert.That(preview.IsVirtual, Is.True);
                Assert.That(preview.LightSource, Is.SameAs(light.transform));
                Assert.That(preview.Plane, Is.SameAs(wall.transform));
                Assert.That(preview.TryProject(sample, out Vector3 projected, true), Is.True);
                Assert.That(projected.x, Is.EqualTo(-2f).Within(.0001f));
                Assert.That(light.transform.position, Is.EqualTo(Vector3.back * 10f));

                light.transform.position += Vector3.right;
                scene = new LevelToolkitProjection(light.transform, wall.transform);
                Assert.That(scene.IsVirtual, Is.False);
                Assert.That(scene.TryProject(sample, out Vector3 scenePoint, true), Is.True);
                Assert.That(scenePoint.x, Is.EqualTo(-1f).Within(.0001f));
                Assert.That(scene.WithLightPosition(virtualPosition).TryProject(sample, out Vector3 virtualPoint, true), Is.True);
                Assert.That(virtualPoint.x, Is.EqualTo(projected.x).Within(.0001f));
            }
            finally
            {
                Object.DestroyImmediate(wall);
                Object.DestroyImmediate(light);
            }
        }

        [Test]
        public void HoleProjectionPreservesAllTenRadiiAndRejectsPanelBeyondWall()
        {
            var light = new GameObject("Light");
            var wall = new GameObject("Wall");
            var owner = new GameObject("Panel");
            try
            {
                light.transform.position = Vector3.back * 10f;
                owner.transform.position = Vector3.back * 5f;
                StarCutoutPanel panel = owner.AddComponent<StarCutoutPanel>();
                var projection = new LevelToolkitProjection(light.transform, wall.transform);
                var local = new Vector2[StarCutoutPanel.HolePointCount];
                var aperture = new Vector3[StarCutoutPanel.HolePointCount];

                Assert.That(projection.TryProjectHole(panel, local, aperture, out Vector3 center), Is.True);
                Assert.That(center.sqrMagnitude, Is.LessThan(0.000001f));
                for (int i = 0; i < aperture.Length; i++)
                    Assert.That(Vector3.Distance(center, aperture[i]),
                        Is.EqualTo(i % 2 == 0 ? 1.7f : .765f).Within(.0001f));
                Assert.That(projection.TryOuterRadius(aperture, center, out float radius), Is.True);
                Assert.That(radius, Is.EqualTo(1.7f).Within(.0001f));

                owner.transform.rotation = Quaternion.Euler(0f, 30f, 0f);
                Assert.That(projection.TryProjectHole(panel, local, aperture, out center), Is.True);
                Assert.That(projection.IsParallel(panel), Is.False);
                Assert.That(projection.TryOuterRadius(aperture, center, out _), Is.False);

                owner.transform.position = Vector3.forward * 2f;
                Assert.That(projection.TryProjectHole(panel, local, aperture, out _), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(wall);
                Object.DestroyImmediate(light);
            }
        }

        [Test]
        public void NewPanelUsesIndependentDetectionDepth()
        {
            var owner = new GameObject("Panel");
            try
            {
                StarCutoutPanel panel = owner.AddComponent<StarCutoutPanel>();
                StarCutoutPanelSetup.ApplyNewPanelDefaults(panel);
                Mesh mesh = owner.GetComponent<MeshFilter>().sharedMesh;
                Assert.That(mesh.bounds.size.z, Is.EqualTo(.005f).Within(.000001f));
                Assert.That(owner.GetComponent<BoxCollider>().size.z, Is.EqualTo(.15f).Within(.000001f));

                Vector3[] vertices = mesh.vertices;
                int[] triangles = mesh.triangles;
                var unique = new Dictionary<Vector3, int>();
                var edges = new Dictionary<(int, int), int>();
                float volume = 0f;
                for (int i = 0; i < triangles.Length; i += 3)
                {
                    Vector3 a = vertices[triangles[i]], b = vertices[triangles[i + 1]], c = vertices[triangles[i + 2]];
                    volume += Vector3.Dot(a, Vector3.Cross(b, c)) / 6f;
                    CountEdge(a, b);
                    CountEdge(b, c);
                    CountEdge(c, a);
                }
                foreach (int edgeCount in edges.Values) Assert.That(edgeCount, Is.EqualTo(2));
                Assert.That(volume, Is.GreaterThan(0f).And.LessThan(3f * 3f * .005f));

                int VertexIndex(Vector3 vertex)
                {
                    if (unique.TryGetValue(vertex, out int index)) return index;
                    index = unique.Count;
                    unique.Add(vertex, index);
                    return index;
                }

                void CountEdge(Vector3 a, Vector3 b)
                {
                    int first = VertexIndex(a), second = VertexIndex(b);
                    var edge = first < second ? (first, second) : (second, first);
                    edges.TryGetValue(edge, out int count);
                    edges[edge] = count + 1;
                }
            }
            finally
            {
                Object.DestroyImmediate(owner);
            }
        }

        [Test]
        public void VisualFitUsesModelUnitsAndIsStableWithScaledRotatedParents()
        {
            var light = new GameObject("Light");
            var wall = new GameObject("Wall");
            var parent = new GameObject("Parent");
            var visual = new GameObject("Visual");
            try
            {
                visual.transform.SetParent(parent.transform, false);
                visual.transform.localScale = new Vector3(2f, 2f, 2f);
                visual.transform.localRotation = Quaternion.Euler(0f, 0f, 32f);
                parent.transform.localScale = new Vector3(2f, 3f, 1f);
                Renderer renderer = visual.AddComponent<MeshRenderer>();
                var edges = new[]
                {
                    new Vector3(-2f, -1f), new Vector3(2f, -1f),
                    new Vector3(2f, -1f), new Vector3(0f, 1f),
                    new Vector3(0f, 1f), new Vector3(-2f, -1f)
                };
                var projection = new LevelToolkitProjection(light.transform, wall.transform);
                var desired = new Vector2(1.7f, 2.2f);

                Assert.That(LevelToolkitVisualProfile.TryFit(projection, visual, renderer, edges, desired,
                    out Vector3 first, out Vector3[] contour), Is.True);
                Vector2 size = projection.Size(contour);
                Assert.That(size.x, Is.LessThanOrEqualTo(desired.x + .0001f));
                Assert.That(size.y, Is.LessThanOrEqualTo(desired.y + .0001f));
                Assert.That(Mathf.Min(Mathf.Abs(size.x - desired.x), Mathf.Abs(size.y - desired.y)), Is.LessThan(.0001f));

                visual.transform.localScale = first;
                Assert.That(LevelToolkitVisualProfile.TryFit(projection, visual, renderer, edges, desired,
                    out Vector3 second, out _), Is.True);
                Assert.That(Vector3.Distance(first, second), Is.LessThan(.00001f));
            }
            finally
            {
                Object.DestroyImmediate(parent);
                Object.DestroyImmediate(wall);
                Object.DestroyImmediate(light);
            }
        }
    }
}
#endif
