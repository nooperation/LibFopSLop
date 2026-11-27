param(
    [Parameter(Mandatory = $false)]
    [string] $ViewerRoot = 'D:\libs\viewer',

    [Parameter(Mandatory = $false)]
    [string] $OutputPath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($OutputPath) -eq $true)
{
    $OutputPath = Join-Path $PSScriptRoot '..\docs\udp-message-coverage.md'
}

$templatePath = Join-Path $ViewerRoot 'scripts\messages\message_template.msg'
$indraPath = Join-Path $ViewerRoot 'indra'

if ((Test-Path -LiteralPath $templatePath -PathType Leaf) -eq $false)
{
    throw "The viewer message template was not found at '$templatePath'."
}

if ((Test-Path -LiteralPath $indraPath -PathType Container) -eq $false)
{
    throw "The viewer source directory was not found at '$indraPath'."
}

$viewerRevision = 'not available'
if ((Test-Path -LiteralPath (Join-Path $ViewerRoot '.git')) -and (Get-Command git -ErrorAction SilentlyContinue))
{
    $viewerRevision = & git --no-pager -C $ViewerRoot rev-parse --short=10 HEAD
    if ($LASTEXITCODE -ne 0)
    {
        throw "Could not determine the viewer revision at '$ViewerRoot'."
    }
}

