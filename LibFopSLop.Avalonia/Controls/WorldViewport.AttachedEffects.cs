using Avalonia;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Advanced > Rendering "Attached Lights" and "Attached Particles" (RenderAttachedLights and
    /// RenderAttachedParticles, both on by default; llviewermenu.cpp:8521-8546). Off, the pipeline skips lights
    /// whose source prim is an attachment (pipeline.cpp:5620) and the particle simulation stops updating sources on
    /// attachments, letting their live particles expire (llviewerpartsim.cpp:756). Lights and emitters carry the
    /// flag from collection, so the toggles cost one branch per light candidate per frame and nothing per particle.
    /// </summary>
    public sealed partial class WorldViewport
    {
        public static readonly StyledProperty<bool> RenderAttachedLightsProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(RenderAttachedLights), true);

        public static readonly StyledProperty<bool> RenderAttachedParticlesProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(RenderAttachedParticles), true);

        private volatile bool _renderAttachedLights = true;
        private volatile bool _renderAttachedParticles = true;
        private volatile bool _particleEmitterResyncPending;
        private long _lastParticleSyncGeneration;

        static WorldViewport()
        {
            RenderAttachedLightsProperty.Changed.AddClassHandler<WorldViewport>((viewport, change) =>
            {
                viewport._renderAttachedLights = change.GetNewValue<bool>();
                viewport.RequestNextFrameRendering();
            });
            RenderAttachedParticlesProperty.Changed.AddClassHandler<WorldViewport>((viewport, change) =>
            {
                viewport._renderAttachedParticles = change.GetNewValue<bool>();
                viewport._particleEmitterResyncPending = true;
                viewport.RequestNextFrameRendering();
            });
        }

        public bool RenderAttachedLights
        {
            get => GetValue(RenderAttachedLightsProperty);
            set => SetValue(RenderAttachedLightsProperty, value);
        }

        public bool RenderAttachedParticles
        {
            get => GetValue(RenderAttachedParticlesProperty);
            set => SetValue(RenderAttachedParticlesProperty, value);
        }

        /// <summary>Diagnostics: the two toggles, attachment light candidates and live particle sources.</summary>
        internal object AttachedEffectsDiagnostics
        {
            get
            {
                var mesh = _activeMesh;
                var attachmentLights = 0;
                foreach (var light in mesh?.Lights ?? [])
                {
                    attachmentLights += light.IsAttachment ? 1 : 0;
                }

                foreach (var light in mesh?.SpotLights ?? [])
                {
                    attachmentLights += light.IsAttachment ? 1 : 0;
                }

                // The render thread rewrites the frame lists every frame; read them by index and tolerate a
                // concurrent shrink instead of enumerating (an enumerator would throw on modification).
                var selectedAttachmentLights = CountAttachmentLights(_framePointLights) + CountAttachmentLights(_frameSpotLights);

                return new
                {
                    attachedLights = _renderAttachedLights,
                    attachedParticles = _renderAttachedParticles,
                    attachmentLightCandidates = attachmentLights,
                    selectedAttachmentLights,
                    liveEmitters = _particles.EmitterCount,
                    liveParticles = _particles.ParticleCount,
                };
            }
        }

        private static int CountAttachmentLights(List<WorldPointLight> lights)
        {
            var count = 0;
            try
            {
                for (var index = 0; index < lights.Count; index++)
                {
                    count += lights[index].IsAttachment ? 1 : 0;
                }
            }
            catch (ArgumentOutOfRangeException)
            {
            }

            return count;
        }

        private static int CountAttachmentLights(List<WorldSpotLight> lights)
        {
            var count = 0;
            try
            {
                for (var index = 0; index < lights.Count; index++)
                {
                    count += lights[index].IsAttachment ? 1 : 0;
                }
            }
            catch (ArgumentOutOfRangeException)
            {
            }

            return count;
        }

        /// <summary>Render thread: applies a toggled RenderAttachedParticles without waiting for the next mesh.</summary>
        private void ApplyPendingParticleEmitterResync()
        {
            if (_particleEmitterResyncPending == false)
            {
                return;
            }

            _particleEmitterResyncPending = false;
            // The same generation keeps every surviving source's live state; dropped sources stop emitting.
            SyncParticleEmitters(_lastParticleSyncGeneration);
        }
    }
}
