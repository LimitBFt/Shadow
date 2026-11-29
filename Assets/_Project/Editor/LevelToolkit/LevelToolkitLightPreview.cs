using System;
using System.Collections.Generic;
using ShadowPath.Lighting;
using UnityEditor;
using UnityEngine;

namespace ShadowPath.Editor.Levels
{
    internal sealed class LevelToolkitLightPreview
    {
        private static readonly Color DetectionColor = new Color(.34f, .64f, 1f, .85f);
        private static readonly Color LightColor = new Color(1f, .64f, .22f, .78f);
        private static readonly Color PlayerColor = new Color(1f, .89f, .34f, 1f);
        private static readonly Color LightMovementColor = new Color(.36f, 1f, .69f, .9f);

        private Light visibleLight;
        private Vector3 visibleLightPosition;
        private Vector3 visibleLightDirection;
        private float visibleAngle;
        private float visibleRange;
        private float detectionRange;
        private bool hasGameplayCircle;
        private bool hasPlayer;
        private bool hasLightConstraint;
        private bool hasLevelBounds;
        private Vector2 levelMinimum;
        private Vector2 levelMaximum;
        private Vector3 circleCenter;
        private Vector3 playerCenter;
        private float gameplayRadius;
        private float spotRadius;
        private float playerDistance;

        internal string Status { get; private set; }

        internal void Refresh(LevelToolkitProjection projection, Light detectionLight, Light assignedLight,
            List<LightGameplayArea> areas, Action<Transform> track)
        {
            Status = null;
            detectionRange = detectionLight != null ? detectionLight.range : 0f;
            visibleLight = assignedLight != null ? assignedLight : projection.LightSource.GetComponent<Light>();
            visibleAngle = visibleLight != null ? visibleLight.spotAngle : 0f;
            visibleLightPosition = projection.IsVirtual || visibleLight == null
                ? projection.LightPosition : visibleLight.transform.position;
            visibleLightDirection = visibleLight != null ? visibleLight.transform.forward : projection.Normal;
            visibleRange = visibleLight != null ? visibleLight.range : 0f;
            hasGameplayCircle = hasPlayer = hasLightConstraint = hasLevelBounds = false;
            if (visibleLight != null) track(visibleLight.transform);
            spotRadius = 0f;

            LightGameplayArea area = null;
            foreach (LightGameplayArea candidate in areas)
            {
                if (candidate == null || !candidate.gameObject.activeInHierarchy) continue;
                var candidateSettings = new SerializedObject(candidate);
                if (LevelToolkitScene.Reference<Transform>(candidateSettings, "projectionPlane") != projection.Plane
                    || LevelToolkitScene.Reference<Transform>(candidateSettings, "lightSource") != projection.LightSource)
                    continue;
                if (area != null)
                {
                    Status = "Multiple Light Gameplay Areas use this light and plane. The player constraint is ambiguous.";
                    return;
                }
                area = candidate;
            }
            if (area == null)
            {
                Status = "No Light Gameplay Area uses this light and plane.";
                return;
            }

            var settings = new SerializedObject(area);
            var mode = (LightGameplayArea.BoundaryMode)settings.FindProperty("boundaryMode").intValue;
            circleCenter = projection.ToWorld(projection.ToPlane(projection.LightPosition));
            var spot = LevelToolkitScene.Reference<Light>(settings, "spotLight");
            if (spot != null) track(spot.transform);
            if (mode == LightGameplayArea.BoundaryMode.Manual)
            {
                gameplayRadius = Mathf.Max(0f, settings.FindProperty("gameplayHalfWidth").floatValue);
                hasGameplayCircle = LevelToolkitProjection.Finite(gameplayRadius);
            }
            else if (TrySpotCircle(projection, settings, spot))
                hasGameplayCircle = LevelToolkitProjection.Finite(gameplayRadius);
            else
            {
                Status = projection.IsVirtual
                    ? "The virtual pose does not yield a valid configured Spot gameplay boundary. The distance is hypothetical."
                    : "Spot gameplay boundary is invalid at this pose. Runtime has no manual-radius fallback.";
                if (!projection.IsVirtual) return;
            }

            var player = LevelToolkitScene.Reference<Transform>(settings, "player");
            if ((!hasGameplayCircle && !projection.IsVirtual) || player == null) return;
            track(player);
            Rigidbody body = player.GetComponent<Rigidbody>();
            Vector3 sample = body != null ? body.position : player.position;
            playerCenter = projection.ToWorld(projection.ToPlane(sample));
            hasPlayer = true;
            playerDistance = Vector3.Distance(playerCenter, circleCenter);

            var lightController = projection.LightSource.GetComponent<LightSourceController>();
            if (lightController == null) return;
            var lightSettings = new SerializedObject(lightController);
            hasLightConstraint = LevelToolkitScene.Reference<LightGameplayArea>(lightSettings, "lightGameplayArea") == area;
            hasLevelBounds = lightSettings.FindProperty("useLevelLightBounds").boolValue;
            if (hasLevelBounds)
            {
                Vector2 first = lightSettings.FindProperty("minLevelLightPosition").vector2Value;
                Vector2 second = lightSettings.FindProperty("maxLevelLightPosition").vector2Value;
                levelMinimum = Vector2.Min(first, second);
                levelMaximum = Vector2.Max(first, second);
            }
        }