$implemented = @{
    'PacketAck' = 'Explicit and appended ACK handling, retry completion, and bounded ACK batching.'
    'StartPingCheck' = 'Responds with CompletePingCheck and sends idle probes.'
    'CompletePingCheck' = 'Correlates replies to idle probes.'
    'UseCircuitCode' = 'Opens the initial simulator circuit and waits for its ACK.'
    'RegionHandshakeReply' = 'Replies with the supported self-appearance and empty-cache flags.'
    'CompleteAgentMovement' = 'Requests initial region entry after circuit confirmation.'
    'AgentMovementComplete' = 'Validates the initial agent, session, and region before readiness.'
    'AgentThrottle' = 'Sends the headless client throttle profile after entry.'
    'AgentHeightWidth' = 'Sends the virtual viewport dimensions after entry.'
    'SetAlwaysRun' = 'Toggles simulator walk/run state.'
    'LogoutRequest' = 'Starts bounded orderly logout.'
    'LogoutReply' = 'Validates peer-confirmed logout and flushes ACKs.'
    'CopyInventoryItem' = 'Copies personal or Library items and correlates the callback.'
    'CreateInventoryItem' = 'Creates personal LSL scripts and plain notecards with correlated simulator callback and owned AIS readback.'
    'ScriptControlChange' = 'Publishes immutable raw script-control takeover/release deltas.'
    'ForceScriptControlRelease' = 'Requests ordinary personal release of all script-held controls; does not infer release from ACK.'
    'TeleportLocationRequest' = 'Requests a same-region teleport with own-agent local arrival confirmation.'
    'TeleportLocal' = 'Validates local arrival and updates position, heading and flight before a reliable camera update.'
    'TeleportFailed' = 'Rejects a pending same-region teleport on an own-agent failure reply.'
    'MoveInventoryItem' = 'Moves, trashes, and restores personal items with AIS readback.'
    'ObjectDetach' = 'Detaches a known local attachment object.'
    'ObjectDelete' = 'Deletes a freshly confirmed owned root with Force false; waits for simulator scene removal.'
    'ObjectName' = 'Changes an owned modifiable object name and verifies properties readback.'
    'ObjectDescription' = 'Changes an owned modifiable object description and verifies properties readback.'
    'ObjectSelect' = 'Selects an observed local object for UUID-correlated property reads.'
    'ObjectDeselect' = 'Releases selection after properties retrieval or bounded failure cleanup.'
    'ObjectProperties' = 'Reads all property fields, including permission/sale data, inventory serial, names, and binary texture UUIDs.'
    'RequestMultipleObjects' = 'Requests full state for an observed local object with cache-miss type zero; waits for UUID-matched full/compressed state.'
    'ObjectMaterial' = 'Changes an owned modifiable root legacy physical material with full-state readback and preservation of opaque upper material-byte flags.'
    'ObjectClickAction' = 'Edits owned modifiable root click-action metadata with fresh local identity and matching world-state readback; Buy requires existing sale state. Does not execute the action.'
    'MoveTaskInventory' = 'Copies one owned copyable task item into ordinary personal inventory, requiring new-item notification/readback and unchanged source. No-copy moves, non-owned items and attachment/child sources are excluded.'
    'ObjectPermissions' = 'Changes supported group/everyone/next-owner bits on an owned root with Override false, rights/policy validation and exact affected-mask properties readback.'
    'AgentAlertMessage' = 'Publishes validated recipient-specific modal/text simulator alerts.'
    'AlertMessage' = 'Publishes text and structured notification fields with optional addressed-agent validation.'
    'ActivateGestures' = 'Queues activation for a gesture added to the current outfit.'
    'DeactivateGestures' = 'Queues deactivation for a gesture removed from the current outfit.'
    'DetachAttachmentIntoInv' = 'Falls back to inventory-item detach when no local object ID is known.'
    'AgentDataUpdateRequest' = 'Requests active-group data.'
    'ActivateGroup' = 'Selects the active group.'
    'GroupRoleDataRequest' = 'Requests group roles with request correlation.'
    'GroupRoleDataReply' = 'Reads paged role replies and completes at the reported total.'
    'GroupTitlesRequest' = 'Requests available group titles.'
    'GroupTitlesReply' = 'Reads request-correlated title replies.'
    'LeaveGroupRequest' = 'Requests leaving a group.'
    'LeaveGroupReply' = 'Validates and reports the leave result.'
    'InviteGroupRequest' = 'Sends free group invitations with an optional role.'
    'GroupProfileRequest' = 'Requests the profile for an existing group.'
    'GroupProfileReply' = 'Reads settings, counts, powers, founder, and the owner role.'
    'GroupRoleMembersRequest' = 'Requests role-to-member assignments with a request ID.'
    'GroupRoleMembersReply' = 'Collects distinct assignments to the reported total.'
    'GroupRoleChanges' = 'Adds or removes one member in a specified role.'
    'GroupRoleUpdate' = 'Creates, edits, and deletes custom roles; creation returns the actual server role ID.'
    'GroupTitleUpdate' = 'Selects a title by role ID; read GroupTitlesReply to verify.'
    'EjectGroupMemberRequest' = 'Requests ejection of one other group member.'
    'EjectGroupMemberReply' = 'Matches the group and requesting agent and reports success or rejection.'
    'UpdateGroupInfo' = 'Queues group settings replacement; verified offline only.'
    'GroupNoticesListRequest' = 'Requests stored group notice history.'
    'GroupNoticesListReply' = 'Publishes typed pages; the protocol supplies no final-page marker.'
    'GroupNoticeRequest' = 'Requests an individual stored notice by UUID.'
    'GetScriptRunning' = 'Requests running/compiler state for an owned task script and waits for a matching EventQueueGet ScriptRunningReply; deprecated UDP reply is not implemented.'
    'SetScriptRunning' = 'Sets owned modifiable task-script running state and confirms a matching event-queue state readback; ACK alone is insufficient.'
    'ScriptReset' = 'Queues a reset request for an owned modifiable task script; no protocol reset-completion reply exists and execution must be observed separately.'
    'RemoveTaskInventory' = 'Removes one item from an owned modifiable object and confirms absence through full RequestTaskInventory capability readback; no personal Trash mutation or ACK-only completion.'
}

