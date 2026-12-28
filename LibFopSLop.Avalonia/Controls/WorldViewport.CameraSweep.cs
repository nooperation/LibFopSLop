using System.Numerics;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Diagnostics: moves the camera evenly, set anew in every frame, for measurements of a moving camera
    /// (<c>cameraSweep</c>). A pose sent from outside comes at uneven times and makes the camera jump.
    /// </summary>
    public sealed partial class WorldViewport
    {
        private Vector3 _cameraSweepEye;
        private Vector3 _cameraSweepForward;
        private float _cameraSweepTurn;
        private float _cameraSweepSpeed;
        private float _cameraSweepSeconds;
        private float _cameraSweepElapsed;

        /// <summary>
        /// From the present camera: <paramref name="turn"/> in degrees a second to either side, there and back within
        /// <paramref name="period"/> seconds; <paramref name="speed"/> in metres a second along the view, likewise.
        /// </summary>
        public void StartCameraSweep(float turn, float speed, float period)
        {
            if (Camera?.CapturePose() is not { } pose)
            {
                return;
            }

            _cameraSweepEye = pose.Eye;
            _cameraSweepForward = pose.Focus - pose.Eye;
            _cameraSweepTurn = turn * MathF.PI / 180f;
            _cameraSweepSpeed = speed;
            _cameraSweepElapsed = 0f;
            _cameraSweepSeconds = turn == 0f && speed == 0f ? 0f : MathF.Max(0.5f, period);
            RequestNextFrameRendering();
        }

        private void AdvanceCameraSweep(float seconds)
        {
            if (_cameraSweepSeconds <= 0f || Camera is not { } camera)
            {
                return;
            }

            _cameraSweepElapsed += seconds;
            // There and back at an even speed
            var phase = _cameraSweepElapsed % (_cameraSweepSeconds * 2f);
            var time = phase <= _cameraSweepSeconds ? phase : (_cameraSweepSeconds * 2f) - phase;
            var forward = Vector3.Transform(_cameraSweepForward, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, _cameraSweepTurn * time));
            var eye = _cameraSweepEye + (Vector3.Normalize(_cameraSweepForward) * _cameraSweepSpeed * time);
            camera.SetPose(eye, eye + forward);
        }
    }
}
