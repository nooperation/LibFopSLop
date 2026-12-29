using Avalonia.Input;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Input
{
    /// <summary>
    /// The keyboard controls available while the World tab is selected, following the official
    /// third-person bindings in app_settings/key_bindings.xml: WASD/the arrows move and turn,
    /// Shift+left/right strafes, E or PageUp jumps, C or PageDown descends, F or Home toggles flight,
    /// and Space is stop_moving.
    /// </summary>
    public static class WorldKeyboardBindings
    {
        public const Key JumpKey = Key.E;
        public const Key DownKey = Key.C;
        public const Key FlyKey = Key.F;
        public const Key StopKey = Key.Space;

        /// <summary>
        /// A key that writes something, alone or with Shift. Space stays "stop moving": the official starts a line
        /// with it too, but no line begins with a space.
        /// </summary>
        public static bool StartsChatLine(Key key, KeyModifiers modifiers)
        {
            return (modifiers & ~KeyModifiers.Shift) == 0
                && key is (>= Key.A and <= Key.Z) or (>= Key.D0 and <= Key.D9) or (>= Key.OemSemicolon and <= Key.OemTilde) or (>= Key.OemOpenBrackets and <= Key.OemQuotes) or Key.OemBackslash;
        }

        /// <summary>
        /// Maps movement keys to the avatar's held controls; other keys return null. Mouselook uses the
        /// official first-person bindings, where A/D and Left/Right strafe instead of turning.
        /// </summary>
        public static MovementControls? MovementForKey(Key key, bool shift, bool mouselook = false)
        {
            if (mouselook)
            {
                return key switch
                {
                    Key.W or Key.Up => MovementControls.Forward,
                    Key.S or Key.Down => MovementControls.Backward,
                    Key.A or Key.Left => MovementControls.StrafeLeft,
                    Key.D or Key.Right => MovementControls.StrafeRight,
                    _ => null,
                };
            }

            return key switch
            {
                Key.W or Key.Up => MovementControls.Forward,
                Key.S or Key.Down => MovementControls.Backward,
                Key.A or Key.Left => shift ? MovementControls.StrafeLeft : MovementControls.TurnLeft,
                Key.D or Key.Right => shift ? MovementControls.StrafeRight : MovementControls.TurnRight,
                _ => null,
            };
        }

        public static bool IsJumpKey(Key key)
        {
            return key is Key.E or Key.PageUp;
        }

        public static bool IsDownKey(Key key)
        {
            return key is Key.C or Key.PageDown;
        }

        public static bool IsFlyKey(Key key)
        {
            return key is Key.F or Key.Home;
        }

        public static bool IsStopKey(Key key)
        {
            return key == StopKey;
        }

        /// <summary>
        /// Maps the official third-person camera keys: Alt+arrows/WASD orbit (spin_around_cw/ccw),
        /// dolly (move_forward/backward) and pitch (spin_over/under); Ctrl+Alt+W/S or Up/Down pitch;
        /// Ctrl+Alt+Shift+WASD/arrows pan (key_bindings.xml third_person). Like the official input
        /// map, a binding matches when its modifiers are a subset of the pressed ones, so extra
        /// Ctrl/Shift modifiers fall through to the less specific Alt binding instead of dropping
        /// the key (llviewerinput.cpp:1878-1901).
        /// </summary>
        public static WorldCameraInput CameraForKey(Key key, KeyModifiers modifiers)
        {
            if ((modifiers & KeyModifiers.Alt) == 0)
            {
                return WorldCameraInput.None;
            }

            var ctrl = (modifiers & KeyModifiers.Control) != 0;
            var shift = (modifiers & KeyModifiers.Shift) != 0;
            if (ctrl && shift)
            {
                var pan = key switch
                {
                    Key.A or Key.Left => WorldCameraInput.PanLeft,
                    Key.D or Key.Right => WorldCameraInput.PanRight,
                    Key.W or Key.Up => WorldCameraInput.PanUp,
                    Key.S or Key.Down => WorldCameraInput.PanDown,
                    _ => WorldCameraInput.None,
                };
                if (pan != WorldCameraInput.None)
                {
                    return pan;
                }
            }

            if (ctrl)
            {
                var orbit = key switch
                {
                    Key.W or Key.Up => WorldCameraInput.OrbitUp,
                    Key.S or Key.Down => WorldCameraInput.OrbitDown,
                    _ => WorldCameraInput.None,
                };
                if (orbit != WorldCameraInput.None)
                {
                    return orbit;
                }
            }

            return key switch
            {
                Key.A or Key.Left => WorldCameraInput.OrbitLeft,
                Key.D or Key.Right => WorldCameraInput.OrbitRight,
                Key.W or Key.Up => WorldCameraInput.ZoomIn,
                Key.S or Key.Down => WorldCameraInput.ZoomOut,
                Key.E or Key.PageUp => WorldCameraInput.OrbitUp,
                Key.C or Key.PageDown => WorldCameraInput.OrbitDown,
                _ => WorldCameraInput.None,
            };
        }

        /// <summary>
        /// Shift+Q/E roll the camera (key_bindings.xml third_person roll_left/roll_right); extra
        /// Ctrl/Alt modifiers do not cancel the binding (subset matching), but Ctrl+Shift+Q/E is
        /// roll_reset and is checked before this by <see cref="IsRollResetKey"/>.
        /// </summary>
        public static WorldCameraInput RollForKey(Key key, KeyModifiers modifiers)
        {
            if ((modifiers & KeyModifiers.Shift) == 0)
            {
                return WorldCameraInput.None;
            }

            return key switch
            {
                Key.Q => WorldCameraInput.RollLeft,
                Key.E => WorldCameraInput.RollRight,
                _ => WorldCameraInput.None,
            };
        }

        /// <summary>
        /// Ctrl+Shift+Q/E reset the camera roll (key_bindings.xml roll_reset), a one-shot action. Extra
        /// Alt is ignored: Ctrl+Shift is the most specific matching mask for these keys.
        /// </summary>
        public static bool IsRollResetKey(Key key, KeyModifiers modifiers)
        {
            return key is Key.Q or Key.E
                && (modifiers & (KeyModifiers.Control | KeyModifiers.Shift)) == (KeyModifiers.Control | KeyModifiers.Shift);
        }

        /// <summary>
        /// Shift+C toggles the crouch (key_bindings.xml toggle_down, second_person/first_person).
        /// Extra modifiers are allowed, matching the official subset match (Ctrl+Shift+C still
        /// toggles crouch because no more specific binding claims it).
        /// </summary>
        public static bool IsCrouchToggleKey(Key key, KeyModifiers modifiers)
        {
            return key == Key.C && (modifiers & KeyModifiers.Shift) != 0;
        }

        /// <summary>
        /// The official sitting camera keys (key_bindings.xml sitting): with no modifier A/D and
        /// Left/Right spin the camera around the seated avatar, W/S and Up/Down orbit it in and out, and
        /// E/C and PageUp/PageDown pitch it; Shift keeps the W/S/E/C and vertical-arrow camera keys,
        /// while Shift+A/D/Left/Right stay avatar strafes (slide_left/right). Alt and Ctrl keep their
        /// third-person camera bindings, which the sitting section mirrors.
        /// </summary>
        public static WorldCameraInput SittingCameraForKey(Key key, KeyModifiers modifiers)
        {
            // key_bindings.xml sitting: Ctrl+Alt+E/C and Ctrl+Alt+PageUp/PageDown are spin_over/
            // spin_under (camera pitch). Without this, E/PageUp fell through to jump and C/PageDown to
            // the down control, moving the seated avatar instead of pitching the camera.
            if ((modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == (KeyModifiers.Control | KeyModifiers.Alt))
            {
                return key switch
                {
                    Key.E or Key.PageUp or Key.W or Key.Up => WorldCameraInput.OrbitUp,
                    Key.C or Key.PageDown or Key.S or Key.Down => WorldCameraInput.OrbitDown,
                    _ => WorldCameraInput.None,
                };
            }

            if ((modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0)
            {
                return WorldCameraInput.None;
            }

            var shift = (modifiers & KeyModifiers.Shift) != 0;
            return key switch
            {
                Key.A or Key.Left => shift ? WorldCameraInput.None : WorldCameraInput.OrbitLeft,
                Key.D or Key.Right => shift ? WorldCameraInput.None : WorldCameraInput.OrbitRight,
                Key.W or Key.Up => WorldCameraInput.ZoomIn,
                Key.S or Key.Down => WorldCameraInput.ZoomOut,
                Key.E or Key.PageUp => WorldCameraInput.OrbitUp,
                Key.C or Key.PageDown => WorldCameraInput.OrbitDown,
                _ => WorldCameraInput.None,
            };
        }

        /// <summary>
        /// The official flycam bindings (key_bindings.xml flycam): W/S move forward/backward, A/D truck,
        /// E/C rise and sink, the arrows yaw and pitch, Alt+WASD/E/C add yaw/pitch and forward/backward,
        /// Ctrl+Alt+W/S pitch, and Ctrl+Alt+Shift+A/D/W/S truck and rise/sink. Home is flycam_unroll and
        /// Z toggles the camera off; neither is a held control.
        /// </summary>
        public static WorldFlycamInput FlycamForKey(Key key, KeyModifiers modifiers)
        {
            var alt = (modifiers & KeyModifiers.Alt) != 0;
            var control = (modifiers & KeyModifiers.Control) != 0;
            var shift = (modifiers & KeyModifiers.Shift) != 0;
            if (alt && control && shift)
            {
                return key switch
                {
                    Key.A => WorldFlycamInput.Left,
                    Key.D => WorldFlycamInput.Right,
                    Key.W => WorldFlycamInput.Up,
                    Key.S => WorldFlycamInput.Down,
                    _ => WorldFlycamInput.None,
                };
            }

            if (alt && control)
            {
                return key switch
                {
                    Key.W => WorldFlycamInput.PitchUp,
                    Key.S => WorldFlycamInput.PitchDown,
                    _ => WorldFlycamInput.None,
                };
            }

            if (alt)
            {
                return key switch
                {
                    Key.A => WorldFlycamInput.YawLeft,
                    Key.D => WorldFlycamInput.YawRight,
                    Key.W => WorldFlycamInput.Forward,
                    Key.S => WorldFlycamInput.Backward,
                    Key.E => WorldFlycamInput.PitchUp,
                    Key.C => WorldFlycamInput.PitchDown,
                    _ => WorldFlycamInput.None,
                };
            }

            return key switch
            {
                Key.W => WorldFlycamInput.Forward,
                Key.S => WorldFlycamInput.Backward,
                Key.A => WorldFlycamInput.Left,
                Key.D => WorldFlycamInput.Right,
                Key.E => WorldFlycamInput.Up,
                Key.C => WorldFlycamInput.Down,
                Key.Left => WorldFlycamInput.YawLeft,
                Key.Right => WorldFlycamInput.YawRight,
                Key.Up => WorldFlycamInput.PitchUp,
                Key.Down => WorldFlycamInput.PitchDown,
                _ => WorldFlycamInput.None,
            };
        }
    }
}