$partial = @{
    'MoneyBalanceRequest' = 'Read-only own-agent balance query using the viewer null transaction ID; serialized, actor-bound pre-send snapshot and newer pure reply required. No uniquely correlated transaction or transfers.'
    'MoneyBalanceReply' = 'Typed own-agent currency/land-credit updates and optional raw transaction metadata, with stale rejection and redacted diagnostics. No payment workflow, transaction history or purchase notifications.'
    'RevokePermissions' = 'Queues object-scoped revocation of the authenticated avatar animation/override grants only; rejects server-unsupported bits. Script mask readback proves revocation, not ACK. No combined region-wide stop/reset/stand workflow.'
    'ScriptDialog' = 'Typed explicit button/text-box prompts, optional owner metadata, local muting and bounded lifetime state. No rendering or external-content opening.'
    'ScriptDialogReply' = 'Reliable zero-code-eligible original button label/index or explicit UTF-8 text, including empty submission; local Ignore sends nothing. Script listen observation proves delivery.'
    'ScriptQuestion' = 'Typed explicit consent prompts with optional experience metadata, stale/replaced request protection and bounded lifetime state. No automatic grants or experience/estate/land workflows.'
    'ScriptAnswerYes' = 'Reliable unencoded explicit ordinary permission subset or zero denial; experience-associated grants rejected. Queueing/ACK is not script-confirmed consent.'
    'MapNameRequest' = 'Requests ordinary named-region metadata with layer 2, estate 0 and Godlike false; exact-name lookup with matched reply, no full prefix-search aggregation.'
    'MapBlockReply' = 'Reads typed immutable region rows, grid handles and raw metadata; handles named null terminators and exact-name confirmation. No map rendering/items or globally ordered cache.'
    'TransferRequest' = 'Requests owned copy/modify task-script source through inventory authorization on asset channel 2/source 3; no arbitrary file, personal-inventory, or estate transfers.'
    'TransferInfo' = 'Validates matching inventory-transfer context, resolved source asset and bounded size; only task-script source receiver is exposed.'
    'TransferPacket' = 'Reassembles bounded task-script bytes with out-of-order/duplicate handling and requires exact size plus Done status; no general push/file transfer.'
    'TransferAbort' = 'Handles matching source abort and queues reliable receiver abort on failed/canceled task-script downloads.'
    'AgentRequestSit' = 'Requests a fresh observed root seat with explicit local offset; requires matching approval and self-parenting. Compound/moving seats and full navigation are absent.'
    'AvatarSitResponse' = 'Reads all typed sit/camera fields, handles already-seated AutoPilot replies, and confirms self-parenting. Headless camera directives are not applied.'
    'AgentSit' = 'Sends reliable unencoded sit confirmation only after observed approach arrival when not already seated; ordering is offline-verified, with no live approach claim.'
    'ObjectGrab' = 'Queues the viewer menu-touch start with zero drag offset and explicit unknown-pick fields; unreliable as in the viewer. Drag/grab interactions are not implemented.'
    'ObjectDeGrab' = 'Queues the unencoded unreliable menu-touch end in the same actor turn as its start; response must be observed separately. Interactive drag release is not implemented.'
    'RezScript' = 'Creates default LSL scripts or copies owned copyable modifiable personal scripts into owned world roots; verifies task metadata/source/runtime and retained personal originals. Templates and destructive no-copy drops are excluded.'
    'CloseCircuit' = 'The transport validates the empty control body; the session otherwise treats socket closure as local teardown.'
    'AgentUpdate' = 'Implements headless movement, camera vectors, control flags, and FINISH_ANIM, not every viewer control/state field.'
    'AgentAnimation' = 'Starts/stops one animation with self signaled-state confirmation; preserves jump and removed-attachment cleanup. No batch control, arbitrary duration handling, or override reset.'
    'ObjectAdd' = 'Creates cube/cylinder/sphere/torus volumes with surface-point or simulator-raycast placement and confirms selected creation plus ownership; advanced primitive/mesh shapes are absent.'
    'DeRezObject' = 'Owned copyable world-root take-copy to ordinary personal inventory only. Requires a new matching item and world retention; no destructive take, return, task save, attachment, or god destinations.'
    'DeRezAck' = 'Matching transaction failures reject pending take-copy. Success is not inventory creation confirmation; actual new item and AIS readback are required.'
    'RezObject' = 'Rezzes owned copyable personal single-root inventory objects with viewer ray/metadata fields and original retention. Requires selected world-root/property readback; excludes no-copy, coalesced, Library/Trash/task/notecard sources.'
    'UpdateTaskInventory' = 'Edits owned modifiable task-item name/description using item key 0 and preserved wire metadata, confirmed by fresh inventory. No insertions/transfers, asset-key updates, group authority or permission edits.'
    'MultipleObjectUpdate' = 'Edits owned modifiable root position/rotation/scale with full-state confirmation; uniform scaling and rotation use separate packets. Child-part workflows are absent.'
    'ObjectFlagUpdate' = 'Edits owned root behavior flags or ExtraPhysics shape/density/friction/restitution/gravity, preserving omitted state and confirming peer readback; child/attachment changes are excluded.'
    'ObjectShape' = 'Converts owned modifiable roots between four exact primitive presets with full-state confirmation; custom and sculpted/mesh shapes are excluded.'
    'ObjectLink' = 'Links up to 254 owned modifiable roots with root-first framing and requested-part parent readback; larger batching is absent.'
    'ObjectDelink' = 'Extracts specified owned modifiable parts and confirms unparented state; unknown parents/attachments and advanced physics-shape normalization are excluded.'
    'ObjectUpdate' = 'Reads avatar/volume identity, parent, position, scale/rotation/flags/material, exact supported primitive presets, and attachments; surfaces and custom shape APIs are absent.'
    'ObjectUpdateCompressed' = 'Reads volume identity, parent, position, scale/rotation/flags/material, packed primitive presets, and attachments.'
    'ImprovedTerseObjectUpdate' = 'Reads position deltas for known avatars/volumes and packed XYZW volume rotation; merges full metadata without rolling back newer terse transforms.'
    'KillObject' = 'Retires tracked scene identities and attachments, publishes object removal, and completes pending owned-root removal waits.'
    'RemoveInventoryItem' = 'Publishes personal inventory removal notifications; not used to delete items.'
    'AvatarAnimation' = 'Publishes immutable self/peer signaled snapshots with per-avatar packet ordering, bounded tracking, and available sources; preserves self jump/attachment handling. No rendering.'
    'UpdateCreateInventoryItem' = 'Reads own-agent creation/copy rows, transaction and optional asset identity for personal item callbacks, owned-world take-copy and task-item copies; verifies inventory state. Not a full inventory sync engine.'
    'BulkUpdateInventory' = 'Reads own-agent inventory creation/copy rows, transaction and optional asset identity for callbacks and owned-world take-copy; verifies actual inventory state. Not a full inventory sync engine.'
    'ChatFromViewer' = 'Sends channel-zero whisper, say, and shout only.'
    'ChatFromSimulator' = 'Publishes audible nearby chat; typing and not-audible traffic are filtered.'
    'RegionHandshake' = 'Reads the simulator name and fields required for startup and server-side appearance support.'
    'AvatarAppearance' = 'Reads only matching self COF-version confirmation.'
    'KickUser' = 'Recognized for diagnostics but no typed reason/event is exposed.'
    'ImprovedInstantMessage' = 'Direct IM and typing, conference and group text, group invites and notices, inventory and online friendship offers, object and DND events, and teleport request, offer, and decline. Resident inventory decisions act on delivered copies, not legacy reply IMs. See protocol notes for limits and live evidence.'
    'StartLure' = 'Sends a single-target normal teleport lure; teleport acceptance and region handoff are not implemented.'
    'RetrieveInstantMessages' = 'Explicit legacy UDP request; no HTTP inbox retrieval or completion signal.'
    'AcceptFriendship' = 'Responds to a pending online offer; no offline capability or friends-list readback.'
    'DeclineFriendship' = 'Responds to a pending online offer; no offline capability support.'
    'AgentDataUpdate' = 'Reads only active-group confirmation.'
    'RezMultipleAttachmentsFromInv' = 'Queues current-outfit attachment rezzing without attachment-point selection or object confirmation.'
}