        private bool TrySpotCircle(LevelToolkitProjection projection, SerializedObject settings, Light spot)
        {
            if (spot == null || spot.type != LightType.Spot) return false;
            float signed = Vector3.Dot(projection.LightPosition - projection.Origin, projection.Normal);
            float inset = settings.FindProperty("gameplayBoundaryInset").floatValue;
            float angle = spot.spotAngle;
            float target = settings.FindProperty("targetLightRadius").floatValue;
            bool targetMode = settings.FindProperty("lightSizeMode").intValue == (int)LightGameplayArea.LightSizeMode.TargetRadius;
            bool limited = false;
            if (targetMode && !SpotLightBoundaryCalculator.TryCalculateSpotAngle(signed, target, out angle, out limited)) return false;
            if (!SpotLightBoundaryCalculator.TryCalculate(signed, angle, inset, out float footprint, out float radius)) return false;

            Vector3 direction = signed > 0f ? -projection.Normal : projection.Normal;
            // Awake can aim a separate visual spot. Do the same calculation locally, without changing the Light.
            Vector3 runtimeForward = spot.transform == projection.LightSource ? spot.transform.forward : direction;
            visibleLight = spot;
            visibleAngle = angle;
            visibleRange = spot.range;
            visibleLightPosition = projection.IsVirtual ? projection.LightPosition : spot.transform.position;
            visibleLightDirection = runtimeForward;
            bool sameOrigin = (visibleLightPosition - projection.LightPosition).sqrMagnitude <= .000001f;
            bool perpendicular = Vector3.Dot(runtimeForward, direction) >= .9999f;
            bool reachesRim = spot.range >= Mathf.Sqrt(signed * signed + footprint * footprint);
            if (!sameOrigin || !perpendicular || !reachesRim) return false;

            spotRadius = footprint;
            gameplayRadius = targetMode
                ? Mathf.Max(0f, (limited ? Mathf.Min(target, footprint) : target) - Mathf.Max(0f, inset))
                : radius;
            return true;
        }

