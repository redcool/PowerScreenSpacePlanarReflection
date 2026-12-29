namespace PowerUtilities.SSPR
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;
    using UnityEngine.Rendering.Universal;

    public enum PlaneDirectionPreset
    {
        CustomQuaternion = 0, // Backward compatible with legacy planeRotation
        Floor_Up = 1,         // +Y (0, 1, 0)
        Ceiling_Down = 2,     // -Y (0, -1, 0)
        Wall_Right = 3,       // +X (1, 0, 0)
        Wall_Left = 4,        // -X (-1, 0, 0)
        Wall_Forward = 5,     // +Z (0, 0, 1)
        Wall_Back = 6,        // -Z (0, 0, -1)
        CustomEuler = 7,      // Human-friendly Euler rotation applied to Vector3.up
    }

    [Serializable]
    public class SSPRPlaneConfig
    {
        public bool enabled = true;
        [Tooltip("Global shader texture name for this reflection plane (e.g. _ReflectionTexture_Wall)")]
        public string reflectionTextureName = "_ReflectionTexture_Extra";
        public PlaneDirectionPreset directionPreset = PlaneDirectionPreset.Wall_Forward;
        public Vector3 planeLocation = Vector3.zero;
        public Vector3 planeEulerAngles = Vector3.zero;
        public Quaternion planeRotation = Quaternion.identity;
        public Vector2 fadingRange = new Vector2(5f, 15f);
        [Tooltip("Auto-flip plane normal when camera moves to the back side of the plane")]
        public bool doubleSidedPlane = false;

        public Vector3 ResolveNormal()
        {
            return SSPRSettingSO.ResolvePlaneNormal(directionPreset, planeRotation, planeEulerAngles);
        }
    }

    [Serializable]
    public class SSPRSettingSO : ScriptableObject
    {
        [LoadAsset("SSPR.compute")]
        public ComputeShader ssprCS;

        [Header("Primary Reflection Plane")]
        [Tooltip("texture name for shader")]
        public string reflectionTextureName = "_ReflectionTexture";

        [Tooltip("Choose floor/ceiling/wall preset or CustomQuaternion / CustomEuler")]
        public PlaneDirectionPreset directionPreset = PlaneDirectionPreset.CustomQuaternion;

        public Vector3 planeLocation = new Vector3(0, 0.01f, 0);
        public Quaternion planeRotation = Quaternion.identity;
        [Tooltip("Used when directionPreset == CustomEuler (rotates Vector3.up)")]
        public Vector3 planeEulerAngles = Vector3.zero;
        [Tooltip("If enabled, reflection works from both front and back sides of the plane")]
        public bool doubleSidedPlane = false;
        public Vector2 fadingRange = new Vector2(5, 10);

        [Header("Extra Reflection Planes (Multi-Direction Walls / Ceiling)")]
        [Tooltip("Optional additional planes rendered to their own global reflection textures")]
        public List<SSPRPlaneConfig> extraPlanes = new List<SSPRPlaneConfig>();

        [Header("Stretch & Edge Fade Options")]
        [Tooltip("Multi-direction screen-tangent edge stretch")]
        public bool isApplyStretch;
        [Tooltip("stretch start from center, [0,1], 0.5: fixed range [-0.5,0.5]")]
        [Range(0, 1)]
        public float stretchThreshold = 0.75f;
        [Tooltip("stretch scale")]
        public float stretchIntensity = 0.25f;
        [Tooltip("Smooth screen-border fade range (UV space X, Y) before falling back to IBL")]
        public Vector2 edgeFade = new Vector2(0.08f, 0.08f);

        [Header("Key Options")]
        public RunMode runMode;
        public bool runModeAuto = true;
        [Tooltip("Adaptive hole fill in Hash mode")]
        public bool isFixedHoleInHashMode = true;
        [Tooltip("1: 1-ring 8-neighbor fill, 2: 1-ring + 2-ring grazing crack fill")]
        [Range(1, 2)]
        public int holeFillRadius = 2;

        [Tooltip("control hash texture or buffer's resolution")]
        [Range(0.1f, 1)] public float renderScale = 0.8f;

        [Header("Blur")]
        public bool isApplyBlur;
        public BlurPassMode blurPassMode;
        [Range(0.1f, 1)] public float blurRenderScale = 0.5f;

        [LoadAsset("Hidden_SSPR_Blur.mat")]
        public Material blurMat;
        [Min(1)] public float blurSize = 1;
        [Range(2, 10)] public int stepCount = 10;

        [Header("Render")]
        [Tooltip("urp render pass event")]
        public RenderPassEvent renderEvent = RenderPassEvent.AfterRenderingSkybox;
        public int renderEventOffset = 0;

#if UNITY_EDITOR
        [StringListSearchable(type = typeof(TagManager), staticMemberName = nameof(TagManager.GetTags))]
#endif
        [Tooltip("Which camera run this")]
        public string gameCameraTag = "MainCamera";

        public Vector3 GetPrimaryPlaneNormal()
        {
            return ResolvePlaneNormal(directionPreset, planeRotation, planeEulerAngles);
        }

        public static Vector3 ResolvePlaneNormal(
            PlaneDirectionPreset preset,
            Quaternion customRotation,
            Vector3 customEuler)
        {
            switch (preset)
            {
                case PlaneDirectionPreset.Floor_Up:     return Vector3.up;
                case PlaneDirectionPreset.Ceiling_Down: return Vector3.down;
                case PlaneDirectionPreset.Wall_Right:   return Vector3.right;
                case PlaneDirectionPreset.Wall_Left:    return Vector3.left;
                case PlaneDirectionPreset.Wall_Forward: return Vector3.forward;
                case PlaneDirectionPreset.Wall_Back:    return Vector3.back;
                case PlaneDirectionPreset.CustomEuler:
                    return (Quaternion.Euler(customEuler) * Vector3.up).normalized;
                case PlaneDirectionPreset.CustomQuaternion:
                default:
                    var q = (customRotation.x == 0f && customRotation.y == 0f && customRotation.z == 0f && customRotation.w == 0f)
                        ? Quaternion.identity
                        : customRotation;
                    return (q * Vector3.up).normalized;
            }
        }
    }
}