$missingNotes = @{
    'ScriptRunningReply' = 'Deprecated UDP form not handled; typed running/compiler state replies are handled through EventQueueGet.'
    'AgentGroupDataUpdate' = 'Deprecated UDP form not handled; membership updates are handled through EventQueueGet.'
    'AgentDropGroup' = 'Deprecated UDP form not handled; membership removal is handled through EventQueueGet.'
    'GroupMembersRequest' = 'Roster reads use the GroupMemberData capability instead of the legacy UDP request.'
    'GroupMembersReply' = 'Roster reads use the GroupMemberData capability instead of the legacy UDP reply.'
    'GameControlInput' = 'The viewer sends GameControlData; mentions of GameControlInput in viewer UI comments are not packet sends.'
    'SendPostcard' = 'The viewer uses the SendPostcard HTTP capability, not this LLUDP message.'
}

$messagePattern = '^\s{4}(?<Name>[A-Za-z][A-Za-z0-9_]*)\s+(?<Frequency>Fixed|High|Medium|Low)\s+(?<Number>[^\s]+)\s+(?<Trust>Trusted|NotTrusted)\s+(?<Encoding>Zerocoded|Unencoded)(?:\s+(?<Lifecycle>UDPBlackListed|UDPDeprecated|Deprecated))?\s*$'
$messages = foreach ($line in [System.IO.File]::ReadLines($templatePath))
{
    $match = [regex]::Match($line, $messagePattern)
    if ($match.Success -eq $false)
    {
        continue
    }

    [pscustomobject] @{
        Name = $match.Groups['Name'].Value
        Frequency = $match.Groups['Frequency'].Value
        Number = $match.Groups['Number'].Value
        Lifecycle = $match.Groups['Lifecycle'].Value
    }
}

