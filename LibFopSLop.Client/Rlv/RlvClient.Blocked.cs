using LibFopSLop.Protocol;

namespace LibFopSLop.Client
{
    public sealed partial class RlvClient
    {
        /// <summary>The experience permission an attach request carries (llexperiencelog.cpp).</summary>
        private const int ExperiencePermissionAttach = 4;

        /// <summary>An experience attachment not yet matched to an object is forgotten after this long (rlvhandler.cpp onGC).</summary>
        private static readonly TimeSpan UnresolvedBlockTimeout = TimeSpan.FromMinutes(5);

        private readonly List<BlockedObject> _blockedObjects = [];

        /// <summary>
        /// A temporary attachment an experience put on. Its id is empty until the attachment list names it. While it is
        /// blocked its commands fail, except removes and <c>@clear</c>.
        /// </summary>
        private sealed record BlockedObject(Guid Id, string Name, DateTimeOffset At);

        /// <summary>The objects whose RLV commands are refused, for diagnostics.</summary>
        public IReadOnlyList<Guid> BlockedObjectIds
        {
            get
            {
                lock (_gate)
                {
                    return _blockedObjects.Where(blocked => blocked.Id != Guid.Empty).Select(blocked => blocked.Id).ToList();
                }
            }
        }

        /// <summary>
        /// Whether a command from <paramref name="senderId"/> is refused because the object is blocked: anything but a
        /// remove (<c>=y</c>, <c>=rem</c>) or <c>@clear</c> (RlvHandler::processCommand).
        /// </summary>
        internal bool IsBlockedCommand(Guid senderId, string command)
        {
            lock (_gate)
            {
                if (_blockedObjects.Any(blocked => blocked.Id == senderId) == false)
                {
                    return false;
                }
            }

            var behaviour = command.TrimStart('@');
            var equals = behaviour.IndexOf('=');
            var param = equals < 0 ? string.Empty : behaviour[(equals + 1)..];
            var name = (equals < 0 ? behaviour : behaviour[..equals]).Split(':')[0];
            return name.Equals("clear", StringComparison.OrdinalIgnoreCase) == false
                && param.Equals("y", StringComparison.OrdinalIgnoreCase) == false
                && param.Equals("rem", StringComparison.OrdinalIgnoreCase) == false;
        }

        /// <summary>
        /// Experiences may not take part in RLV (the reference allows them only above a maturity threshold the user
        /// sets, off by default; RS1). An attach by one blocks the attachment it puts on: its restrictions are cleared
        /// and later commands from it fail (RlvHandler::onExperienceEvent, onExperienceAttach).
        /// </summary>
        private async Task PumpExperienceEventsAsync(CancellationToken token)
        {
            while (token.IsCancellationRequested == false)
            {
                try
                {
                    using var subscription = _client.Subscribe<ExperienceLogReceivedEvent>(64).BufferOnOverflow();
                    await foreach (var experience in subscription.ReadAllAsync(token).ConfigureAwait(false))
                    {
                        if (Enabled == false || ReadPermission(experience.Entry) != ExperiencePermissionAttach)
                        {
                            continue;
                        }

                        var name = experience.ObjectName.Length != 0 ? experience.ObjectName : ReadObjectName(experience.Entry);
                        lock (_gate)
                        {
                            _blockedObjects.Add(new BlockedObject(Guid.Empty, name, DateTimeOffset.UtcNow));
                        }

                        _ = ResolveBlockedObjectsAsync(token);
                    }

                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    ActionFailed?.Invoke("experience", exception);
                    await DelayQuietlyAsync(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Names the blocked attachments: the first temporary attachment in the region's attachment list whose name
        /// matches an unresolved entry is blocked and cleared (RlvHandler::getAttachmentResourcesCoro). The attach can
        /// arrive before the object does, so the list is read a few times.
        /// </summary>
        private async Task ResolveBlockedObjectsAsync(CancellationToken token)
        {
            try
            {
                for (var attempt = 0; attempt < 5 && HasUnresolvedBlockedObject(); attempt++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt == 0 ? 1 : 3), token).ConfigureAwait(false);
                    var session = _client.GetActiveSessionOrNull();
                    if (session is null)
                    {
                        return;
                    }

                    var resources = await _client.Appearance.GetAttachmentResourcesAsync(token).ConfigureAwait(false);
                    foreach (var resource in resources.Attachments.SelectMany(entry => entry.Objects))
                    {
                        if (IsResolvableTemporaryAttachment(session, resource.Id) == false || TryResolveBlockedObject(resource.Id, resource.Name) == false)
                        {
                            continue;
                        }

                        await ProcessCommandAsync("@clear", resource.Id, resource.Name, token).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                ActionFailed?.Invoke("experience", exception);
            }
        }

        /// <summary>
        /// An object not yet seen may still be the attachment; a seen one must be the avatar's own temporary attachment
        /// (its attachment item id is its own id) not already blocked.
        /// </summary>
        private bool IsResolvableTemporaryAttachment(ClientSession session, Guid id)
        {
            lock (_gate)
            {
                if (_blockedObjects.Any(blocked => blocked.Id == id))
                {
                    return false;
                }
            }

            if (session.Objects.TryGetObserved(id, out var observed) == false)
            {
                return true;
            }

            return observed.ParentLocalId != 0 && observed.ParentLocalId == session.SelfAvatarLocalId && observed.AttachmentItemId == id;
        }

        private bool TryResolveBlockedObject(Guid id, string name)
        {
            lock (_gate)
            {
                var index = _blockedObjects.FindIndex(blocked => blocked.Id == Guid.Empty && blocked.Name == name);
                if (index < 0)
                {
                    return false;
                }

                _blockedObjects[index] = _blockedObjects[index] with { Id = id };
                return true;
            }
        }

        private bool HasUnresolvedBlockedObject()
        {
            lock (_gate)
            {
                return _blockedObjects.Any(blocked => blocked.Id == Guid.Empty);
            }
        }

        /// <summary>A blocked attachment that detached is forgotten, and so is an entry never matched in five minutes.</summary>
        private void ForgetBlockedObjects(IEnumerable<Guid> detached)
        {
            var gone = detached.ToHashSet();
            var expired = DateTimeOffset.UtcNow - UnresolvedBlockTimeout;
            lock (_gate)
            {
                _blockedObjects.RemoveAll(blocked => gone.Contains(blocked.Id) || (blocked.Id == Guid.Empty && blocked.At < expired));
            }
        }

        /// <summary>Records a blocked object directly, as a resolved experience attachment would be.</summary>
        internal void BlockObject(Guid id, string name)
        {
            lock (_gate)
            {
                _blockedObjects.Add(new BlockedObject(id, name, DateTimeOffset.UtcNow));
            }
        }

        private static int? ReadPermission(LlsdXml.Value entry)
        {
            if (entry is not LlsdXml.Map map || map.Entries.TryGetValue("Permission", out var value) == false)
            {
                return null;
            }

            return value switch
            {
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<long> number => (int)number.Data,
                LlsdXml.Scalar<string> text when int.TryParse(text.Data, out var parsed) => parsed,
                _ => null,
            };
        }

        private static string ReadObjectName(LlsdXml.Value entry)
        {
            return entry is LlsdXml.Map map && map.Entries.TryGetValue("ObjectName", out var value) && value is LlsdXml.Scalar<string> text
                ? text.Data
                : string.Empty;
        }
    }
}
