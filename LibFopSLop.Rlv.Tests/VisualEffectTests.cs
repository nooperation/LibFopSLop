using System.Numerics;

namespace LibFopSLop.Rlv.Tests
{
    public class VisualEffectTests : RestrictionsBase
    {
        private readonly RlvObject _other = new("Other", new Guid("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"));

        private Task<bool> Send(string command, RlvObject? sender = null)
        {
            var from = sender ?? _sender;
            return _rlv.ProcessMessage(command, from.Id, from.Name);
        }

        [Fact]
        public async Task ModifiersNeedTheEffectHeldByTheSameObject()
        {
            Assert.False(await Send("@setoverlay_alpha:0.5=force"));
            Assert.True(await Send("@setoverlay=n"));
            Assert.False(await Send("@setoverlay_alpha:0.5=force", _other));
            Assert.True(await Send("@setoverlay_alpha:0.5=force"));
            Assert.Equal(0.5f, _rlv.Effects.Current.Overlay!.Alpha.At(_rlv.Effects.Now).X);
            Assert.False(await Send("@setsphere_mode:1=force"));
            Assert.False(await Send("@setoverlay_alpha:x=force"));
            Assert.False(await Send("@setoverlay_unknown:1=force"));
        }

        [Fact]
        public async Task AnOverlayKeepsItsTextureTintAndTouchBlock()
        {
            var texture = Guid.NewGuid();
            await Send($"@setoverlay=n,setoverlay_touch=n,setoverlay_texture:{texture}=force,setoverlay_tint:1/0.5/0=force");
            var overlay = _rlv.Effects.Current.Overlay!;
            Assert.Equal(texture, overlay.Texture);
            Assert.Equal(new Vector4(1, 0.5f, 0, 0), overlay.Tint.At(0));
            Assert.True(overlay.BlocksTouch);

            await Send("@setoverlay_texture=force,setoverlay_tint=force,setoverlay_touch=y");
            overlay = _rlv.Effects.Current.Overlay!;
            Assert.Null(overlay.Texture);
            Assert.Equal(new Vector4(1, 1, 1, 0), overlay.Tint.At(0));
            Assert.False(overlay.BlocksTouch);
        }

        [Fact]
        public async Task TheOldestOverlayShowsAndTheNextTakesOver()
        {
            await Send("@setoverlay=n");
            await Send("@setoverlay=n", _other);
            Assert.Equal(_sender.Id, _rlv.Effects.Current.Overlay!.Sender);
            await Send("@setoverlay=y");
            Assert.Equal(_other.Id, _rlv.Effects.Current.Overlay!.Sender);
            await Send("@clear", _other);
            Assert.True(_rlv.Effects.Current.IsEmpty);
        }

        [Fact]
        public async Task TweensRunFromTheValueShownToTheTarget()
        {
            await Send("@setoverlay=n,setoverlay_alpha:0=force");
            Assert.True(await Send("@setoverlay_tween:1;;10=force"));
            var alpha = _rlv.Effects.Current.Overlay!.Alpha;
            Assert.Equal(10, alpha.Duration);
            Assert.Equal(0f, alpha.At(alpha.Start).X);
            Assert.Equal(0.5f, alpha.At(alpha.Start + 5).X, 0.001f);
            Assert.Equal(1f, alpha.At(alpha.Start + 20).X);
            Assert.False(await Send("@setoverlay_tween:1;10=force"));
            Assert.False(await Send("@setoverlay_tween:1;;=force"));
        }

        [Fact]
        public async Task ASphereTakesEveryModifier()
        {
            await Send("@setsphere=n,setsphere_mode:4=force,setsphere_origin:1=force,setsphere_param:16/8/0/0=force,"
                + "setsphere_distmin:2=force,setsphere_distmax:9.5=force,setsphere_valuemin:0=force,setsphere_valuemax:0.75=force,"
                + "setsphere_distextend:3=force");
            var sphere = Assert.Single(_rlv.Effects.Current.Spheres);
            Assert.Equal(RlvSphereMode.Pixelate, sphere.Mode);
            Assert.Equal(RlvSphereOrigin.Camera, sphere.Origin);
            Assert.Equal(new Vector4(16, 8, 0, 0), sphere.Parameters.At(0));
            Assert.Equal(2f, sphere.DistanceMin.At(0).X);
            Assert.Equal(9.5f, sphere.DistanceMax.At(0).X);
            Assert.Equal(0f, sphere.ValueMin.At(0).X);
            Assert.Equal(0.75f, sphere.ValueMax.At(0).X);
            Assert.Equal(RlvSphereExtend.BeyondMaximum | RlvSphereExtend.InsideMinimum, sphere.Extend);

            await Send("@setsphere_tween:4=force,setsphere_distmax:20=force");
            Assert.Equal(4, _rlv.Effects.Current.Spheres[0].DistanceMax.Duration);
        }