if ($messages.Count -eq 0)
{
    throw "No messages were parsed from '$templatePath'."
}

$knownNames = [System.Collections.Generic.HashSet[string]]::new([string[]] $messages.Name, [System.StringComparer]::Ordinal)
$reviewedNames = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
foreach ($name in @($implemented.Keys) + @($partial.Keys))
{
    if ($knownNames.Contains($name) -eq $false)
    {
        throw "The status map contains '$name', which is not in the viewer message template."
    }

    if ($reviewedNames.Add($name) -eq $false)
    {
        throw "The status map contains duplicate coverage for '$name'."
    }
}

$packetPath = Join-Path $PSScriptRoot '..\LibFopSLop.Protocol\Wire\Packet.cs'
$packetSource = [System.IO.File]::ReadAllText($packetPath)
$enumMatch = [regex]::Match($packetSource, 'public\s+enum\s+MessageId\s*:\s*uint\s*\{(?<Body>.*?)\}', [System.Text.RegularExpressions.RegexOptions]::Singleline)
if ($enumMatch.Success -eq $false)
{
    throw "The MessageId enum could not be read from '$packetPath'."
}

$enumNames = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
foreach ($match in [regex]::Matches($enumMatch.Groups['Body'].Value, '(?m)^\s*(?<Name>[A-Za-z][A-Za-z0-9_]*)\s*='))
{
    [void] $enumNames.Add($match.Groups['Name'].Value)
}

foreach ($name in $enumNames)
{
    if ($reviewedNames.Contains($name) -eq $false)
    {
        throw "MessageId '$name' does not have a reviewed Implemented or Partial status."
    }
}

foreach ($name in $reviewedNames)
{
    if ($enumNames.Contains($name) -eq $false)
    {
        throw "The reviewed status for '$name' has no matching MessageId enum member."
    }
}

