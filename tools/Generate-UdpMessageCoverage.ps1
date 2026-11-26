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
    'ObjectUpdate' = 'Reads avatar and volume identity, parent, and full-precision position for scene subscriptions.'
    'ObjectUpdateCompressed' = 'Reads volume identity, parent, position, and attachment information.'
    'ImprovedTerseObjectUpdate' = 'Reads position deltas for known avatars and volume objects.'
    'KillObject' = 'Retires tracked scene identities and attachment objects.'
    'RemoveInventoryItem' = 'Publishes personal inventory removal notifications; not used to delete items.'
    'AvatarAnimation' = 'Tracks self animation snapshots and attachment animation sources; it is not a general avatar animation API.'
    'UpdateCreateInventoryItem' = 'Reads only inventory-copy callback data required to confirm a requested copy.'
    'BulkUpdateInventory' = 'Reads only inventory-copy callback data required to confirm a requested copy.'
    'ChatFromViewer' = 'Sends channel-zero whisper, say, and shout only.'
    'ChatFromSimulator' = 'Publishes audible nearby chat; typing and not-audible traffic are filtered.'
    'AlertMessage' = 'Recognized for diagnostics but its text and actions are not exposed.'
    'AgentAlertMessage' = 'Recognized for diagnostics but its text and actions are not exposed.'
    'RegionHandshake' = 'Reads the simulator name and fields required for startup and server-side appearance support.'
    'AvatarAppearance' = 'Reads only matching self COF-version confirmation.'
    'KickUser' = 'Recognized for diagnostics but no typed reason/event is exposed.'
    'ImprovedInstantMessage' = 'Direct IM and typing, conference and group text, group invites and notices, inventory and online friendship offers, object and DND events, and teleport request, offer, and decline. See protocol notes for unsupported dialogs and live evidence.'
    'StartLure' = 'Sends a single-target normal teleport lure; teleport acceptance and region handoff are not implemented.'
    'RetrieveInstantMessages' = 'Explicit legacy UDP request; no HTTP inbox retrieval or completion signal.'
    'AcceptFriendship' = 'Responds to a pending online offer; no offline capability or friends-list readback.'
    'DeclineFriendship' = 'Responds to a pending online offer; no offline capability support.'
    'AgentDataUpdate' = 'Reads only active-group confirmation.'
    'RezMultipleAttachmentsFromInv' = 'Queues current-outfit attachment rezzing without attachment-point selection or object confirmation.'
}

$missingNotes = @{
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
