using System.Globalization;
using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The world as the particle editor needs it.</summary>
    public interface IParticleHost
    {
        Guid SelfId { get; }

        /// <summary>What the region reports for the object.</summary>
        SimParticleSystem? GetParticles(Guid objectId);

        /// <summary>Shows other particles on an object, for this viewer only; null shows its own again.</summary>
        void SetParticlePreview(Guid objectId, SimParticleSystem? system);

        /// <summary>Puts the script into the object, over the one an earlier call made. Tells how it went.</summary>
        Task<string> SaveParticlesAsync(Guid objectId, SimParticleSystem system, ParticleTarget target);

        /// <summary>Takes the particles off the object. Tells how it went.</summary>
        Task<string> StopParticlesAsync(Guid objectId);
    }

    /// <summary>A number of a particle system. The slider covers the usual range, the box all that a script accepts.</summary>
    public sealed class ParticleNumber(
        ParticleEditorViewModel editor,
        string label,
        float least,
        float usual,
        float most,
        Func<SimParticleSystem, float> read,
        Func<SimParticleSystem, float, SimParticleSystem> write) : ObservableObject
    {
        public string Label { get; } = label;

        public string BoxName => $"{Label}, exact";

        public decimal Least => (decimal)least;

        public decimal Most => (decimal)most;

        public double SliderLeast => least < 0 ? -usual : least;

        public double SliderMost => usual;

        public double Step => (SliderMost - SliderLeast) / 100;

        public decimal? Exact
        {
            get => Math.Round((decimal)Value, 3);
            set
            {
                // The box writes back what it shows, which is rounded
                if (value is { } number && number != Exact)
                {
                    Value = (float)number;
                }
            }
        }

        // Clamped, or the slider would write its end back for a number beyond it
        public double Slide
        {
            get => Math.Clamp(Value, SliderLeast, SliderMost);
            set
            {
                if (Math.Abs(value - Slide) > 0.0001)
                {
                    Value = (float)value;
                }
            }
        }

        private float Value
        {
            get => read(editor.System);
            set
            {
                var allowed = Math.Clamp(value, least, most);
                if (Math.Abs(allowed - Value) > 0.0004f)
                {
                    editor.System = write(editor.System, allowed);
                }
            }
        }

        internal void Refresh()
        {
            OnPropertyChanged(nameof(Exact));
            OnPropertyChanged(nameof(Slide));
        }
    }

    /// <summary>A yes or no of a particle system.</summary>
    public sealed class ParticleSwitch(ParticleEditorViewModel editor, string label, uint flag) : ObservableObject
    {
        public string Label { get; } = label;

        public bool IsOn
        {
            get => (editor.System.Particle.Flags & flag) != 0;
            set
            {
                if (value != IsOn)
                {
                    var particle = editor.System.Particle;
                    editor.System = editor.System with { Particle = particle with { Flags = value ? particle.Flags | flag : particle.Flags & ~flag } };
                }
            }
        }

        internal void Refresh() => OnPropertyChanged(nameof(IsOn));
    }

    public sealed record ParticleChoice<T>(string Label, T Value)
    {
        public override string ToString() => Label;
    }

    /// <summary>Edits the particles of one object. Every change is shown at once, only here, until it is put into the object.</summary>
    public sealed class ParticleEditorViewModel : ObservableObject
    {
        private const float Degree = MathF.PI / 180;
        // The least that arrives as more than nothing: sizes are sent in steps of 1/32
        private const float SmallestSize = 1f / 32;

        private readonly IParticleHost _host;
        private readonly Guid _objectId;
        private SimParticleSystem _system;
        private ParticleTarget _target;
        private string _status = "Only you see these particles until you put them into the object.";
        private bool _isBusy;

        public ParticleEditorViewModel(IParticleHost host, Guid objectId, string objectName)
        {
            _host = host;
            _objectId = objectId;
            ObjectName = objectName;
            _system = OwnParticles() ?? ParticleTemplates.Fountain;
            _target = FindTarget(_system);
            Emission =
            [
                Number("Seconds between bursts", 0.01f, 5, 60, static s => s.BurstRate, static (s, v) => s with { BurstRate = v }),
                Number("Particles in a burst", 1, 100, 255, static s => s.BurstPartCount, static (s, v) => s with { BurstPartCount = (byte)MathF.Round(v) }),
                Number("Distance from the object (m)", 0, 5, 50, static s => s.BurstRadius, static (s, v) => s with { BurstRadius = v }),
                Number("Angle from (°)", 0, 180, 180, static s => s.InnerAngle / Degree, static (s, v) => s with { InnerAngle = v * Degree }),
                Number("Angle to (°)", 0, 180, 180, static s => s.OuterAngle / Degree, static (s, v) => s with { OuterAngle = v * Degree }),
                Number("Stop after (seconds, 0 is never)", 0, 60, 255, static s => s.MaxAge, static (s, v) => s with { MaxAge = v }),
            ];
            Movement =
            [
                Number("Slowest start (m/s)", 0, 10, 100, static s => s.BurstSpeedMinimum, static (s, v) => s with { BurstSpeedMinimum = v }),
                Number("Fastest start (m/s)", 0, 10, 100, static s => s.BurstSpeedMaximum, static (s, v) => s with { BurstSpeedMaximum = v }),
                Number("Push east (m/s²)", -100, 10, 100, static s => s.Acceleration.X, static (s, v) => s with { Acceleration = s.Acceleration with { X = v } }),
                Number("Push north (m/s²)", -100, 10, 100, static s => s.Acceleration.Y, static (s, v) => s with { Acceleration = s.Acceleration with { Y = v } }),
                Number("Push up (m/s²)", -100, 10, 100, static s => s.Acceleration.Z, static (s, v) => s with { Acceleration = s.Acceleration with { Z = v } }),
                Number("Turn about X (rad/s)", -100, 10, 100, static s => s.AngularVelocity.X, static (s, v) => s with { AngularVelocity = s.AngularVelocity with { X = v } }),
                Number("Turn about Y (rad/s)", -100, 10, 100, static s => s.AngularVelocity.Y, static (s, v) => s with { AngularVelocity = s.AngularVelocity with { Y = v } }),
                Number("Turn about Z (rad/s)", -100, 10, 100, static s => s.AngularVelocity.Z, static (s, v) => s with { AngularVelocity = s.AngularVelocity with { Z = v } }),
            ];
            Look =
            [
                Part("Lifetime (seconds)", 0.1f, 10, 30, static p => p.MaxAge, static (p, v) => p with { MaxAge = v }),
                Part("Width at the start (m)", SmallestSize, 4, 4, static p => p.StartScale.X, static (p, v) => p with { StartScale = p.StartScale with { X = v } }),
                Part("Height at the start (m)", SmallestSize, 4, 4, static p => p.StartScale.Y, static (p, v) => p with { StartScale = p.StartScale with { Y = v } }),
                Part("Width at the end (m)", SmallestSize, 4, 4, static p => p.EndScale.X, static (p, v) => p with { EndScale = p.EndScale with { X = v } }),
                Part("Height at the end (m)", SmallestSize, 4, 4, static p => p.EndScale.Y, static (p, v) => p with { EndScale = p.EndScale with { Y = v } }),
                Part("Opacity at the start", 0, 1, 1, static p => p.StartColor.W, static (p, v) => p with { StartColor = p.StartColor with { W = v } }),
                Part("Opacity at the end", 0, 1, 1, static p => p.EndColor.W, static (p, v) => p with { EndColor = p.EndColor with { W = v } }),
                Part("Glow at the start", 0, 1, 1, static p => p.StartGlow, static (p, v) => p with { StartGlow = v }),
                Part("Glow at the end", 0, 1, 1, static p => p.EndGlow, static (p, v) => p with { EndGlow = v }),
            ];
            MovementSwitches =
            [
                new(this, "Drift with the wind", SimParticleFlags.Wind),
                new(this, "Bounce at the height of the object", SimParticleFlags.Bounce),
                new(this, "Move along with the object", SimParticleFlags.FollowSource),
                new(this, "Fly to the target", SimParticleFlags.TargetPosition),
                new(this, "Fly to the target in a straight line", SimParticleFlags.TargetLinear),
            ];
            LookSwitches =
            [
                new(this, "Change colour and opacity over the lifetime", SimParticleFlags.InterpolateColor),
                new(this, "Change size over the lifetime", SimParticleFlags.InterpolateScale),
                new(this, "Shine without light", SimParticleFlags.Emissive),
                new(this, "Turn in the direction of flight", SimParticleFlags.FollowVelocity),
                new(this, "Join them into a ribbon", SimParticleFlags.Ribbon),
            ];
            _host.SetParticlePreview(_objectId, Preview());
        }

        public string ObjectName { get; }

        public string Title => $"Particles — {ObjectName}";

        public IReadOnlyList<ParticleNumber> Emission { get; }

        public IReadOnlyList<ParticleNumber> Movement { get; }

        public IReadOnlyList<ParticleNumber> Look { get; }

        public IReadOnlyList<ParticleSwitch> MovementSwitches { get; }

        public IReadOnlyList<ParticleSwitch> LookSwitches { get; }

        public IReadOnlyList<ParticleChoice<SimParticleSystem?>> Templates { get; } =
            [new("What the object has", null), .. ParticleTemplates.All.Select(static entry => new ParticleChoice<SimParticleSystem?>(entry.Name, entry.System))];

        public IReadOnlyList<ParticleChoice<byte>> Patterns { get; } =
        [
            new("Drop at the object", SimParticlePatterns.Drop),
            new("In all directions", SimParticlePatterns.Explode),
            new("Fan, between two angles", SimParticlePatterns.Angle),
            new("Cone, between two angles", SimParticlePatterns.AngleCone),
        ];

        public IReadOnlyList<ParticleChoice<ParticleTarget>> Targets { get; } =
        [
            new("Nothing", ParticleTarget.None),
            new("The object itself", ParticleTarget.Self),
            new("The owner of the object", ParticleTarget.Owner),
            new("An id", ParticleTarget.Id),
        ];

        public IReadOnlyList<ParticleChoice<(byte Source, byte Dest)>> Blends { get; } =
        [
            new("Normal", (7, 9)),
            new("Add light", (7, 0)),
            new("Add light, ignore opacity", (0, 0)),
            new("Darken what is behind", (2, 1)),
        ];

        public SimParticleSystem System
        {
            get => _system;
            set
            {
                _system = value;
                Refresh();
                _host.SetParticlePreview(_objectId, Preview());
            }
        }

        public ParticleChoice<byte>? Pattern
        {
            get => Patterns.FirstOrDefault(choice => choice.Value == _system.Pattern);
            set
            {
                if (value is not null && value.Value != _system.Pattern)
                {
                    System = _system with { Pattern = value.Value };
                }
            }
        }

        public ParticleChoice<(byte Source, byte Dest)>? Blend
        {
            get => Blends.FirstOrDefault(choice => choice.Value == (_system.Particle.BlendSource, _system.Particle.BlendDest));
            set
            {
                if (value is not null && value != Blend)
                {
                    System = _system with { Particle = _system.Particle with { BlendSource = value.Value.Source, BlendDest = value.Value.Dest } };
                }
            }
        }

        public ParticleChoice<ParticleTarget>? Target
        {
            get => Targets.First(choice => choice.Value == _target);
            set
            {
                if (value is not null && value.Value != _target)
                {
                    _target = value.Value;
                    System = _system;
                }
            }
        }

        public bool HasTargetId => _target == ParticleTarget.Id;

        public string TargetId
        {
            get => _system.TargetId == Guid.Empty ? string.Empty : _system.TargetId.ToString("D");
            set => SetId(value, _system.TargetId, id => _system with { TargetId = id });
        }

        public string Texture
        {
            get => _system.TextureId == Guid.Empty ? string.Empty : _system.TextureId.ToString("D");
            set => SetId(value, _system.TextureId, id => _system with { TextureId = id });
        }

        public string StartColor
        {
            get => Hex(_system.Particle.StartColor);
            set => SetColor(value, start: true);
        }

        public string EndColor
        {
            get => Hex(_system.Particle.EndColor);
            set => SetColor(value, start: false);
        }

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        public bool IsReady => _isBusy == false;

        public string Script => ParticleScript.Write(_system, _target);

        public void Use(SimParticleSystem? template)
        {
            var system = template ?? OwnParticles();
            if (system is null)
            {
                Status = "The object has no particles.";
                return;
            }

            _target = FindTarget(system);
            System = system;
            Status = "Only you see these particles until you put them into the object.";
        }

        public Task SaveAsync() => RunAsync(() => _host.SaveParticlesAsync(_objectId, Preview(), _target), "Saving the script…");

        public Task StopAsync() => RunAsync(
            async () =>
            {
                _host.SetParticlePreview(_objectId, null);
                return await _host.StopParticlesAsync(_objectId).ConfigureAwait(true);
            },
            "Ending the particles…");

        public void SetColor(Vector3 color, bool start)
        {
            var particle = _system.Particle;
            System = _system with
            {
                Particle = start
                    ? particle with { StartColor = new Vector4(color, particle.StartColor.W) }
                    : particle with { EndColor = new Vector4(color, particle.EndColor.W) },
            };
        }

        /// <summary>The object shows its own particles again.</summary>
        public void Close() => _host.SetParticlePreview(_objectId, null);

        internal static string Hex(Vector4 color) => string.Create(
            CultureInfo.InvariantCulture,
            $"#{Channel(color.X):X2}{Channel(color.Y):X2}{Channel(color.Z):X2}");

        private static int Channel(float value) => (int)MathF.Round(Math.Clamp(value, 0, 1) * 255);

        private static ParticleTarget FindTarget(SimParticleSystem system) => system.TargetId == Guid.Empty ? ParticleTarget.None : ParticleTarget.Id;

        private SimParticleSystem? OwnParticles() => _host.GetParticles(_objectId);

        // The target of a script is a function; here it is the id that the function will give
        private SimParticleSystem Preview() => _system with
        {
            StartAge = 0,
            TargetId = _target switch
            {
                ParticleTarget.Self => _objectId,
                ParticleTarget.Owner => _host.SelfId,
                ParticleTarget.Id => _system.TargetId,
                _ => Guid.Empty,
            },
        };

        private async Task RunAsync(Func<Task<string>> action, string progress)
        {
            if (_isBusy)
            {
                return;
            }

            _isBusy = true;
            OnPropertyChanged(nameof(IsReady));
            Status = progress;
            try
            {
                Status = await action().ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                Status = ErrorText.Describe(exception);
            }
            finally
            {
                _isBusy = false;
                OnPropertyChanged(nameof(IsReady));
            }
        }

        /// <summary>What a text box of the window shows once it is left: the value in use. Says so when the text was not taken.</summary>
        public string Settle(string field, string text)
        {
            var (used, isUsed, wanted) = field switch
            {
                nameof(StartColor) => (StartColor, TryReadColor(text, out _), "a colour such as #99CCFF"),
                nameof(EndColor) => (EndColor, TryReadColor(text, out _), "a colour such as #99CCFF"),
                nameof(Texture) => (Texture, TryReadId(text, out _), "the id of a texture"),
                nameof(TargetId) => (TargetId, TryReadId(text, out _), "an id"),
                _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Not a text box of the particle editor."),
            };
            if (isUsed == false)
            {
                Status = $"“{text.Trim()}” is not {wanted}. The one before is kept.";
            }

            return used;
        }

        private static bool TryReadId(string text, out Guid id)
        {
            id = Guid.Empty;
            return string.IsNullOrWhiteSpace(text) || Guid.TryParse(text.Trim(), out id);
        }

        private static bool TryReadColor(string text, out int rgb)
        {
            var digits = text.Trim().TrimStart('#');
            rgb = 0;
            return digits.Length == 6 && int.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb);
        }

        private void SetId(string text, Guid present, Func<Guid, SimParticleSystem> write)
        {
            if (TryReadId(text, out var id) && id != present)
            {
                System = write(id);
            }
        }

        private void SetColor(string text, bool start)
        {
            if (TryReadColor(text, out var rgb))
            {
                SetColor(new Vector3((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255) / 255, start);
            }
        }

        private ParticleNumber Number(
            string label,
            float least,
            float usual,
            float most,
            Func<SimParticleSystem, float> read,
            Func<SimParticleSystem, float, SimParticleSystem> write) => new(this, label, least, usual, most, read, write);

        private ParticleNumber Part(
            string label,
            float least,
            float usual,
            float most,
            Func<SimParticleData, float> read,
            Func<SimParticleData, float, SimParticleData> write) =>
            new(this, label, least, usual, most, s => read(s.Particle), (s, v) => s with { Particle = write(s.Particle, v) });

        private void Refresh()
        {
            foreach (var number in Emission.Concat(Movement).Concat(Look))
            {
                number.Refresh();
            }

            foreach (var entry in MovementSwitches.Concat(LookSwitches))
            {
                entry.Refresh();
            }

            OnPropertyChanged(string.Empty);
        }
    }

    /// <summary>Effects to begin with. They use the round particle the viewer draws when no texture is given.</summary>
    public static class ParticleTemplates
    {
        private const uint Fades = SimParticleFlags.InterpolateColor | SimParticleFlags.InterpolateScale;

        public static SimParticleSystem Fountain { get; } = Make(
            SimParticlePatterns.AngleCone,
            Fades | SimParticleFlags.FollowVelocity,
            life: 3,
            start: new Vector4(0.6f, 0.8f, 1, 0.8f),
            end: new Vector4(0.8f, 0.95f, 1, 0),
            startSize: 0.1f,
            endSize: 0.25f) with
        {
            BurstRate = 0.05f,
            BurstPartCount = 6,
            OuterAngle = 0.25f,
            BurstSpeedMinimum = 3.5f,
            BurstSpeedMaximum = 4.5f,
            Acceleration = new Vector3(0, 0, -3.5f),
        };

        public static IReadOnlyList<(string Name, SimParticleSystem System)> All { get; } =
        [
            ("Fountain", Fountain),
            ("Fire", Make(SimParticlePatterns.AngleCone, Fades | SimParticleFlags.Emissive, 1.2f, new Vector4(1, 0.75f, 0.2f, 0.7f), new Vector4(0.9f, 0.1f, 0, 0), 0.45f, 0.12f) with
            {
                BurstRate = 0.04f,
                BurstPartCount = 4,
                BurstRadius = 0.1f,
                OuterAngle = 0.35f,
                BurstSpeedMinimum = 0.3f,
                BurstSpeedMaximum = 0.8f,
                Acceleration = new Vector3(0, 0, 1),
            }),
            ("Smoke", Make(SimParticlePatterns.AngleCone, Fades | SimParticleFlags.Wind, 8, new Vector4(0.45f, 0.45f, 0.45f, 0.35f), new Vector4(0.75f, 0.75f, 0.75f, 0), 0.4f, 2.5f) with
            {
                BurstRate = 0.25f,
                BurstPartCount = 2,
                OuterAngle = 0.2f,
                BurstSpeedMinimum = 0.4f,
                BurstSpeedMaximum = 0.7f,
                Acceleration = new Vector3(0, 0, 0.1f),
            }),
            ("Snow", Make(SimParticlePatterns.Explode, SimParticleFlags.Wind, 12, new Vector4(1, 1, 1, 0.9f), new Vector4(1, 1, 1, 0.9f), 0.06f, 0.06f) with
            {
                BurstRate = 0.1f,
                BurstPartCount = 8,
                BurstRadius = 6,
                BurstSpeedMaximum = 0.1f,
                Acceleration = new Vector3(0, 0, -0.1f),
            }),
            ("Sparkles", Make(SimParticlePatterns.Explode, Fades | SimParticleFlags.Emissive, 1.5f, new Vector4(1, 0.95f, 0.6f, 1), new Vector4(1, 0.6f, 0.9f, 0), 0.08f, 0.04f) with
            {
                BurstRate = 0.1f,
                BurstPartCount = 5,
                BurstRadius = 0.6f,
                BurstSpeedMinimum = 0.05f,
                BurstSpeedMaximum = 0.3f,
            }),
        ];

        private static SimParticleSystem Make(byte pattern, uint flags, float life, Vector4 start, Vector4 end, float startSize, float endSize) => new()
        {
            Crc = 1,
            SourceFlags = SimParticleSourceFlags.UseNewAngle,
            Pattern = pattern,
            Particle = new SimParticleData
            {
                Flags = flags,
                MaxAge = life,
                StartColor = start,
                EndColor = end,
                StartScale = new Vector2(startSize),
                EndScale = new Vector2(endSize),
                BlendSource = 7,
                BlendDest = 9,
            },
        };
    }
}
