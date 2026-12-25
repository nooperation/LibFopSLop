using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Sums in the number fields (LLLineEditor::evaluateFloat, lllineeditor.cpp:2402): "2*3", "PX+0.5", "=SX/4". A sum is
    /// worked out on Enter, on leaving the field and before the values are applied. The names are the official ones
    /// (llcalc.cpp:34-66) and stand for the numbers in the other fields.
    /// </summary>
    public partial class ObjectEditWindow
    {
        private const string SumsTip = "Sums work too, such as 2*3, PX+0.5 or SX/4. "
            + "Names: PX PY PZ position, SX SY SZ size, RX RY RZ rotation.";

        private readonly record struct NumberField(TextBox Box, string? Name, bool Whole);

        private readonly Dictionary<string, float> _numberNames = new(StringComparer.Ordinal);
        private NumberField[] _numberFields = [];

        private void InitializeNumberFields()
        {
            _numberFields =
            [
                new(PositionXBox, "PX", false), new(PositionYBox, "PY", false), new(PositionZBox, "PZ", false),
                new(ScaleXBox, "SX", false), new(ScaleYBox, "SY", false), new(ScaleZBox, "SZ", false),
                new(RotationXBox, "RX", false), new(RotationYBox, "RY", false), new(RotationZBox, "RZ", false),
                new(CopyStepXBox, null, false), new(CopyStepYBox, null, false), new(CopyStepZBox, null, false),
                new(ShapeHollowBox, "HLW", false),
                new(ShapeCutBeginBox, "CB", false), new(ShapeCutEndBox, "CE", false),
                new(ShapeSliceBeginBox, "PB", false), new(ShapeSliceEndBox, "PE", false),
                new(ShapeTwistBeginBox, "TB", false), new(ShapeTwistBox, "TE", false),
                new(ShapeShearXBox, "SHX", false), new(ShapeShearYBox, "SHY", false),
                new(ShapeTaperXBox, "TPX", false), new(ShapeTaperYBox, "TPY", false),
                new(ShapeRadiusOffsetBox, "ROF", false), new(ShapeRevolutionsBox, "REV", false),
                new(ShapeSkewBox, "SKW", false),
                new(ShapeHoleSizeXBox, "HLX", false), new(ShapeHoleSizeYBox, "HLY", false),
                new(ScaleSBox, "TSU", false), new(ScaleTBox, "TSV", false),
                new(OffsetSBox, "TOU", false), new(OffsetTBox, "TOV", false),
                new(TextureRotationBox, "TROT", false), new(TransparencyBox, "TRNS", false), new(GlowBox, "GLOW", false),
                new(RepeatsPerMeterBox, null, false),
                new(NormalRepeatXBox, null, false), new(NormalRepeatYBox, null, false), new(NormalRotationBox, null, false),
                new(NormalOffsetXBox, null, false), new(NormalOffsetYBox, null, false),
                new(SpecularRepeatXBox, null, false), new(SpecularRepeatYBox, null, false), new(SpecularRotationBox, null, false),
                new(SpecularOffsetXBox, null, false), new(SpecularOffsetYBox, null, false),
                new(SpecularRedBox, null, true), new(SpecularGreenBox, null, true), new(SpecularBlueBox, null, true),
                new(GlossinessBox, null, true), new(EnvironmentBox, null, true), new(AlphaCutoffBox, null, true),
                new(ColorRedBox, null, true), new(ColorGreenBox, null, true), new(ColorBlueBox, null, true),
                new(LightRedBox, null, true), new(LightGreenBox, null, true), new(LightBlueBox, null, true), new(LightAlphaBox, null, true),
                new(LightRadiusBox, null, false), new(LightCutoffBox, null, false), new(LightFalloffBox, null, false),
                new(ProjectorFovBox, null, false), new(ProjectorFocusBox, null, false), new(ProjectorAmbianceBox, null, false),
                new(FlexSoftnessBox, null, true), new(FlexTensionBox, null, false), new(FlexAirFrictionBox, null, false),
                new(FlexGravityBox, null, false), new(FlexWindBox, null, false),
                new(FlexForceXBox, null, false), new(FlexForceYBox, null, false), new(FlexForceZBox, null, false),
                new(PhysicsGravityBox, null, false), new(PhysicsFrictionBox, null, false),
                new(PhysicsDensityBox, null, false), new(PhysicsRestitutionBox, null, false),
                new(ProbeAmbianceBox, null, false), new(ProbeNearClipBox, null, false),
                new(PbrRedBox, null, false), new(PbrGreenBox, null, false), new(PbrBlueBox, null, false), new(PbrAlphaBox, null, false),
                new(PbrMetallicBox, null, false), new(PbrRoughnessBox, null, false), new(PbrCutoffBox, null, false),
                new(PbrEmissiveRedBox, null, false), new(PbrEmissiveGreenBox, null, false), new(PbrEmissiveBlueBox, null, false),
            ];
            foreach (var field in _numberFields)
            {
                if (field.Name is not null)
                {
                    ToolTip.SetTip(field.Box, SumsTip);
                }

                field.Box.PropertyChanged += (_, e) =>
                {
                    // What is being typed is not the object's value yet
                    if (e.Property == TextBox.TextProperty && field.Box.IsKeyboardFocusWithin == false)
                    {
                        RememberNumber(field);
                    }
                };
                field.Box.LostFocus += (_, _) => WorkOut(field);
                field.Box.KeyDown += (_, e) =>
                {
                    if (e.Key is Key.Enter or Key.Return && WorkOut(field))
                    {
                        field.Box.SelectAll();
                        e.Handled = true;
                    }
                };
            }
        }

        private void RememberNumber(NumberField field)
        {
            if (field.Name is not null && NumberExpression.IsPlainNumber(field.Box.Text, out var value))
            {
                _numberNames[field.Name] = value;
            }
        }

        /// <summary>Puts the answer in place of a sum; true when there was one.</summary>
        private bool WorkOut(NumberField field)
        {
            var text = field.Box.Text;
            if (field.Box.IsReadOnly || string.IsNullOrWhiteSpace(text) || NumberExpression.IsPlainNumber(text, out _)
                || NumberExpression.TryEvaluate(text, _numberNames, out var answer) == false)
            {
                return false;
            }

            field.Box.Text = field.Whole
                ? MathF.Round(answer).ToString("0", CultureInfo.InvariantCulture)
                : answer.ToString("0.######", CultureInfo.InvariantCulture);
            return true;
        }

        /// <summary>Before anything is sent: a button can be pressed from the keyboard with a sum still in a field.</summary>
        private void WorkOutSums()
        {
            foreach (var field in _numberFields)
            {
                WorkOut(field);
            }
        }

        // ---- Repeats per metre and planar mapping ------------------------------------------------------------------

        /// <summary>A planar texture stores half the repeats the official panel shows (llpanelface.cpp:1508, 1556).</summary>
        private static float ShownRepeats(byte mapping) => mapping == 1 ? 2f : 1f;

        private byte _shownMapping;

        private void ShowRepeatsPerMeter(int face, float scaleS, float scaleT, byte mapping)
        {
            RepeatsPerMeterBox.Text = _snapshot?.Scale is { } size
                ? Format(SurfaceFields.RepeatsPerMeter(face, size, scaleS, scaleT))
                : string.Empty;
            ApplyRepeatsButton.IsEnabled = _canModify && mapping != 1;
            AlignFacesButton.IsEnabled = _canModify && mapping == 1;
        }

        /// <summary>The stored repeats stay the same when the mapping changes, so what the fields show does not.</summary>
        private void OnMappingChanged(object? sender, SelectionChangedEventArgs e)
        {
            var mapping = SelectedValue(MappingBox, (byte)0);
            if (_refreshing == false && mapping != _shownMapping)
            {
                var factor = ShownRepeats(mapping) / ShownRepeats(_shownMapping);
                foreach (var box in new[] { ScaleSBox, ScaleTBox })
                {
                    if (NumberExpression.IsPlainNumber(box.Text, out var repeats))
                    {
                        box.Text = Format(repeats * factor);
                    }
                }

                ApplyRepeatsButton.IsEnabled = _canModify && mapping != 1;
            }

            _shownMapping = mapping;
        }

        private async void OnAlignFacesClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _canModify == false)
            {
                return;
            }

            if (TryReadFace(FaceBox.Text, out var face, out var error) == false)
            {
                SetStatus(error ?? "Enter a face number.");
                return;
            }

            SetStatus("Lining up…");
            try
            {
                SetStatus(await _owner.AlignPlanarFacesAsync(_objectId, face));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                SetStatus(Services.ErrorText.Describe(exception));
            }
        }

        private async void OnApplyRepeatsClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _canModify == false)
            {
                return;
            }

            WorkOutSums();
            if (TryReadFace(FaceBox.Text, out var face, out var error) == false
                || TryReadFloat(RepeatsPerMeterBox.Text, "repeats per metre", 0.01f, 100, out var repeats, out error) == false)
            {
                SetStatus(error ?? "Enter how often the texture repeats in a metre.");
                return;
            }

            var outcome = await _owner.ApplyRepeatsPerMeterAsync(_objectId, EveryFaceCheck.IsChecked == true ? null : face, repeats);
            SetStatus(Describe(outcome, "Repeats per metre"));
            await LoadFaceAsync();
        }
    }
}