$viewerSends = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
$viewerReceives = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
$viewerHttp = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
$commentOrLiteral = [regex] '//[^\r\n]*|/\*[\s\S]*?\*/|"(?:\\[\s\S]|[^"\\])*"|''(?:\\[\s\S]|[^''\\\r\n])*'''
$messageArgument = '(?:_PREHASH_(?<Name>[A-Za-z][A-Za-z0-9_]*)|"(?<Name>[A-Za-z][A-Za-z0-9_]*)")'
$sendCall = [regex] ('\b(?:newMessage(?:Fast)?\s*\(\s*(?:[\w.>\-]+\s*\?\s*)?|sendListToRegions\s*\(\s*(?:\w+\s*,\s*)?)' + $messageArgument + '(?:\s*:\s*' + $messageArgument + ')?\s*[,)]')
$receiveCall = [regex] ('\bsetHandlerFunc(?:Thrd)?(?:Fast)?(?:\s*\(\s*|\s*,\s*_1\s*,\s*)' + $messageArgument + '\s*,\s*&?(?<Handler>[\w:]+)\b')
$httpRegistration = [regex] '"/message/(?<Name>[A-Za-z][A-Za-z0-9_]*)"\s*\)'
$sourceExtensions = [System.Collections.Generic.HashSet[string]]::new([string[]] @('.c', '.cc', '.cpp', '.cxx', '.h', '.hpp', '.inl'), [System.StringComparer]::OrdinalIgnoreCase)
foreach ($file in [System.IO.Directory]::EnumerateFiles($indraPath, '*', [System.IO.SearchOption]::AllDirectories))
{
    if ($sourceExtensions.Contains([System.IO.Path]::GetExtension($file)) -eq $false -or $file -match '[\\/](tests?|test_apps|integration_tests|llgtest)[\\/]')
    {
        continue
    }

    if ([System.IO.Path]::GetFileNameWithoutExtension($file) -eq 'message_prehash')
    {
        continue
    }

    $text = $commentOrLiteral.Replace([System.IO.File]::ReadAllText($file), {
        param($token)
        if ($token.Value.StartsWith('/')) { return ' ' }
        return $token.Value
    })
    foreach ($match in $sendCall.Matches($text))
    {
        foreach ($name in $match.Groups['Name'].Captures)
        {
            [void] $viewerSends.Add($name.Value)
        }
    }

    foreach ($match in $receiveCall.Matches($text))
    {
        if ($match.Groups['Handler'].Value -notin @('NULL', 'nullptr', 'null_message_callback'))
        {
            [void] $viewerReceives.Add($match.Groups['Name'].Value)
        }
    }

    if ($file -match '[\\/]newview[\\/]')
    {
        foreach ($match in $httpRegistration.Matches($text))
        {
            [void] $viewerHttp.Add($match.Groups['Name'].Value)
        }
    }
}

# Indirect sends traced through LLCacheName::Impl::sendRequest and LLSelectMgr::sendGodlikeRequest.
foreach ($name in @('UUIDNameRequest', 'UUIDGroupNameRequest', 'GodlikeMessage', 'EstateOwnerMessage'))
{
    [void] $viewerSends.Add($name)
}

$sharedOnly = @{
    'AddCircuitCode' = 'Shared circuit registration; the template identifies the sender and recipient as servers.'
    'CreateTrustedCircuit' = 'Shared transport trust handshake requires a server shared secret.'
    'DenyTrustedCircuit' = 'Shared transport trust handshake requires a server shared secret.'
    'RequestTrustedCircuit' = 'Shared transport helper with no viewer call to establish bidirectional trust found.'
}

function Get-WireId
{
    param(
        [Parameter(Mandatory = $true)]
        [string] $Frequency,

        [Parameter(Mandatory = $true)]
        [string] $Number
    )

    $value = if ($Number.StartsWith('0x', [System.StringComparison]::OrdinalIgnoreCase))
    {
        [Convert]::ToUInt32($Number.Substring(2), 16)
    }
    else
    {
        [Convert]::ToUInt32($Number, 10)
    }

    switch ($Frequency)
    {
        'Fixed' { return ('0x{0:X8}' -f $value) }
        'High' { return ('0x{0:X2}' -f $value) }
        'Medium' { return ('0xFF{0:X2}' -f $value) }
        'Low' { return ('0xFFFF{0:X4}' -f $value) }
        default { throw "Unknown message frequency '$Frequency'." }
    }
}

