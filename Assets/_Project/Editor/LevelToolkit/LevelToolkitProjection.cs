using System.Collections.Generic;
using ShadowPath.Shadow;
using ShadowPath.Stars;
using UnityEditor;
using UnityEngine;

namespace ShadowPath.Editor.Levels
{
    internal readonly struct LevelToolkitProjection
    {
        internal readonly Transform LightSource;
        internal readonly Transform Plane;
        internal readonly Vector3 Origin;
        internal readonly Vector3 Normal;
        internal readonly Vector3 Right;
        internal readonly Vector3 Up;
        internal readonly Vector3 LightPosition;
        internal readonly bool IsVirtual;

        internal LevelToolkitProjection(Transform light, Transform plane, Vector3? previewLightPosition = null)
        {
            LightSource = light;
            Plane = plane;
            Origin = plane != null ? plane.position : Vector3.zero;
            Normal = plane != null ? plane.forward : Vector3.forward;
            Right = plane != null ? plane.right : Vector3.right;
            Up = plane != null ? plane.up : Vector3.up;
            IsVirtual = previewLightPosition.HasValue;
            LightPosition = previewLightPosition ?? (light != null ? light.position : Vector3.zero);
        }

        internal bool IsValid => LightSource != null && Plane != null;

        internal LevelToolkitProjection WithLightPosition(Vector3? previewLightPosition) =>
            previewLightPosition.HasValue ? new LevelToolkitProjection(LightSource, Plane, previewLightPosition) : this;

        internal static LevelToolkitProjection ForSystem(ShadowSystem system, out Light detectionLight)
        {
            detectionLight = null;
            if (system == null) return default;
            var settings = new SerializedObject(system);
            var plane = LevelToolkitScene.Reference<Transform>(settings, "projectionPlane");
            var light = LevelToolkitScene.Reference<Transform>(settings, "lightSource");
            if (!LevelToolkitScene.AutoDetect(settings)) return new LevelToolkitProjection(light, plane);

            var source = LevelToolkitScene.Reference<Light>(settings, "sourceLight");
            if (source == null || (source.type != LightType.Point && source.type != LightType.Spot)) return default;
            detectionLight = source;
            return new LevelToolkitProjection(light != null ? light : source.transform, plane);
        }

        internal Vector2 ToPlane(Vector3 point)
        {
            ProjectionPlaneCoordinates.TryWorldToPlane2D(point, Origin, Right, Up, out Vector2 result);
            return result;
        }

        internal Vector3 ToWorld(Vector2 point) => Origin + Right * point.x + Up * point.y;

        internal bool TryProject(Vector3 source, out Vector3 point, bool requireBeyondSource = false)
        {
            if (!ShadowProjectionCalculator.TryProjectPoint(LightPosition, source, Origin, Normal, out point)
                || !Finite(point.x) || !Finite(point.y) || !Finite(point.z)) return false;

            if (!requireBeyondSource) return true;
            // Mirror the Hole Center matcher's light -> source -> wall ordering.
            Vector3 ray = source - LightPosition;
            float distance = ray.magnitude;
            float along = Vector3.Dot(point - LightPosition, ray.normalized);
            return Finite(distance) && Finite(along) && distance > ShadowProjectionCalculator.DefaultEpsilon
                && along - distance > ShadowProjectionCalculator.DefaultEpsilon;
        }

        internal Vector3 HoleCenter(StarCutoutPanel panel) =>
            panel.transform.Find("HoleCenter") is Transform center && center != null
                ? center.position : panel.transform.position;

        internal bool TryProjectHole(StarCutoutPanel panel, Vector2[] localPoints, Vector3[] points, out Vector3 center)
        {
            center = default;
            if (!IsValid || panel == null || !TryProject(HoleCenter(panel), out center, true)) return false;

            panel.GetHoleOutline(localPoints);
            for (int i = 0; i < StarCutoutPanel.HolePointCount; i++)
                if (!TryProject(panel.transform.TransformPoint(localPoints[i]), out points[i], true)) return false;
            return true;
        }

        internal bool IsParallel(StarCutoutPanel panel)
        {
            Matrix4x4 matrix = panel.transform.localToWorldMatrix;
            Vector3 normal = Vector3.Cross(matrix.MultiplyVector(Vector3.right), matrix.MultiplyVector(Vector3.up));
            return Mathf.Abs(Vector3.Dot(Normal, normal.normalized)) >= 0.99999f;
        }

        internal Vector2 Size(IReadOnlyList<Vector3> points)
        {
            Vector2 min = Vector2.positiveInfinity;
            Vector2 max = Vector2.negativeInfinity;
            for (int i = 0; i < points.Count; i++)
            {
                Vector2 point = ToPlane(points[i]);
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
            return max - min;
        }

        internal bool TryOuterRadius(Vector3[] aperture, Vector3 center, out float radius)
        {
            radius = Vector3.Distance(center, aperture[0]);
            if (!Finite(radius) || radius < 0.00001f) return false;
            for (int i = 2; i < StarCutoutPanel.HolePointCount; i += 2)
                if (Mathf.Abs(Vector3.Distance(center, aperture[i]) - radius) > radius * 0.0001f) return false;
            return true;
        }

        internal static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
