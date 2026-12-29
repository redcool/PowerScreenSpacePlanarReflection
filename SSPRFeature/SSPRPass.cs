namespace PowerUtilities.SSPR
{
    using System.Collections.Generic;
    using PowerUtilities.RenderFeatures;
    using UnityEngine;
    using UnityEngine.Rendering;
    using UnityEngine.Rendering.Universal;

    public class SSPRPass : SRPPass
    {
        public SSPRSettingSO settings;

        int
            _TexSize = Shader.PropertyToID(nameof(_TexSize)),
            _Plane = Shader.PropertyToID(nameof(_Plane)),
            _Stretch = Shader.PropertyToID(nameof(_Stretch)),
            _StretchAxis = Shader.PropertyToID(nameof(_StretchAxis)),
            _FadingRange = Shader.PropertyToID(nameof(_FadingRange)),
            _BlurSize = Shader.PropertyToID(nameof(_BlurSize)),
            _StepCount = Shader.PropertyToID(nameof(_StepCount)),

            _CameraOpaqueTexture = Shader.PropertyToID(nameof(_CameraOpaqueTexture)),
            _CameraColorAttachmentA = Shader.PropertyToID(nameof(_CameraColorAttachmentA)),
            _CameraDepthTexture = Shader.PropertyToID(nameof(_CameraDepthTexture)),
            _ReflectionTexture = Shader.PropertyToID(nameof(_ReflectionTexture)),
            _ReflectionHeightBuffer = Shader.PropertyToID(nameof(_ReflectionHeightBuffer)),

            // hash mode
            _HashResult = Shader.PropertyToID(nameof(_HashResult)),
            // states
            _FixedHole = Shader.PropertyToID(nameof(_FixedHole)),
            _BlurReflectTex = Shader.PropertyToID(nameof(_BlurReflectTex)),
            _RunMode = Shader.PropertyToID(nameof(_RunMode)),
            _VP = Shader.PropertyToID(nameof(_VP)),
            _InvVP = Shader.PropertyToID(nameof(_InvVP)),
            _CameraTexture_TexelSize = Shader.PropertyToID(nameof(_CameraTexture_TexelSize))
            ;

        ComputeBuffer hashBuffer;
        int hashBufferCapacity;

        struct ActivePlaneJob
        {
            public int textureId;
            public Vector3 location;
            public Vector3 normal;
            public Vector2 fadingRange;
            public bool doubleSided;
        }

        readonly List<ActivePlaneJob> activePlanes = new List<ActivePlaneJob>(4);
        readonly List<int> allocatedReflectionRTIds = new List<int>(4);

        int GetWidth(int width) => Mathf.Max(1, (int)(width * settings.renderScale));
        int GetHeight(int height) => Mathf.Max(1, (int)(height * settings.renderScale));
        CommandBuffer cmd;

        bool CanRunHashPass()
        {
#if UNITY_EDITOR
            return true;
#else
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11
                || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12
                || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Metal
                || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Vulkan
                || SystemInfoTools.IsGLES3_1Plus())
                return true;

            return false;
#endif
        }

        /// <summary>
        /// use RWBuffer on Metal/Vulkan where RWTexture2D&lt;uint&gt; atomic is unsupported or unreliable
        /// </summary>
        bool IsUseRWBuffer()
        {
            return SystemInfo.graphicsDeviceType == GraphicsDeviceType.Metal
                || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Vulkan;
        }

        void CollectActivePlanes()
        {
            activePlanes.Clear();
            if (settings == null)
                return;

            string primaryName = string.IsNullOrEmpty(settings.reflectionTextureName)
                ? "_ReflectionTexture"
                : settings.reflectionTextureName;
            _ReflectionTexture = Shader.PropertyToID(primaryName);

            activePlanes.Add(new ActivePlaneJob
            {
                textureId = _ReflectionTexture,
                location = settings.planeLocation,
                normal = settings.GetPrimaryPlaneNormal(),
                fadingRange = settings.fadingRange,
                doubleSided = settings.doubleSidedPlane,
            });

            if (settings.extraPlanes != null)
            {
                for (int i = 0; i < settings.extraPlanes.Count; i++)
                {
                    var ep = settings.extraPlanes[i];
                    if (ep == null || !ep.enabled || string.IsNullOrEmpty(ep.reflectionTextureName))
                        continue;

                    activePlanes.Add(new ActivePlaneJob
                    {
                        textureId = Shader.PropertyToID(ep.reflectionTextureName),
                        location = ep.planeLocation,
                        normal = ep.ResolveNormal(),
                        fadingRange = ep.fadingRange,
                        doubleSided = ep.doubleSidedPlane,
                    });
                }
            }
        }

        /// <summary>
        /// Compute screen-space plane tangent axis (perpendicular to projected plane normal)
        /// and orientation-independent grazing angle factor for multi-direction SSPR stretch.
        /// </summary>
        static void ComputeStretchParams(Camera cam, Vector3 planeNormal, out float grazingFactor, out Vector2 stretchAxis)
        {
            var camT = cam.transform;
            // Looking straight at mirror -> |dot|=1 -> grazingFactor=0; looking along floor/wall -> grazingFactor->1
            grazingFactor = Mathf.Clamp01(1f - Mathf.Abs(Vector3.Dot(camT.forward, planeNormal)));

            // Project plane normal onto screen right/up basis, then take perpendicular tangent axis
            Vector2 nScreen = new Vector2(
                Vector3.Dot(planeNormal, camT.right),
                Vector3.Dot(planeNormal, camT.up));

            if (nScreen.sqrMagnitude > 1e-4f)
            {
                nScreen.Normalize();
                // Horizontal floor (nScreen=(0,1)) -> tangent=(-1,0) horizontal X
                // Vertical side wall (nScreen=(+-1,0)) -> tangent=(0,+-1) vertical Y
                stretchAxis = new Vector2(-nScreen.y, nScreen.x);
            }
            else
            {
                // Facing wall head-on: default horizontal stretch
                stretchAxis = Vector2.right;
            }
        }

        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
        {
            var cs = settings.ssprCS;
            if (!cs || !SystemInfo.supportsComputeShaders)
                return;

            if (cmd == null)
                cmd = new CommandBuffer { name = nameof(SSPRFeature) };

            ref var cameraData = ref renderingData.cameraData;
            var cam = cameraData.camera;
            var renderer = cameraData.renderer;
            var desc = cameraData.cameraTargetDescriptor;

            TryUpdateRunMode();

            // vp, invVP
            var vp = GL.GetGPUProjectionMatrix(cam.projectionMatrix, true) * cam.worldToCameraMatrix;
            var invVP = vp.inverse;
            cmd.SetComputeMatrixParam(cs, _VP, vp);
            cmd.SetComputeMatrixParam(cs, _InvVP, invVP);

            // size
            var width = GetWidth(desc.width);
            var height = GetHeight(desc.height);
            var texSize = new Vector4(width, height, 1f / width, 1f / height);

            cmd.SetComputeVectorParam(cs, _TexSize, texSize);
            int holeMode = settings.isFixedHoleInHashMode ? Mathf.Clamp(settings.holeFillRadius, 1, 2) : 0;
            cmd.SetComputeIntParam(cs, _FixedHole, holeMode);
            cmd.SetComputeIntParam(cs, _RunMode, (int)settings.runMode);
            cmd.SetComputeVectorParam(cs, _CameraTexture_TexelSize, new Vector4(desc.width, desc.height, 1f / desc.width, 1f / desc.height));

            var clearKernel = cs.FindKernel("CSClear");
            cs.GetKernelThreadGroupSizes(clearKernel, out var _x, out var _y, out var _z);
            var threads = new Vector2Int(
                Mathf.CeilToInt(width / (float)_x),
                Mathf.CeilToInt(height / (float)_y));

            Vector3 camPos = cam.transform.position;
            Vector2 edgeFade = new Vector2(
                Mathf.Max(0.001f, settings.edgeFade.x),
                Mathf.Max(0.001f, settings.edgeFade.y));

            for (int i = 0; i < activePlanes.Count; i++)
            {
                var job = activePlanes[i];
                Vector3 planeNormal = job.normal.sqrMagnitude > 1e-6f ? job.normal.normalized : Vector3.up;
                float camSignedDist = Vector3.Dot(camPos - job.location, planeNormal);

                if (camSignedDist < -0.0001f)
                {
                    if (job.doubleSided)
                    {
                        planeNormal = -planeNormal;
                    }
                    else
                    {
                        // Camera is on the non-reflective backside: clear reflection RT to transparent (fallback to IBL)
                        CSClearOnlyReflection(cs, cmd, threads, job.textureId);
                        cmd.SetGlobalTexture(job.textureId, job.textureId);
                        continue;
                    }
                }

                float grazingFactor;
                Vector2 stretchAxis;
                ComputeStretchParams(cam, planeNormal, out grazingFactor, out stretchAxis);

                cmd.SetComputeVectorParam(cs, _Plane, new Vector4(
                    planeNormal.x,
                    planeNormal.y,
                    planeNormal.z,
                    -Vector3.Dot(job.location, planeNormal)));

                cmd.SetComputeVectorParam(cs, _Stretch, new Vector4(
                    grazingFactor,
                    settings.stretchThreshold,
                    settings.stretchIntensity,
                    settings.isApplyStretch ? 1f : 0f));

                cmd.SetComputeVectorParam(cs, _StretchAxis, new Vector4(
                    stretchAxis.x,
                    stretchAxis.y,
                    edgeFade.x,
                    edgeFade.y));

                cmd.SetComputeVectorParam(cs, _FadingRange, job.fadingRange);

                switch (settings.runMode)
                {
                    case RunMode.CS_PASS_2:
                        CSClear(cs, cmd, threads, job.textureId);
                        CSMain(cs, cmd, threads, renderer, job.textureId);
                        break;

                    case RunMode.Hash:
                        HashPass(cs, cmd, renderer, threads, job.textureId);
                        break;
                }

                if (settings.isApplyBlur)
                {
                    ApplyBlur(cmd, job.textureId);
                }
                else
                {
                    cmd.SetGlobalTexture(job.textureId, job.textureId);
                }
            }

            cmd.Execute(ref context);
        }

        private void TryUpdateRunMode()
        {
            if (settings.runModeAuto)
            {
                settings.runMode = CanRunHashPass() ? RunMode.Hash : RunMode.CS_PASS_2;
            }
            else if (settings.runMode == RunMode.Hash && !CanRunHashPass())
            {
                settings.runMode = RunMode.CS_PASS_2;
            }
        }

        private void CSClearOnlyReflection(ComputeShader cs, CommandBuffer cmd, Vector2Int threads, int reflectionTexId)
        {
            if (settings.runMode == RunMode.Hash)
            {
                var csHashClear = cs.FindKernel("CSHashClear");
                SetBufferOrTexture(cs, cmd, csHashClear);
                cmd.SetComputeTextureParam(cs, csHashClear, _ReflectionTexture, reflectionTexId);
                WaitDispatchCS(cs, csHashClear, cmd, threads, false);
            }
            else
            {
                CSClear(cs, cmd, threads, reflectionTexId);
            }
        }

        private void CSMain(ComputeShader cs, CommandBuffer cmd, Vector2Int threads, ScriptableRenderer renderer, int reflectionTexId)
        {
            var csMain = cs.FindKernel("CSMain");
            cmd.SetComputeTextureParam(cs, csMain, _ReflectionTexture, reflectionTexId);
            cmd.SetComputeTextureParam(cs, csMain, _ReflectionHeightBuffer, _ReflectionHeightBuffer);

            cmd.SetComputeTextureParam(cs, csMain, _CameraDepthTexture, renderer.CameraDepthTargetHandle());
            cmd.SetComputeTextureParam(cs, csMain, _CameraOpaqueTexture, renderer.CameraColorTargetHandle());
            // main 1
            WaitDispatchCS(cs, csMain, cmd, threads);
            // main 2, reduce flickers
            WaitDispatchCS(cs, csMain, cmd, threads);
        }

        void CSClear(ComputeShader cs, CommandBuffer cmd, Vector2Int threads, int reflectionTexId)
        {
            var csClear = cs.FindKernel("CSClear");
            cmd.SetComputeTextureParam(cs, csClear, _ReflectionTexture, reflectionTexId);
            cmd.SetComputeTextureParam(cs, csClear, _ReflectionHeightBuffer, _ReflectionHeightBuffer);
            WaitDispatchCS(cs, csClear, cmd, threads);
        }

        void HashPass(ComputeShader cs, CommandBuffer cmd, ScriptableRenderer renderer, Vector2Int threads, int reflectionTexId)
        {
            var csHashClear = cs.FindKernel("CSHashClear");
            SetBufferOrTexture(cs, cmd, csHashClear);
            cmd.SetComputeTextureParam(cs, csHashClear, _ReflectionTexture, reflectionTexId);
            WaitDispatchCS(cs, csHashClear, cmd, threads, true);

            // hash
            var csHash = cs.FindKernel("CSHash");
            cmd.SetComputeTextureParam(cs, csHash, _CameraDepthTexture, renderer.CameraDepthTargetHandle());
            SetBufferOrTexture(cs, cmd, csHash);
            cmd.SetComputeTextureParam(cs, csHash, _ReflectionTexture, reflectionTexId);
            WaitDispatchCS(cs, csHash, cmd, threads, true);

            // resolve
            var csResolve = cs.FindKernel("CSResolve");
            SetBufferOrTexture(cs, cmd, csResolve);
            cmd.SetComputeTextureParam(cs, csResolve, _ReflectionTexture, reflectionTexId);
            cmd.SetComputeTextureParam(cs, csResolve, _CameraDepthTexture, renderer.CameraDepthTargetHandle());
            cmd.SetComputeTextureParam(cs, csResolve, _CameraOpaqueTexture, renderer.CameraColorTargetHandle());
            WaitDispatchCS(cs, csResolve, cmd, threads, true);
        }

        private void SetBufferOrTexture(ComputeShader cs, CommandBuffer cmd, int kernelId)
        {
            if (IsUseRWBuffer())
                cmd.SetComputeBufferParam(cs, kernelId, _HashResult, hashBuffer);
            else
                cmd.SetComputeTextureParam(cs, kernelId, _HashResult, _HashResult);
        }

        private void ApplyBlur(CommandBuffer cmd, int reflectionTexId)
        {
            const string
                _SSPR_BLUR_SINGLE_PASS = "_SSPR_BLUR_SINGLE_PASS",
                _SSPR_OFFSET_HALF_PIXEL = "_SSPR_OFFSET_HALF_PIXEL";

            if (!settings.blurMat)
            {
                cmd.SetGlobalTexture(reflectionTexId, reflectionTexId);
                return;
            }

            settings.blurMat.shaderKeywords = null;
            settings.blurMat.SetFloat(_BlurSize, settings.blurSize);
            settings.blurMat.SetInt(_StepCount, settings.stepCount);

            var isSinglePassBlur = settings.blurPassMode != BlurPassMode.TwoPasses;
            if (isSinglePassBlur)
            {
                var blurKeyword = settings.blurPassMode == BlurPassMode.OffsetHalfPixel
                    ? _SSPR_OFFSET_HALF_PIXEL
                    : _SSPR_BLUR_SINGLE_PASS;
                settings.blurMat.EnableKeyword(blurKeyword);

                cmd.Blit(reflectionTexId, _BlurReflectTex, settings.blurMat, 0);
                // Copy back to reflectionTexId so multiple planes don't overwrite each other's shared _BlurReflectTex
                cmd.Blit(_BlurReflectTex, reflectionTexId);
            }
            else
            {
                cmd.Blit(reflectionTexId, _BlurReflectTex, settings.blurMat, 0);
                cmd.Blit(_BlurReflectTex, reflectionTexId, settings.blurMat, 1);
            }

            cmd.SetGlobalTexture(reflectionTexId, reflectionTexId);
        }

        private static void WaitDispatchCS(ComputeShader cs, int csId, CommandBuffer cmd, Vector2Int threads, bool needFence = false)
        {
            cmd.DispatchCompute(cs, csId, threads.x, threads.y, 1);

            if (needFence)
            {
                var fence = cmd.CreateGraphicsFence(GraphicsFenceType.AsyncQueueSynchronisation, SynchronisationStageFlags.ComputeProcessing);
                cmd.WaitOnAsyncGraphicsFence(fence);
            }
        }

        public override void Configure(CommandBuffer cmd, RenderTextureDescriptor desc)
        {
            CollectActivePlanes();
            allocatedReflectionRTIds.Clear();

            desc.sRGB = false; // great importance
            desc.width = GetWidth(desc.width);
            desc.height = GetHeight(desc.height);
            desc.msaaSamples = 1;
            desc.enableRandomWrite = true;
            desc.colorFormat = RenderTextureFormat.Default;
            desc.depthBufferBits = 0;

            for (int i = 0; i < activePlanes.Count; i++)
            {
                int rtId = activePlanes[i].textureId;
                if (!allocatedReflectionRTIds.Contains(rtId))
                {
                    cmd.GetTemporaryRT(rtId, desc, FilterMode.Bilinear);
                    allocatedReflectionRTIds.Add(rtId);
                }
            }

            desc.colorFormat = RenderTextureFormat.RInt;

            if (IsUseRWBuffer())
            {
                int needed = desc.width * desc.height;
                if (hashBuffer == null || !hashBuffer.IsValid() || hashBufferCapacity != needed)
                {
                    hashBuffer?.Release();
                    hashBuffer = new ComputeBuffer(needed, 4);
                    hashBufferCapacity = needed;
                }
            }
            else
            {
                cmd.GetTemporaryRT(_HashResult, desc);
            }

            // csMain use
            if (settings.runMode == RunMode.CS_PASS_2)
            {
                desc.colorFormat = RenderTextureFormat.RFloat;
                cmd.GetTemporaryRT(_ReflectionHeightBuffer, desc);
            }

            if (settings.isApplyBlur)
            {
                var width = Mathf.Max(1, (int)(desc.width * settings.blurRenderScale));
                var height = Mathf.Max(1, (int)(desc.height * settings.blurRenderScale));
                cmd.GetTemporaryRT(_BlurReflectTex, width, height, 0, FilterMode.Bilinear);
            }
        }

        public override void FrameCleanup(CommandBuffer cmd)
        {
            if (cmd == null) return;

            for (int i = 0; i < allocatedReflectionRTIds.Count; i++)
            {
                cmd.ReleaseTemporaryRT(allocatedReflectionRTIds[i]);
            }
            allocatedReflectionRTIds.Clear();

            cmd.ReleaseTemporaryRT(_ReflectionHeightBuffer);
            cmd.ReleaseTemporaryRT(_HashResult);

            if (settings != null && settings.isApplyBlur)
            {
                cmd.ReleaseTemporaryRT(_BlurReflectTex);
            }
        }

        public void Dispose()
        {
            if (hashBuffer != null)
            {
                hashBuffer.Release();
                hashBuffer = null;
                hashBufferCapacity = 0;
            }
            if (cmd != null)
            {
                cmd.Release();
                cmd = null;
            }
        }
    }
}