$rows = foreach ($message in $messages)
{
    $status = 'Not implemented'
    $notes = ''
    if ($implemented.ContainsKey($message.Name) -eq $true)
    {
        $status = 'Implemented'
        $notes = $implemented[$message.Name]
    }
    elseif ($partial.ContainsKey($message.Name) -eq $true)
    {
        $status = 'Partial'
        $notes = $partial[$message.Name]
    }
    elseif ($missingNotes.ContainsKey($message.Name) -eq $true)
    {
        $notes = $missingNotes[$message.Name]
    }

    $evidence = @()
    if ($viewerSends.Contains($message.Name)) { $evidence += 'Send' }
    if ($viewerReceives.Contains($message.Name)) { $evidence += 'Handler' }
    if ($viewerHttp.Contains($message.Name)) { $evidence += 'HTTP handler' }
    $section = 'Viewer'
    if ($message.Lifecycle)
    {
        $section = 'Deprecated'
    }
    elseif ($sharedOnly.ContainsKey($message.Name) -or ($viewerSends.Contains($message.Name) -eq $false -and $viewerReceives.Contains($message.Name) -eq $false))
    {
        $section = 'Unverified'
        if ($sharedOnly.ContainsKey($message.Name))
        {
            $evidence = @('Shared transport only')
            $notes = $sharedOnly[$message.Name]
        }
    }

    if ($evidence.Count -eq 0)
    {
        $evidence = @('None found')
    }

    [pscustomobject] @{
        Name = $message.Name
        Frequency = $message.Frequency
        WireId = Get-WireId -Frequency $message.Frequency -Number $message.Number
        Lifecycle = $message.Lifecycle
        Evidence = $evidence -join ', '
        Section = $section
        Status = $status
        Notes = $notes
    }
}

$viewerRows = @($rows | Where-Object Section -eq 'Viewer')
$deprecatedRows = @($rows | Where-Object Section -eq 'Deprecated')
$unverifiedRows = @($rows | Where-Object Section -eq 'Unverified')
$implementedCount = @($viewerRows | Where-Object Status -eq 'Implemented').Count
$partialCount = @($viewerRows | Where-Object Status -eq 'Partial').Count
$missingCount = @($viewerRows | Where-Object Status -eq 'Not implemented').Count
$icons = @{
    'Implemented' = [string][char]0x2705
    'Partial' = [char]::ConvertFromUtf32(0x1F7E1)
    'Not implemented' = [string][char]0x274C
}

