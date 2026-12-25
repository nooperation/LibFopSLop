using System.Diagnostics;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        // The viewer streams an ObjectGrabUpdate per hover (60+ Hz); throttling keeps a high-polling
        // mouse from flooding the unreliable send queue while staying responsive.
        private const double ObjectGrabPushIntervalSeconds = 0.015;

        // SPIN_RADIANS_PER_PIXEL_X/Y in LLToolGrabBase::handleHoverActive (lltoolgrab.cpp:543-544).
        private const float SpinRadiansPerPixel = 0.01f;

        private ObjectGrabSession? _objectGrabSession;
        private bool _objectGrabSpinning;
        private long _lastObjectGrabPushTimestamp;

        /// <summary>True while a viewport click owns a streaming grab or spin.</summary>
        public bool IsObjectGrabActive => _objectGrabSession is not null;

        /// <summary>
        /// Starts the viewer grab for a clicked object: ObjectGrab plus, for Ctrl+Shift, the spin tool.
        /// Movement arrives through <see cref="MoveObjectGrab"/> / <see cref="SpinObjectGrab"/>; the
        /// release through <see cref="EndObjectGrabAsync"/> is also the touch a scripted object receives.
        /// </summary>
        public async Task BeginObjectGrabAsync(Guid objectId, TouchSurfaceInfo? surface, bool spin)
        {
            var client = _session.Client;
            if (client is null || objectId == Guid.Empty)
            {
                return;
            }

            try
            {
                // Close a stale session (an earlier click whose release never arrived) before starting anew.
                await EndObjectGrabAsync().ConfigureAwait(true);
                var session = await client.Objects.BeginGrabAsync(objectId, surface, _sessionLifetime.Token).ConfigureAwait(true);
                _objectGrabSession = session;
                _objectGrabSpinning = false;
                _lastObjectGrabPushTimestamp = 0;
                if (spin)
                {
                    await client.Objects.StartSpinAsync(objectId, _sessionLifetime.Token).ConfigureAwait(true);
                    _objectGrabSpinning = true;
                }
                else
                {
                    RememberTouch(objectId, surface);
                }
            }
            catch (Exception exception) when (exception is ObjectException or InvalidOperationException or OperationCanceledException)
            {
                _objectGrabSession = null;
                _objectGrabSpinning = false;
            }
        }

        /// <summary>Streams one pointer position while a grab is active; a spin session ignores it.</summary>
        public void MoveObjectGrab(Vector3 grabPosition)
        {
            var session = _objectGrabSession;
            var client = _session.Client;
            if (session is null || client is null || _objectGrabSpinning || IsObjectGrabPushDue() == false)
            {
                return;
            }

            _lastObjectGrabPushTimestamp = Stopwatch.GetTimestamp();
            _ = PushObjectGrabAsync(client, session, grabPosition);
        }

        /// <summary>Streams one spin pointer delta while a spin grab is active.</summary>
        public void SpinObjectGrab(float deltaX, float deltaY, Vector3 pitchAxis)
        {
            var session = _objectGrabSession;
            var client = _session.Client;
            if (session is null || client is null || _objectGrabSpinning == false || IsObjectGrabPushDue() == false)
            {
                return;
            }

            _lastObjectGrabPushTimestamp = Stopwatch.GetTimestamp();
            _ = PushObjectSpinAsync(client, session, deltaX, deltaY, pitchAxis);
        }

        /// <summary>Ends the active grab: stops a spin, then sends ObjectDeGrab (the touch edge).</summary>
        public async Task EndObjectGrabAsync()
        {
            var session = _objectGrabSession;
            var spinning = _objectGrabSpinning;
            _objectGrabSession = null;
            _objectGrabSpinning = false;
            _lastObjectGrabPushTimestamp = 0;
            if (session is null || _session.Client is not { } client)
            {
                return;
            }

            if (spinning)
            {
                try
                {
                    await client.Objects.StopSpinAsync(session.ObjectId, _sessionLifetime.Token).ConfigureAwait(true);
                }
                catch (Exception exception) when (exception is ObjectException or InvalidOperationException or OperationCanceledException)
                {
                }
            }

            try
            {
                await client.Objects.EndGrabAsync(session, _sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is ObjectException or InvalidOperationException or OperationCanceledException)
            {
            }
        }

        private async Task PushObjectGrabAsync(SecondLifeClient client, ObjectGrabSession session, Vector3 grabPosition)
        {
            try
            {
                await client.Objects.UpdateGrabAsync(session, grabPosition, _sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is ObjectException or InvalidOperationException or OperationCanceledException)
            {
            }
        }

        private async Task PushObjectSpinAsync(SecondLifeClient client, ObjectGrabSession session, float deltaX, float deltaY, Vector3 pitchAxis)
        {
            try
            {
                await client.Objects.SpinByAsync(
                    session.ObjectId,
                    deltaX * SpinRadiansPerPixel,
                    deltaY * SpinRadiansPerPixel,
                    pitchAxis,
                    _sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is ObjectException or InvalidOperationException or OperationCanceledException)
            {
            }
        }

        private bool IsObjectGrabPushDue()
        {
            var now = Stopwatch.GetTimestamp();
            return _lastObjectGrabPushTimestamp == 0
                || Stopwatch.GetElapsedTime(_lastObjectGrabPushTimestamp, now).TotalSeconds >= ObjectGrabPushIntervalSeconds;
        }
    }
}
