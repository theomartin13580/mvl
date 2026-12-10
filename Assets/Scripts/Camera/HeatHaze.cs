using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace NSMB.Cameras {
    /// <summary>
    /// Heat shimmer above the lava (lava stages), like a desert mirage: strong right above the surface, fading out with
    /// the height, only over the lava areas (world space, given every frame by ImmersionFx). A full-screen distortion pass injected
    /// at runtime (no renderer asset change), on the last camera of each stack (so it also covers the other side of
    /// looping levels), before the post-processing. Shader: Resources/Shaders/HeatHaze.
    /// Turned on / off by ImmersionFx.
    /// </summary>
    public static class HeatHaze {

        public static float Strength = 0.003f;  // screen fraction (about 6 px at 1080p), right above the lava
        public static float Falloff = 2.5f;     // world units: the shimmer fades out over this height above the lava

        private static readonly Vector4[] lavas = new Vector4[8];
        private static int lavaCount;
        private static Vector4 view;
        private static float wrapWidth;

        /// <summary>The game camera (center, half size) and the level width on looping levels (0 otherwise).</summary>
        public static void SetView(Vector2 center, Vector2 halfSize, float wrap) {
            view = new Vector4(center.x, center.y, halfSize.x, halfSize.y);
            wrapWidth = wrap;
        }

        public static int LavaCount => lavaCount;

        public static void ClearLavas() {
            lavaCount = 0;
        }

        /// <summary>A lava area: from minX to maxX, surface at surfaceY (world units).</summary>
        public static void AddLava(float minX, float maxX, float surfaceY) {
            if (lavaCount < lavas.Length) {
                lavas[lavaCount++] = new Vector4(minX, maxX, surfaceY, 0);
            }
        }

        private static Material material;
        private static HeatHazePass pass;
        private static bool active;

        public static void SetActive(bool on) {
            if (on == active) {
                return;
            }
            // Named handler, removed first: "Reload Domain" is off, statics survive between Play sessions
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            if (on) {
                if (!EnsureMaterial()) {
                    return;
                }
                RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            }
            active = on;
        }

        private static bool EnsureMaterial() {
            if (material) {
                return true;
            }
            Shader shader = Resources.Load<Shader>("Shaders/HeatHaze");
            if (!shader || !shader.isSupported) {
                return false;
            }
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            pass = new HeatHazePass(material);
            return true;
        }

        private static void OnBeginCameraRendering(ScriptableRenderContext context, Camera cam) {
            if (cam.cameraType != CameraType.Game || !material || !cam.TryGetComponent(out UniversalAdditionalCameraData data)
                || data.scriptableRenderer == null || !IsStackHost(cam, data)) {
                return;
            }
            if (lavaCount == 0) {
                return; // no lava: nothing to do
            }
            material.SetFloat("_HeatStrength", Strength);
            material.SetFloat("_HeatFalloff", Mathf.Max(0.1f, Falloff));
            material.SetVector("_HeatView", view);
            material.SetVectorArray("_HeatLavas", lavas);
            material.SetFloat("_HeatLavaCount", lavaCount);
            material.SetFloat("_HeatWrap", wrapWidth);
            data.scriptableRenderer.EnqueuePass(pass);
        }

        /// <summary>The camera that renders last in its stack (the image is complete when it draws).</summary>
        private static bool IsStackHost(Camera cam, UniversalAdditionalCameraData data) {
            if (data.renderType == CameraRenderType.Base) {
                return GameVisualFx.StackHost(cam, data) == cam;
            }
            foreach (Camera other in Camera.allCameras) {
                if (other.TryGetComponent(out UniversalAdditionalCameraData otherData) && otherData.renderType == CameraRenderType.Base
                    && otherData.cameraStack != null && otherData.cameraStack.Contains(cam)) {
                    return GameVisualFx.StackHost(other, otherData) == cam;
                }
            }
            return false;
        }

        private class HeatHazePass : ScriptableRenderPass {
            private readonly Material material;

            public HeatHazePass(Material material) {
                this.material = material;
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
                requiresIntermediateTexture = true;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData) {
                var resources = frameData.Get<UniversalResourceData>();
                if (resources.isActiveTargetBackBuffer) {
                    return;
                }
                TextureHandle source = resources.activeColorTexture;
                TextureDesc desc = renderGraph.GetTextureDesc(source);
                desc.name = "_HeatHaze";
                desc.clearBuffer = false;
                TextureHandle destination = renderGraph.CreateTexture(desc);
                renderGraph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(source, destination, material, 0), "HeatHaze");
                resources.cameraColor = destination;
            }
        }
    }
}