$builder = [System.Text.StringBuilder]::new()
[void] $builder.AppendLine('# LLUDP message coverage')
[void] $builder.AppendLine()
[void] $builder.AppendLine('This file tracks LibFopSLop against the official viewer''s `scripts/messages/message_template.msg`. It is generated by `tools/Generate-UdpMessageCoverage.ps1`; edit the reviewed status maps in that script, not the table by hand.')
[void] $builder.AppendLine()
[void] $builder.AppendLine('## Scope and interpretation')
[void] $builder.AppendLine()
[void] $builder.AppendLine('- Each template message appears in exactly one matrix. Explicit template deprecation or UDP blacklisting takes precedence over viewer evidence.')
[void] $builder.AppendLine('- **Viewer evidence** comes from production send construction or real handler registrations, including literal names and traced wrappers. The scan ignores comments, test directories, prehash declarations, and no-op registrations. HTTP registrations are listed separately from LLUDP evidence.')
[void] $builder.AppendLine('- This is a source inventory, not a runtime capture. Send and handler sites can be conditional, and the scan does not resolve all dynamic dispatch or build flags. No confirmed viewer path is not proof that no client or server ever uses the message.')
[void] $builder.AppendLine("- $($icons['Implemented']) **Implemented**: message-specific behavior for the supported headless feature. $($icons['Partial']) **Partial**: selected fields, directions, dialogs, or side effects. $($icons['Not implemented']) **Not implemented**: no message-specific behavior.")
[void] $builder.AppendLine('- HTTP login, capabilities, AISv3, and event-queue messages are not LLUDP template packets and are tracked in `protocol-notes.md`, not this table.')
[void] $builder.AppendLine('- Rendering-only viewer behavior is intentionally outside the headless client''s scope. Appearance and object packets are marked only for the non-rendering state that LibFopSLop consumes.')
[void] $builder.AppendLine()
[void] $builder.AppendLine('## Snapshot')
[void] $builder.AppendLine()
[void] $builder.AppendLine(('- Viewer checkout revision: `{0}`' -f $viewerRevision))
[void] $builder.AppendLine("- Template messages: **$($rows.Count)**")
[void] $builder.AppendLine("- [Viewer coverage](#viewer-coverage-matrix): **$($viewerRows.Count)** ($implementedCount implemented, $partialCount partial, $missingCount not implemented)")
[void] $builder.AppendLine("- [Deprecated or UDP-blacklisted](#deprecated-or-udp-blacklisted-coverage-matrix): **$($deprecatedRows.Count)**")
[void] $builder.AppendLine("- [No confirmed viewer LLUDP path](#no-confirmed-viewer-lludp-path-coverage-matrix): **$($unverifiedRows.Count)**")
[void] $builder.AppendLine()
[void] $builder.AppendLine('## Regeneration')
[void] $builder.AppendLine()
[void] $builder.AppendLine('The viewer checkout is documentation input only and is not required by the build or runtime:')
[void] $builder.AppendLine()
[void] $builder.AppendLine('```powershell')
[void] $builder.AppendLine('powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Generate-UdpMessageCoverage.ps1 -ViewerRoot D:\libs\viewer')
[void] $builder.AppendLine('```')
[void] $builder.AppendLine()
[void] $builder.AppendLine('The generator verifies that every `MessageId` enum member has an explicit Implemented or Partial review entry. Newly implemented packet behavior therefore requires updating the status map before regeneration succeeds.')
[void] $builder.AppendLine()
function Add-CoverageMatrix($title, $description, $sectionRows, [switch] $showLifecycle)
{
    [void] $builder.AppendLine("## $title")
    [void] $builder.AppendLine()
    [void] $builder.AppendLine($description)
    [void] $builder.AppendLine()
    if ($showLifecycle)
    {
        [void] $builder.AppendLine('| Message | Frequency | Wire ID | Lifecycle | Viewer evidence | Status | Notes |')
        [void] $builder.AppendLine('|---|---|---|---|---|---|---|')
    }
    else
    {
        [void] $builder.AppendLine('| Message | Frequency | Wire ID | Viewer evidence | Status | Notes |')
        [void] $builder.AppendLine('|---|---|---|---|---|---|')
    }

    foreach ($row in $sectionRows)
    {
        $lifecycle = if ($showLifecycle) { " $($row.Lifecycle) |" } else { '' }
        $status = "$($icons[$row.Status]) $($row.Status)"
        [void] $builder.AppendLine("| ``$($row.Name)`` | $($row.Frequency) | ``$($row.WireId)`` |$lifecycle $($row.Evidence) | $status | $($row.Notes) |")
    }

    [void] $builder.AppendLine()
}

Add-CoverageMatrix 'Viewer coverage matrix' 'The viewer has a send or receive path in source. This includes rendering and other features outside the headless backlog.' $viewerRows
Add-CoverageMatrix 'Deprecated or UDP-blacklisted coverage matrix' 'The template flags these messages even if a viewer handler still exists, for example when a message can arrive over HTTP.' $deprecatedRows -ShowLifecycle
Add-CoverageMatrix 'No confirmed viewer LLUDP path coverage matrix' 'No viewer LLUDP send or handler was confirmed. These entries can include server traffic, test messages, and unused or legacy definitions.' $unverifiedRows

$outputDirectory = [System.IO.Path]::GetDirectoryName([System.IO.Path]::GetFullPath($OutputPath))
[System.IO.Directory]::CreateDirectory($outputDirectory) | Out-Null
[System.IO.File]::WriteAllText([System.IO.Path]::GetFullPath($OutputPath), $builder.ToString().TrimEnd() + [Environment]::NewLine, [System.Text.UTF8Encoding]::new($false))

Write-Output "Wrote $($rows.Count) messages to '$([System.IO.Path]::GetFullPath($OutputPath))'."
