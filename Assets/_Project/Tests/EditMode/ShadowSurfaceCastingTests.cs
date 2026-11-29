#if UNITY_EDITOR && SHADOWPATH_ENABLE_EDITMODE_TESTS
using NUnit.Framework;
using ShadowPath.Shadow;
using UnityEditor;
using UnityEngine;

namespace ShadowPath.Tests.EditMode
{
    public sealed class ShadowSurfaceCastingTests
    {
        [TestCase(false, false, true)]
        [TestCase(true, false, false)]
        [TestCase(false, true, false)]
        public void SurfaceModeRequiresPlanarityAndOneWinding(bool reverseSecondFace, bool offsetSecondFace, bool expected)
        {
            var owner = new GameObject("Caster");
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[]
                {
                    new Vector3(-1f, -1f, .25f), new Vector3(1f, -1f, .25f), new Vector3(1f, 1f, .25f),
                    new Vector3(-1f, -1f, offsetSecondFace ? .3f : .25f),
                    new Vector3(1f, 1f, offsetSecondFace ? .3f : .25f),
                    new Vector3(-1f, 1f, offsetSecondFace ? .3f : .25f)
                };
                mesh.triangles = reverseSecondFace ? new[] { 0, 1, 2, 3, 5, 4 } : new[] { 0, 1, 2, 3, 4, 5 };
                var caster = CreateCaster(owner, mesh);
                Assert.That(caster.TryGetSurfaceNormal(out Vector3 normal), Is.EqualTo(expected));
                if (expected) Assert.That(normal, Is.EqualTo(Vector3.forward));

                Assert.That(caster.AllowsProjection(Vector3.forward, out bool singleSided), Is.True);
                Assert.That(singleSided, Is.EqualTo(expected));
                Assert.That(caster.AllowsProjection(Vector3.zero, out _), Is.EqualTo(!expected));
                Assert.That(caster.ProjectionHullEpsilon(.0001f), Is.EqualTo(expected ? .000001f : .0001f));
            }
            finally
            {
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void ClosedCubeKeepsStandardProjectionOnEitherSide()
        {
            var owner = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                var caster = owner.AddComponent<ShadowCaster>();
                Assert.That(caster.Mode, Is.EqualTo(ShadowCaster.CastMode.Standard));
                Assert.That(caster.TryGetSurfaceNormal(out _), Is.False);
                var settings = new SerializedObject(caster);
                settings.FindProperty("castMode").enumValueIndex = (int)ShadowCaster.CastMode.SingleSidedSurface;
                settings.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(caster.AllowsProjection(Vector3.forward, out bool singleSided), Is.True);
                Assert.That(singleSided, Is.False);
                Assert.That(caster.AllowsProjection(Vector3.back, out _), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(owner);
            }
        }

        [Test]
        public void CheckpointRebuildClearsBackFacesAndRestoresColliderWhenFrontReturns()
        {
            var wall = new GameObject("Wall");
            var light = new GameObject("Light");
            var owner = new GameObject("Caster");
            Mesh mesh = CreateQuad();
            try
            {
                var caster = CreateCaster(owner, mesh);
                MeshRenderer sourceRenderer = owner.AddComponent<MeshRenderer>();
                owner.transform.position = Vector3.back * 3f;
                owner.transform.rotation = Quaternion.LookRotation(Vector3.back);
                light.transform.position = Vector3.back * 6f;
                ShadowSystem system = ConfigureSystem(wall, light.transform, caster);

                Assert.That(system.TryRebuildForCheckpoint(out string failure), Is.True, failure);
                var shadow = wall.GetComponentInChildren<GeneratedShadow>();
                Assert.That(shadow, Is.Not.Null);
                var collider = shadow.GetComponent<MeshCollider>();
                int frontVersion = shadow.GeometryVersion;
                Assert.That(collider.sharedMesh, Is.Not.Null);

                light.transform.position = Vector3.back * 2f;
                Assert.That(shadow.HasCastingSideChanged(), Is.True);
                Assert.That(system.TryRebuildForCheckpoint(out failure), Is.True, failure);
                Assert.That(shadow.HasValidGeometry, Is.False);
                Assert.That(shadow.GeometryVersion, Is.GreaterThan(frontVersion));
                Assert.That(shadow.GetComponent<MeshFilter>().sharedMesh, Is.Null);
                Assert.That(collider.sharedMesh, Is.Null);
                Assert.That(collider.enabled, Is.False);
                Assert.That(sourceRenderer.enabled, Is.True);
                Assert.That(shadow.HasCastingSideChanged(), Is.False);

                light.transform.position = Vector3.back * 6f;
                Assert.That(system.TryRebuildForCheckpoint(out failure), Is.True, failure);
                Assert.That(shadow.HasValidGeometry, Is.True);
                Assert.That(collider.enabled, Is.True);
                Assert.That(collider.sharedMesh, Is.Not.Null);

                // Facing is nearly parallel to the rays; width shrinks before becoming zero.
                owner.transform.rotation = Quaternion.LookRotation(Vector3.right);
                light.transform.position += Vector3.right;
                Assert.That(system.TryRebuildForCheckpoint(out failure), Is.True, failure);
                float wide = collider.sharedMesh.bounds.size.x;
                light.transform.position -= Vector3.right * .99f;
                Assert.That(system.TryRebuildForCheckpoint(out failure), Is.True, failure);
                Assert.That(collider.sharedMesh.bounds.size.x, Is.LessThan(wide * .02f));
                light.transform.position = Vector3.back * 6f;
                Assert.That(system.TryRebuildForCheckpoint(out failure), Is.True, failure);
                Assert.That(collider.sharedMesh, Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(wall);
                Object.DestroyImmediate(light);
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(mesh);
            }
        }

        private static ShadowSystem ConfigureSystem(GameObject wall, Transform light, ShadowCaster caster)
        {
            var system = wall.AddComponent<ShadowSystem>();
            var settings = new SerializedObject(system);
            settings.FindProperty("autoDetectShadowCasters").boolValue = false;
            settings.FindProperty("lightSource").objectReferenceValue = light;
            settings.FindProperty("projectionPlane").objectReferenceValue = wall.transform;
            var casters = settings.FindProperty("shadowCasters");
            casters.arraySize = 1;
            casters.GetArrayElementAtIndex(0).objectReferenceValue = caster;
            settings.ApplyModifiedPropertiesWithoutUndo();
            return system;
        }

        private static ShadowCaster CreateCaster(GameObject owner, Mesh mesh)
        {
            owner.AddComponent<MeshFilter>().sharedMesh = mesh;
            var caster = owner.AddComponent<ShadowCaster>();
            var settings = new SerializedObject(caster);
            settings.FindProperty("castMode").enumValueIndex = (int)ShadowCaster.CastMode.SingleSidedSurface;
            settings.ApplyModifiedPropertiesWithoutUndo();
            return caster;
        }

        private static Mesh CreateQuad()
        {
            var mesh = new Mesh
            {
                vertices = new[]
                {
                    new Vector3(-.5f, -.5f), new Vector3(.5f, -.5f),
                    new Vector3(.5f, .5f), new Vector3(-.5f, .5f)
                },
                triangles = new[] { 0, 1, 2, 0, 2, 3 }
            };
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
#endif
