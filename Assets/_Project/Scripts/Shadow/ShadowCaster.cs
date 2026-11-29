using UnityEngine;

namespace ShadowPath.Shadow
{
    [RequireComponent(typeof(MeshFilter))]
    public class ShadowCaster : MonoBehaviour
    {
        public enum CastMode { Standard = 0, SingleSidedSurface = 1 }

        [SerializeField, Tooltip("Single Sided Surface uses the front defined by a planar Mesh's triangle winding.")]
        private CastMode castMode = CastMode.Standard;

        private MeshFilter meshFilter;
        private Mesh cachedSurfaceMesh;
        private SingleSidedShadowSurface surface;
        private bool hasSurfaceCache;
        private bool hasSingleSidedGeometry;

        public CastMode Mode => castMode;

        public MeshFilter MeshFilter
        {
            get
            {
                CacheComponents();
                return meshFilter;
            }
        }

        public bool IsValid
        {
            get
            {
                CacheComponents();
                return meshFilter != null
                    && meshFilter.sharedMesh != null
                    && meshFilter.sharedMesh.isReadable;
            }
        }

        public bool TryGetSurfaceNormal(out Vector3 localNormal)
        {
            bool valid = TryGetSurface();
            localNormal = valid ? surface.LocalNormal : Vector3.zero;
            return valid;
        }

        public bool AllowsProjection(Vector3 lightPosition, out bool singleSided)
        {
            singleSided = castMode == CastMode.SingleSidedSurface && TryGetSurface();
            return !singleSided || surface.IsFrontOf(MeshFilter.transform, lightPosition);
        }

        public float ProjectionHullEpsilon(float configuredEpsilon) =>
            castMode == CastMode.SingleSidedSurface && TryGetSurface()
                ? Mathf.Min(configuredEpsilon, SingleSidedShadowSurface.HullEpsilon) : configuredEpsilon;

        public void InvalidateSurfaceGeometry() => hasSurfaceCache = false;

        private void OnValidate() => InvalidateSurfaceGeometry();

        private bool TryGetSurface()
        {
            MeshFilter filter = MeshFilter;
            Mesh mesh = filter != null ? filter.sharedMesh : null;
            if (!hasSurfaceCache || cachedSurfaceMesh != mesh)
            {
                cachedSurfaceMesh = mesh;
                hasSingleSidedGeometry = SingleSidedShadowSurface.TryRead(mesh, out surface);
                hasSurfaceCache = true;
            }
            return hasSingleSidedGeometry;
        }

        private void Awake()
        {
            CacheComponents();
        }

        private void CacheComponents()
        {
            if (meshFilter == null)
            {
                meshFilter = GetComponent<MeshFilter>();
            }
        }
    }
}
