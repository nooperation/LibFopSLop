using System.Diagnostics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Faces of classic avatars: from the grid (gestures like /smile, scripts) or brought along by an animation
    /// (LLKeyframeMotion::onActivate). Everything here is guarded by _avatarStateLock.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private sealed class AvatarExpressionState
        {
            /// <summary>The faces the grid last said are on, with their sequence, to know a new one.</summary>
            public Dictionary<Guid, int> Signalled { get; set; } = [];

            /// <summary>When each morph began.</summary>
            public Dictionary<int, long> Started { get; } = [];

            /// <summary>What the head was last built with; empty is the plain face.</summary>
            public Dictionary<int, float> Applied { get; set; } = [];
        }

        private readonly Dictionary<Guid, AvatarExpressionState> _avatarExpressions = [];
        private long _expressionBuilds;

        /// <summary>Diagnostics: head builds that carried a face.</summary>
        public long ExpressionBuilds => Interlocked.Read(ref _expressionBuilds);

        /// <summary>Starts the faces that are new in what the grid says an avatar plays.</summary>
        private void ObserveExpressionSignalsLocked(Guid avatarId, IReadOnlyList<AvatarAnimationSignal> signals)
        {
            var faces = new Dictionary<Guid, int>();
            foreach (var signal in signals)
            {
                if (SecondLifeExpression.ParameterOf(signal.Id) is not null)
                {
                    faces[signal.Id] = signal.Sequence;
                }
            }

            if (_avatarExpressions.TryGetValue(avatarId, out var state) == false)
            {
                if (faces.Count == 0)
                {
                    return;
                }

                state = _avatarExpressions[avatarId] = new AvatarExpressionState();
            }

            foreach (var (id, sequence) in faces)
            {
                if (state.Signalled.TryGetValue(id, out var before) == false || before != sequence)
                {
                    StartExpressionLocked(avatarId, SecondLifeExpression.ParameterOf(id)!.Value);
                }
            }

            state.Signalled = faces;
        }

        private void StartExpressionLocked(Guid avatarId, int parameter)
        {
            if (_avatarExpressions.TryGetValue(avatarId, out var state) == false)
            {
                state = _avatarExpressions[avatarId] = new AvatarExpressionState();
            }

            state.Started[parameter] = Stopwatch.GetTimestamp();
            DiagnosticsHub.Record("avatar-expression", "A face began.", new { avatarId, parameter });
        }

        /// <summary>Shows a face on an avatar, the own one unless told otherwise, for this viewer alone (diagnostics).</summary>
        public bool TryExpression(string name, Guid? avatarId = null)
        {
            var target = avatarId ?? _selfId;
            if (SecondLifeExpression.ParameterOf(name) is not { } parameter || target == Guid.Empty)
            {
                return false;
            }

            RunAvatarStateOrDefer(() => StartExpressionLocked(target, parameter));
            return true;
        }

        /// <summary>
        /// The morphs an avatar's face needs now, or null when they are close enough to those the head was built with.
        /// </summary>
        private Dictionary<int, float>? UpdateExpressionLocked(Guid avatarId, long now)
        {
            if (_avatarExpressions.TryGetValue(avatarId, out var state) == false)
            {
                return null;
            }

            var weights = new Dictionary<int, float>();
            var most = 0f;
            foreach (var (parameter, started) in state.Started.ToArray())
            {
                var seconds = (float)Stopwatch.GetElapsedTime(started, now).TotalSeconds;
                if (seconds >= SecondLifeExpression.Duration)
                {
                    state.Started.Remove(parameter);
                    continue;
                }

                var weight = SecondLifeExpression.Weight(seconds);
                weights[parameter] = weight;
                most = Math.Max(most, weight);
            }

            if (weights.Count == 0)
            {
                if (state.Applied.Count > 0)
                {
                    return weights;
                }

                if (state.Signalled.Count == 0)
                {
                    _avatarExpressions.Remove(avatarId);
                }

                return null;
            }

            weights[SecondLifeExpression.ClosedMouthParameter] = 1 - most;
            var changed = state.Applied.Count == 0 ? most > 0.05f
                : weights.Any(pair => Math.Abs(pair.Value - state.Applied.GetValueOrDefault(pair.Key)) >= 0.1f || (pair.Value == 1 && state.Applied.GetValueOrDefault(pair.Key) != 1));
            return changed ? weights : null;
        }

        /// <summary>Adds the face the head has now, so that a build for another reason does not drop it.</summary>
        private Dictionary<int, float> WithExpression(Guid avatarId, Dictionary<int, float> weights)
        {
            if (_avatarExpressions.TryGetValue(avatarId, out var state))
            {
                foreach (var (parameter, weight) in state.Applied)
                {
                    weights[parameter] = weight;
                }
            }

            return weights;
        }

        private void SetAppliedExpression(Guid avatarId, Dictionary<int, float> weights)
        {
            if (_avatarExpressions.TryGetValue(avatarId, out var state))
            {
                state.Applied = weights;
                if (weights.Count > 0)
                {
                    Interlocked.Increment(ref _expressionBuilds);
                }
            }
        }
    }
}
