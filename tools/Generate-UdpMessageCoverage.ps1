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
    'MoveInventoryItem' = 'Moves, trashes, and restores personal items with AIS readback.'
    'ObjectDetach' = 'Detaches a known local attachment object.'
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
}

$partial = @{
    'CloseCircuit' = 'The transport validates the empty control body; the session otherwise treats socket closure as local teardown.'
    'AgentUpdate' = 'Implements headless movement, camera vectors, control flags, and FINISH_ANIM, not every viewer control/state field.'
    'AgentAnimation' = 'Sends animation-stop requests used by jump and removed-attachment cleanup; general animation start/playback is absent.'
    'ObjectUpdate' = 'Reads only self-avatar transforms and attachment identity/parent information.'
    'ObjectUpdateCompressed' = 'Reads only attachment identity/parent information.'
    'ImprovedTerseObjectUpdate' = 'Reads only the tracked self-avatar region-local position.'
    'KillObject' = 'Uses killed local IDs only to retire tracked attachment objects.'
    'AvatarAnimation' = 'Tracks self animation snapshots and attachment animation sources; it is not a general avatar animation API.'
    'UpdateCreateInventoryItem' = 'Reads only inventory-copy callback data required to confirm a requested copy.'
    'BulkUpdateInventory' = 'Reads only inventory-copy callback data required to confirm a requested copy.'
    'ChatFromViewer' = 'Sends channel-zero whisper, say, and shout only.'
    'ChatFromSimulator' = 'Publishes audible nearby chat; typing and not-audible traffic are filtered.'
    'AlertMessage' = 'Recognized for diagnostics but its text and actions are not exposed.'
    'AgentAlertMessage' = 'Recognized for diagnostics but its text and actions are not exposed.'
    'RegionHandshake' = 'Reads only fields required for startup and server-side appearance support.'
    'AvatarAppearance' = 'Reads only matching self COF-version confirmation.'
    'KickUser' = 'Recognized for diagnostics but no typed reason/event is exposed.'
    'ImprovedInstantMessage' = 'Implements direct IM, conference/group text, group invitations, and live and requested text notices; many dialog values remain unsupported.'
    'AgentDataUpdate' = 'Reads only active-group confirmation.'
    'RezMultipleAttachmentsFromInv' = 'Queues current-outfit attachment rezzing without attachment-point selection or object confirmation.'
}

