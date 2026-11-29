using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace DoHwa.Planet
{
    internal sealed class PlanetTravelBlur : ScriptableRenderPass, IDisposable
    {
        private readonly Camera camera;
        private RTHandle departure;
        private bool capture;
        internal float DepartureOpacity { private get; set; }
        internal void RequestCapture() => capture = true;

        private sealed class Composite
        {
            internal TextureHandle departure;
            internal Material material;
        }
        private readonly Material material;
        private readonly MaterialPropertyBlock parameters = new();
        private static readonly int Radius = Shader.PropertyToID("_TravelRadius");
        internal float Amount { get; set; }

        internal PlanetTravelBlur(Camera camera, Material material)
        {
            this.camera = camera;
            this.material = new Material(material);
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
            requiresIntermediateTexture = true;
            RenderPipelineManager.beginCameraRendering += Enqueue;
        }

        public void Dispose()
        {
            RenderPipelineManager.beginCameraRendering -= Enqueue;
            departure?.Release();
            UnityEngine.Object.Destroy(material);
        }

        private void Enqueue(ScriptableRenderContext context, Camera renderingCamera)
        {
            if (Amount > 0f && renderingCamera == camera)
                camera.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(this);
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var resources = frame.Get<UniversalResourceData>();
            if (resources.isActiveTargetBackBuffer) return;
            var source = resources.activeColorTexture;
            var desc = graph.GetTextureDesc(source);
            desc.clearBuffer = false;
            desc.name = "Planet travel color";
            var output = graph.CreateTexture(desc);
            desc.name = "Planet travel horizontal";
            desc.width = Mathf.Max(1, desc.width / 2);
            desc.height = Mathf.Max(1, desc.height / 2);
            desc.msaaSamples = MSAASamples.None;
            desc.filterMode = FilterMode.Bilinear;
            var horizontal = graph.CreateTexture(desc);
            parameters.SetFloat(Radius, Amount * .036f);
            graph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(source, horizontal, material, 0, parameters), passName: "Planet travel horizontal");
            graph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(horizontal, output, material, 1, parameters), passName: "Planet travel vertical");
            if (capture)
            {
                var snapshotDesc = frame.Get<UniversalCameraData>().cameraTargetDescriptor;
                snapshotDesc.width = Mathf.Max(1, snapshotDesc.width / 2);
                snapshotDesc.height = Mathf.Max(1, snapshotDesc.height / 2);
                snapshotDesc.depthStencilFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.None;
                snapshotDesc.msaaSamples = 1;
                snapshotDesc.bindMS = false;
                RenderingUtils.ReAllocateHandleIfNeeded(ref departure, snapshotDesc, FilterMode.Bilinear,
                    TextureWrapMode.Clamp, name: "Outgoing planet");
                graph.AddBlitPass(output, graph.ImportTexture(departure), Vector2.one, Vector2.zero, passName: "Save outgoing planet");
                capture = false;
            }
            else if (departure != null && DepartureOpacity > 0f)
            {
                var previous = graph.ImportTexture(departure);
                material.SetFloat("_DepartureOpacity", DepartureOpacity);
                using var builder = graph.AddRasterRenderPass<Composite>("Dissolve outgoing planet", out var pass);
                pass.departure = previous;
                pass.material = material;
                builder.UseTexture(previous, AccessFlags.Read);
                builder.SetRenderAttachment(output, 0, AccessFlags.ReadWrite);
                builder.SetRenderFunc(static (Composite data, RasterGraphContext context) =>
                    Blitter.BlitTexture(context.cmd, data.departure, new Vector4(1, 1, 0, 0), data.material, 2));
            }
            resources.cameraColor = output;
        }
    }
}