        [Fact]
        public async Task SixSpheresAreTheMost()
        {
            for (var index = 0; index < 6; index++)
            {
                Assert.True(await Send("@setsphere=n", new RlvObject($"Sphere {index}", Guid.NewGuid())));
            }

            Assert.False(await Send("@setsphere=n"));
            Assert.Equal(6, _rlv.Effects.Current.Spheres.Length);
        }

        [Fact]
        public async Task CameraOffsetsComeFromTheRestrictionThenTheForceCommand()
        {
            Assert.True(await Send("@setcam_eyeoffset:-2/0/1=force"));
            Assert.Equal(new Vector3(-2, 0, 1), _rlv.Permissions.GetCameraRestrictions().Offsets.Eye);
            Assert.False(_rlv.Permissions.GetCameraRestrictions().IsPresetLocked);

            Assert.True(await Send("@setcam_eyeoffset:-5/0/0=n"));
            var restrictions = _rlv.Permissions.GetCameraRestrictions();
            Assert.Equal(new Vector3(-5, 0, 0), restrictions.Offsets.Eye);
            Assert.True(restrictions.IsPresetLocked);
            Assert.False(await Send("@setcam_focusoffset:1/0/0=force"));

            await Send("@setcam_eyeoffset:-5/0/0=y");
            Assert.True(_rlv.Permissions.GetCameraRestrictions().Offsets.IsEmpty);
            Assert.True(await Send("@setcam_eyeoffsetscale:2=force"));
            Assert.Equal(2f, _rlv.Permissions.GetCameraRestrictions().Offsets.EyeScale);
            Assert.True(await Send("@setcam_eyeoffsetscale=force"));
            Assert.True(_rlv.Permissions.GetCameraRestrictions().Offsets.IsEmpty);
            Assert.False(await Send("@setcam_eyeoffset:1/2=n"));
        }

        [Fact]
        public async Task TheSetcamHolderIsTheOnlyOneHeard()
        {
            await Send("@setcam_avdistmax:4=n,setcam_unlock=n", _other);
            Assert.True(await Send("@setcam=n"));
            Assert.False(await Send("@setcam=n", _other));
            var restrictions = _rlv.Permissions.GetCameraRestrictions();
            Assert.Null(restrictions.AvDistMax);
            Assert.False(restrictions.IsLocked);
            Assert.True(restrictions.IsPresetLocked);
            Assert.False(await Send("@setcam_fov:1=force", _other));
            Assert.False(await Send("@setcam_eyeoffset:1/0/0=force", _other));
            Assert.True(await Send("@setcam_fov:1=force"));
            Assert.True(await Send("@setcam_origindistmax:3=n"));
            Assert.Equal(3f, _rlv.Permissions.GetCameraRestrictions().OriginDistMax);

            await Send("@setcam=y");
            Assert.Equal(4f, _rlv.Permissions.GetCameraRestrictions().AvDistMax);
        }

        [Fact]
        public async Task ZoomLimitsWithoutAMultiplierMeanOne()
        {
            Assert.True(await Send("@camzoommax=n"));
            var restrictions = _rlv.Permissions.GetCameraRestrictions();
            Assert.Equal(1f, restrictions.ZoomMax);
            Assert.Equal(CameraRestrictions.DefaultFieldOfView, restrictions.FieldOfViewMax);
        }

        [Fact]
        public async Task CameraFocusAndModeOptionsAreChecked()
        {
            Assert.False(await Send("@setcam_focus:here=force"));
            Assert.False(await Send($"@setcam_focus:{Guid.NewGuid()};far=force"));
            Assert.False(await Send("@setcam_mode:sideways=force"));
            Assert.True(await Send("@setcam_mode=force"));
        }
    }
}