$missingNotes = @{
    'AgentGroupDataUpdate' = 'Deprecated UDP form not handled; membership updates are handled through EventQueueGet.'
    'AgentDropGroup' = 'Deprecated UDP form not handled; membership removal is handled through EventQueueGet.'
    'GroupMembersRequest' = 'Roster reads use the GroupMemberData capability instead of the legacy UDP request.'
    'GroupMembersReply' = 'Roster reads use the GroupMemberData capability instead of the legacy UDP reply.'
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
        Trust = $match.Groups['Trust'].Value
        Encoding = $match.Groups['Encoding'].Value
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

$viewerReferences = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
$sourceExtensions = [System.Collections.Generic.HashSet[string]]::new([string[]] @('.c', '.cc', '.cpp', '.cxx', '.h', '.hpp', '.inl'), [System.StringComparer]::OrdinalIgnoreCase)
foreach ($file in [System.IO.Directory]::EnumerateFiles($indraPath, '*', [System.IO.SearchOption]::AllDirectories))
{
    if ($sourceExtensions.Contains([System.IO.Path]::GetExtension($file)) -eq $false)
    {
        continue
    }

    if ([System.IO.Path]::GetFileNameWithoutExtension($file) -eq 'message_prehash')
    {
        continue
    }

    $text = [System.IO.File]::ReadAllText($file)
    foreach ($match in [regex]::Matches($text, '_PREHASH_(?<Name>[A-Za-z][A-Za-z0-9_]*)|\b(?:newMessage|setHandlerFunc)\s*\(\s*"(?<Name>[A-Za-z][A-Za-z0-9_]*)"'))
    {
        $name = $match.Groups['Name'].Value
        if ($knownNames.Contains($name) -eq $true)
        {
            [void] $viewerReferences.Add($name)
        }
    }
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

    [pscustomobject] @{
        Name = $message.Name
        Frequency = $message.Frequency
        WireId = Get-WireId -Frequency $message.Frequency -Number $message.Number
        Trust = $message.Trust
        Encoding = $message.Encoding
        Lifecycle = $message.Lifecycle
        ViewerReference = $viewerReferences.Contains($message.Name)
        Status = $status
        Notes = $notes
    }
}

$implementedCount = @($rows | Where-Object Status -eq 'Implemented').Count
$partialCount = @($rows | Where-Object Status -eq 'Partial').Count
$missingCount = @($rows | Where-Object Status -eq 'Not implemented').Count
$referencedCount = @($rows | Where-Object ViewerReference -eq $true).Count
$referencedMissingCount = @($rows | Where-Object { $_.ViewerReference -eq $true -and $_.Status -eq 'Not implemented' }).Count

$builder = [System.Text.StringBuilder]::new()
[void] $builder.AppendLine('# LLUDP message coverage')
[void] $builder.AppendLine()
[void] $builder.AppendLine('This file tracks LibFopSLop against the official viewer''s `scripts/messages/message_template.msg`. It is generated by `tools/Generate-UdpMessageCoverage.ps1`; edit the reviewed status maps in that script, not the table by hand.')
[void] $builder.AppendLine()
[void] $builder.AppendLine('## Scope and interpretation')
[void] $builder.AppendLine()
[void] $builder.AppendLine('- The table contains every message in the template, including legacy, test, simulator-to-simulator, and UDP-blacklisted entries. Template presence does not prove that the current viewer sends or receives it.')
[void] $builder.AppendLine('- **Viewer reference** means the message has a `_PREHASH_<name>` reference outside `message_prehash.*`, or a matching literal in a `newMessage` or `setHandlerFunc` call. It does not prove the path is reachable or observed on the live grid. A `No` can still represent server-side, simulator-internal, legacy, or other string-based use.')
[void] $builder.AppendLine('- **Implemented** means LibFopSLop has message-specific end-to-end behavior for its supported headless feature. **Partial** means only selected fields, directions, dialogs, or side effects are handled. **Not implemented** means no message-specific behavior exists; generic framing may still decode and safely ignore the datagram.')
[void] $builder.AppendLine('- The Not implemented count is a protocol inventory, not a backlog. It includes rendering-only, simulator-internal, obsolete, and otherwise irrelevant messages that a headless viewer should not implement.')
[void] $builder.AppendLine('- HTTP login, capabilities, AISv3, and event-queue messages are not LLUDP template packets and are tracked in `protocol-notes.md`, not this table.')
[void] $builder.AppendLine('- Rendering-only viewer behavior is intentionally outside the headless client''s scope. Appearance and object packets are marked only for the non-rendering state that LibFopSLop consumes.')
[void] $builder.AppendLine()
[void] $builder.AppendLine('## Snapshot')
[void] $builder.AppendLine()
[void] $builder.AppendLine('- Viewer revision: `8d33f67151`')
[void] $builder.AppendLine("- Template messages: **$($rows.Count)**")
[void] $builder.AppendLine("- Referenced by viewer source: **$referencedCount**")
[void] $builder.AppendLine("- Implemented: **$implementedCount**")
[void] $builder.AppendLine("- Partial: **$partialCount**")
[void] $builder.AppendLine("- Not implemented: **$missingCount**")
[void] $builder.AppendLine("- Viewer-referenced and not implemented: **$referencedMissingCount**")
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
[void] $builder.AppendLine('## Coverage matrix')
[void] $builder.AppendLine()
[void] $builder.AppendLine('| Message | Frequency | Wire ID | Viewer reference | Status | Notes |')
[void] $builder.AppendLine('|---|---:|---:|:---:|---|---|')
foreach ($row in $rows)
{
    $viewerReference = if ($row.ViewerReference) { 'Yes' } else { 'No' }
    $metadata = @($row.Trust, $row.Encoding)
    if ($row.Lifecycle)
    {
        $metadata += $row.Lifecycle
    }

    $notes = $row.Notes
    if ([string]::IsNullOrEmpty($notes))
    {
        $notes = $metadata -join '; '
    }
    else
    {
        $notes = "$notes $($metadata -join '; ')."
    }

    [void] $builder.AppendLine("| ``$($row.Name)`` | $($row.Frequency) | ``$($row.WireId)`` | $viewerReference | $($row.Status) | $notes |")
}

$outputDirectory = [System.IO.Path]::GetDirectoryName([System.IO.Path]::GetFullPath($OutputPath))
[System.IO.Directory]::CreateDirectory($outputDirectory) | Out-Null
[System.IO.File]::WriteAllText([System.IO.Path]::GetFullPath($OutputPath), $builder.ToString(), [System.Text.UTF8Encoding]::new($false))

Write-Output "Wrote $($rows.Count) messages to '$([System.IO.Path]::GetFullPath($OutputPath))'."
