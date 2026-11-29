using System.Collections.Generic;
using UnityEngine;

namespace ShadowPath.Shadow
{
    internal readonly struct SingleSidedShadowSurface
    {
        internal const float HullEpsilon = 0.000001f;
        private const float FacingDistanceEpsilon = 0.000001f;

        private readonly Vector3 localPoint;
        internal Vector3 LocalNormal { get; }

        private SingleSidedShadowSurface(Vector3 point, Vector3 normal)
        {
            localPoint = point;
            LocalNormal = normal;
        }

        internal bool IsFrontOf(Transform transform, Vector3 lightPosition)
        {
            Vector3 normal = transform.worldToLocalMatrix.transpose.MultiplyVector(LocalNormal);
            float length = normal.magnitude;
            if (length <= 0f || float.IsInfinity(length) || float.IsNaN(length)) return false;
            Vector3 toLight = lightPosition - transform.TransformPoint(localPoint);
            return Vector3.Dot(toLight, normal / length) > FacingDistanceEpsilon;
        }

        internal static bool TryRead(Mesh mesh, out SingleSidedShadowSurface surface)
        {
            surface = default;
            if (mesh == null || !mesh.isReadable) return false;
            Vector3[] vertices = mesh.vertices;
            if (vertices.Length < 3) return false;

            Vector3 size = mesh.bounds.size;
            float extent = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            float planarityTolerance = Mathf.Max(0.000001f, extent * 0.00001f);
            Vector3 point = default;
            Vector3 normal = default;
            var triangles = new List<int>();
            for (int subMesh = 0; subMesh < mesh.subMeshCount; subMesh++)
            {
                if (mesh.GetTopology(subMesh) != MeshTopology.Triangles) return false;
                mesh.GetTriangles(triangles, subMesh);
                for (int i = 0; i + 2 < triangles.Count; i += 3)
                {
                    Vector3 a = vertices[triangles[i]];
                    Vector3 cross = Vector3.Cross(vertices[triangles[i + 1]] - a, vertices[triangles[i + 2]] - a);
                    float area = cross.magnitude;
                    if (area <= 0f) continue;
                    if (float.IsNaN(area) || float.IsInfinity(area)) return false;
                    Vector3 triangleNormal = cross / area;
                    if (normal == Vector3.zero)
                    {
                        point = a;
                        normal = triangleNormal;
                    }
                    else if (!(Vector3.Dot(normal, triangleNormal) >= 0.9999f))
                    {
                        // Reject reversed winding, folded meshes and solid shells.
                        return false;
                    }
                }
            }

            if (normal == Vector3.zero) return false;
            foreach (Vector3 vertex in vertices)
                if (!(Mathf.Abs(Vector3.Dot(vertex - point, normal)) <= planarityTolerance)) return false;

            surface = new SingleSidedShadowSurface(point, normal);
            return true;
        }
    }
}
