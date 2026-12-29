namespace PowerUtilities.SSPR
{
    using UnityEngine;

    /// <summary>
    /// Attach to any 3D reflection surface (Floor, Ceiling, Left/Right/Front/Back Wall, or Tilted Mirror)
    /// to automatically sync its live Transform position and normal into SSPRSettingSO.
    /// Works in both Edit Mode and Play Mode.
    /// </summary>
    [ExecuteAlways]
    public class SSPRPlaneBinder : MonoBehaviour
    {
        public enum NormalAxis
        {
            Up_Y = 0,       // Unity Plane primitive default
            Down_NegY = 1,  // Ceiling
            Forward_Z = 2,  // Wall facing +Z
            Back_NegZ = 3,  // Unity Quad primitive default (-Z faces camera)
            Right_X = 4,
            Left_NegX = 5,
        }

        public SSPRSettingSO settingSO;
        [Tooltip("-1 = Primary plane in SSPRSettingSO; >= 0 = index in settingSO.extraPlanes")]
        public int extraPlaneIndex = -1;
        public NormalAxis surfaceNormalAxis = NormalAxis.Up_Y;
        public bool doubleSided = false;

        Vector3 GetWorldNormal()
        {
            switch (surfaceNormalAxis)
            {
                case NormalAxis.Down_NegY: return -transform.up;
                case NormalAxis.Forward_Z: return transform.forward;
                case NormalAxis.Back_NegZ: return -transform.forward;
                case NormalAxis.Right_X:   return transform.right;
                case NormalAxis.Left_NegX: return -transform.right;
                case NormalAxis.Up_Y:
                default:                   return transform.up;
            }
        }

        void LateUpdate()
        {
            SyncPlane();
        }

        public void SyncPlane()
        {
            if (settingSO == null)
                return;

            Vector3 normal = GetWorldNormal().normalized;
            Quaternion rotFromUp = Quaternion.FromToRotation(Vector3.up, normal);

            if (extraPlaneIndex < 0)
            {
                settingSO.directionPreset = PlaneDirectionPreset.CustomQuaternion;
                settingSO.planeLocation = transform.position;
                settingSO.planeRotation = rotFromUp;
                settingSO.doubleSidedPlane = doubleSided;
            }
            else if (settingSO.extraPlanes != null && extraPlaneIndex < settingSO.extraPlanes.Count)
            {
                var ep = settingSO.extraPlanes[extraPlaneIndex];
                if (ep != null)
                {
                    ep.directionPreset = PlaneDirectionPreset.CustomQuaternion;
                    ep.planeLocation = transform.position;
                    ep.planeRotation = rotFromUp;
                    ep.doubleSidedPlane = doubleSided;
                }
            }
        }

        void OnDrawGizmosSelected()
        {
            Vector3 n = GetWorldNormal().normalized;
            Gizmos.color = Color.cyan;
            Gizmos.DrawRay(transform.position, n * 1.5f);
            Gizmos.DrawWireSphere(transform.position + n * 1.5f, 0.08f);
        }
    }
}