        internal void Draw(LevelToolkitProjection projection)
        {
            if (detectionRange > 0f)
            {
                Handles.color = DetectionColor;
                DrawSphere(projection.LightPosition, detectionRange, projection);
                string detectionLabel = projection.IsVirtual ? "Virtual caster detection sphere" : "Caster detection sphere";
                Handles.Label(projection.LightPosition + projection.Up * detectionRange,
                    $"{detectionLabel} · {detectionRange:F2} m");
            }

            if (visibleLight != null && visibleRange > 0f)
            {
                Handles.color = LightColor;
                if (visibleLight.type == LightType.Point
                    && (detectionRange != visibleRange || visibleLightPosition != projection.LightPosition))
                    DrawSphere(visibleLightPosition, visibleRange, projection);
                if (visibleLight.type == LightType.Spot)
                    DrawSpot(projection);
                if (spotRadius > 0f)
                {
                    Handles.DrawWireDisc(circleCenter, projection.Normal, spotRadius, 2f);
                    Handles.Label(circleCenter + projection.Up * spotRadius, "Spot footprint");
                }
            }

            Handles.color = PlayerColor;
            if (hasGameplayCircle)
            {
                if (gameplayRadius > 0f)
                    Handles.DrawWireDisc(circleCenter, projection.Normal, gameplayRadius, 2f);
                string circleLabel = projection.IsVirtual ? "Virtual gameplay radius" : "Player gameplay radius";
                Handles.Label(circleCenter - projection.Up * gameplayRadius, $"{circleLabel} · {gameplayRadius:F2} m");
            }
            if (!hasPlayer) return;

            Handles.DrawDottedLine(circleCenter, playerCenter, 4f);
            string distance = hasGameplayCircle ? $"{playerDistance:F2} / {gameplayRadius:F2} m" : $"{playerDistance:F2} m";
            string distanceLabel = projection.IsVirtual ? "Scene player ↔ virtual light (preview)" : "Player ↔ light (plane)";
            Handles.Label((circleCenter + playerCenter) * .5f, $"{distanceLabel} · {distance}");
            if (!hasGameplayCircle || !hasLightConstraint || gameplayRadius <= 0f) return;

            Handles.color = LightMovementColor;
            Handles.DrawWireDisc(playerCenter, projection.Normal, gameplayRadius, 2f);
            Handles.Label(playerCenter + projection.Right * gameplayRadius, projection.IsVirtual
                ? "Distance envelope at virtual depth · preview" : "Mutual distance constraint · light centers");
            if (hasLevelBounds)
            {
                Vector3 a = projection.ToWorld(levelMinimum);
                Vector3 b = projection.ToWorld(new Vector2(levelMaximum.x, levelMinimum.y));
                Vector3 c = projection.ToWorld(levelMaximum);
                Vector3 d = projection.ToWorld(new Vector2(levelMinimum.x, levelMaximum.y));
                Handles.DrawDottedLine(a, b, 4f);
                Handles.DrawDottedLine(b, c, 4f);
                Handles.DrawDottedLine(c, d, 4f);
                Handles.DrawDottedLine(d, a, 4f);
                Handles.Label(c, "Additional Light level bounds");
            }
        }

        private void DrawSpot(LevelToolkitProjection projection)
        {
            float angle = visibleAngle * Mathf.Deg2Rad * .5f;
            float length = visibleRange * Mathf.Cos(angle);
            float radius = visibleRange * Mathf.Sin(angle);
            Vector3 end = visibleLightPosition + visibleLightDirection * length;
            Vector3 right = Vector3.Cross(visibleLightDirection, projection.Up).normalized;
            if (right.sqrMagnitude < .5f) right = Vector3.Cross(visibleLightDirection, projection.Right).normalized;
            Vector3 up = Vector3.Cross(visibleLightDirection, right);
            Handles.DrawWireDisc(end, visibleLightDirection, radius);
            Handles.DrawLine(visibleLightPosition, end + right * radius);
            Handles.DrawLine(visibleLightPosition, end - right * radius);
            Handles.DrawLine(visibleLightPosition, end + up * radius);
            Handles.DrawLine(visibleLightPosition, end - up * radius);
            Handles.Label(end, $"Spot Light range · {visibleRange:F2} m");
        }

        private static void DrawSphere(Vector3 center, float radius, LevelToolkitProjection projection)
        {
            Handles.DrawWireDisc(center, projection.Normal, radius);
            Handles.DrawWireDisc(center, projection.Right, radius);
            Handles.DrawWireDisc(center, projection.Up, radius);
        }
    }
}
