# Group UDP parity audit

Viewer root: `D:\libs\viewer`, revision `8d33f671515dbc14cc15b10038c5afe21be0a99d` (read-only).
Library root: `C:\Users\Nop\source\repos\LibFopSLop`. Paths below are repo-relative. The per-message
values in `docs/audit/groups.json` carry the implementable detail; this file records the trace and
the classification.

Scope: source-to-source trace of each listed LLUDP group message. For every row the viewer's actual
send construction or registered handler and applied state were checked; the template or prehash name
alone is not evidence. Rendering and UI-only effects are excluded. Protocol state, events, filtering,
optional blocks, validations and cleanup are included.

Counts: 38 messages audited. 25 are `Fully implemented.` and 13 are deficient. Of the 25 full rows,
5 are legacy, unused or not a real template and have no live viewer send or handler (they are
counted as full because parity is judged by viewer behavior, not by whether the library carries dead
code); the library therefore fully implements 20 of the 38 templates, partially implements 13, and
carries no code for the 5 legacy/unused/not-applicable rows.

| Message | Viewer path/symbol | Library path | Deficiencies or FULL |
|---|---|---|---|
| `AgentDataUpdateRequest` | `LLAgent::sendAgentDataUpdateRequest indra/newview/llagent.cpp:4736-4744`; startup call `indra/newview/llstartup.cpp:2270-2273`; refresh calls `indra/newview/llagent.cpp:3569,3645`, `indra/newview/llgroupmgr.cpp:1449,1480,1514` | `GroupsClient.RequestActiveAsync LibFopSLop.Client/GroupsClient.cs:258-261`; `ClientSession.QueueGroupCommandAsync LibFopSLop.Client/ClientSession.Groups.cs:252-258`; no automatic call site | Missing: never sent at startup or after drop/leave/eject membership changes. |
| `AgentDataUpdate` | Registration `indra/newview/llstartup.cpp:3048`; handler `LLAgent::processAgentDataUpdate indra/newview/llagent.cpp:3780-3812` | `SimMessages.Groups.cs:83-96 TryReadActiveGroup`; dispatch `LibFopSLop.Client/ClientSession.Groups.cs:327-335`; `ActiveGroupEvent LibFopSLop.Client/SecondLifeClient.Groups.cs:16` | Missing: GroupTitle, GroupPowers and GroupName are discarded; no active-group state/readback. |
| `AgentGroupDataUpdate` | UDP handler `indra/newview/llstartup.cpp:3049`, `LLAgent::processAgentGroupDataUpdate indra/newview/llagent.cpp:3673-3714`; HTTP node `indra/newview/llagent.cpp:3716-3777`; template UDPDeprecated `scripts/messages/message_template.msg:8506` | Event queue `LibFopSLop.Client/ClientSession.Conversations.cs:301-303`; `PublishGroupMembership LibFopSLop.Client/ClientSession.Groups.cs:383-406`; `GroupMembershipEvent LibFopSLop.Client/SecondLifeClient.Groups.cs:8` | Missing: powers, accept-notices, insignia, contribution and ListInProfile are dropped and no membership state is retained. The UDP form has no decoder; blocked by UDPDeprecated, EventQueueGet is the live replacement route. |
| `AgentDropGroup` | UDP handler `indra/newview/llstartup.cpp:3050`, `LLAgent::processAgentDropGroup indra/newview/llagent.cpp:3539-3579`; HTTP node `indra/newview/llagent.cpp:3581-3670`; template UDPDeprecated `scripts/messages/message_template.msg:8528` | Event queue `LibFopSLop.Client/ClientSession.Conversations.cs:304-305`; `PublishGroupMembershipEnded LibFopSLop.Client/ClientSession.Groups.cs:428-455`; `GroupMembershipEndedEvent LibFopSLop.Client/SecondLifeClient.Groups.cs:10` | Missing: no AgentDataUpdateRequest, no active-group clear, no membership-row removal; publishes for unknown groups. UDP form blocked; EventQueueGet is the live replacement route. |
| `ActivateGroup` | `LLGroupActions::activate indra/newview/llgroupactions.cpp:383-392` | `GroupsClient.ActivateAsync LibFopSLop.Client/GroupsClient.cs:263-266`; `QueueGroupCommandAsync LibFopSLop.Client/ClientSession.Groups.cs:252-258`; `SimMessages.Groups.cs:11-22 GroupRequest` | FULL: body, reliability and zero-coding match. |
| `GroupRoleDataRequest` | `LLGroupMgr::sendGroupRoleDataRequest indra/newview/llgroupmgr.cpp:1714-1733` | `GroupsClient.GetRolesAsync LibFopSLop.Client/GroupsClient.cs:246-249`; `ClientSession.Groups.cs:222-225,234-249`; `SimMessages.Groups.cs:11-22` | FULL: GroupID plus fresh RequestID. |
| `GroupRoleDataReply` | Registration `indra/newview/llstartup.cpp:3092`; `LLGroupMgr::processGroupRoleDataReply indra/newview/llgroupmgr.cpp:1146-1210` | Dispatch `LibFopSLop.Client/ClientSession.cs:777-778`; `HandleGroupPacket LibFopSLop.Client/ClientSession.Groups.cs:337-362`; `SimMessages.Groups.cs:98-128 TryReadGroupRoles` | FULL: all RoleData fields and multi-page RoleCount accumulation match. |
| `GroupTitlesRequest` | `LLGroupMgr::sendGroupTitlesRequest indra/newview/llgroupmgr.cpp:1768-1785` | `GroupsClient.GetTitlesAsync LibFopSLop.Client/GroupsClient.cs:252-255`; `ClientSession.Groups.cs:228-231,234-249` | FULL: AgentID, SessionID, GroupID and RequestID in the AgentData block. |
| `GroupTitlesReply` | Registration `indra/newview/llstartup.cpp:3094`; `LLGroupMgr::processGroupTitlesReply indra/newview/llgroupmgr.cpp:1348-1391`; empty-title filter `:1371-1383` | Dispatch `LibFopSLop.Client/ClientSession.cs:777-778`; `ClientSession.Groups.cs:343-346`; `SimMessages.Groups.cs:130-153 TryReadGroupTitles` | Missing: rows with an empty Title are returned instead of dropped. |
| `GroupTitleUpdate` | `LLGroupMgr::sendGroupTitleUpdate indra/newview/llgroupmgr.cpp:1787-1812` | `GroupsClient.SelectTitleAsync LibFopSLop.Client/GroupsClient.cs:69-73`; `ClientSession.GroupAdministration.cs:55-59`; `SimMessages.Groups.cs:11-22` | FULL: TitleRoleID body matches; the viewer's local title-selection update is UI state and a caller can read titles back. |
| `LeaveGroupRequest` | `LLGroupActions::onLeaveGroup indra/newview/llgroupactions.cpp:559-578`; `callback_leave_group indra/newview/llviewermenu.cpp:4112-4128` | `GroupsClient.LeaveAsync LibFopSLop.Client/GroupsClient.cs:169-172`; `ClientSession.Groups.cs:22-46` | FULL: AgentData plus GroupData body matches. |
| `LeaveGroupReply` | Registration `indra/newview/llstartup.cpp:3067`; `LLGroupMgr::processLeaveGroupReply indra/newview/llgroupmgr.cpp:1459-1487` | Dispatch `LibFopSLop.Client/ClientSession.cs:777-778`; `HandleGroupPacket LibFopSLop.Client/ClientSession.Groups.cs:309-322`; `SimMessages.Groups.cs:35-53` | Missing: success does not trigger AgentDataUpdateRequest, group-data cleanup or a membership-ended notification. |
| `InviteGroupRequest` | `LLGroupMgr::sendGroupMemberInvites indra/newview/llgroupmgr.cpp:1941-1976` | `GroupsClient.InviteAsync LibFopSLop.Client/GroupsClient.cs:201-206`; `ClientSession.Groups.cs:97-101`; `SimMessages.Groups.cs:24-33` | FULL: GroupData plus InviteData {InviteeID, RoleID}; one invite per call is equivalent to the viewer's batching. |
| `GroupProfileRequest` | `LLGroupMgr::sendGroupPropertiesRequest indra/newview/llgroupmgr.cpp:1669-1691` | `GroupsClient.GetProfileAsync LibFopSLop.Client/GroupsClient.cs:34-37`; `ClientSession.GroupAdministration.cs:18-21` | FULL: AgentData plus GroupData {GroupID}. |
| `GroupProfileReply` | Registration `indra/newview/llstartup.cpp:3068`; `LLGroupMgr::processGroupPropertiesReply indra/newview/llgroupmgr.cpp:1042-1143` | Dispatch `LibFopSLop.Client/ClientSession.cs:783-784`; `HandleReply LibFopSLop.Client/ClientSession.GroupAdministration.cs:117-123`; `SimMessages.GroupAdministration.cs:21-52 TryReadGroupProfile` | FULL: every wire field is parsed and exposed; the viewer's RoleCount+1 and ignored MemberTitle/Powers/Money are local UI-model transforms. |
| `GroupRoleMembersRequest` | `LLGroupMgr::sendGroupRoleMembersRequest indra/newview/llgroupmgr.cpp:1735-1766` | `GroupsClient.GetRoleMembersAsync LibFopSLop.Client/GroupsClient.cs:54-57`; `ClientSession.GroupAdministration.cs:23-38`; `SimMessages.Groups.cs:11-22` | FULL: GroupID plus RequestID. |
| `GroupRoleMembersReply` | Registration `indra/newview/llstartup.cpp:3093`; `LLGroupMgr::processGroupRoleMembersReply indra/newview/llgroupmgr.cpp:1233-1341` | Dispatch `LibFopSLop.Client/ClientSession.cs:783-784`; `HandleReply :131-137`; `SimMessages.GroupAdministration.cs:54-86`; page merge `RoleMemberRead :142-169` | FULL: AgentID, GroupID, RequestID, TotalPairs and RoleID/MemberID pairs with multi-page completion. The viewer's Everyone expansion and known-id checks are local model work. |
| `GroupRoleChanges` | `LLGroupMgr::sendGroupRoleMemberChanges indra/newview/llgroupmgr.cpp:1875-1927` | `GroupsClient.SetRoleMembershipAsync LibFopSLop.Client/GroupsClient.cs:76-80`; `ClientSession.GroupAdministration.cs:61-65`; `SimMessages.GroupAdministration.cs:144-154` | FULL: AgentData carries GroupID; RoleChange {RoleID, MemberID, Change} uses 0/1 matching RMC_ADD/RMC_REMOVE (`indra/newview/roles_constants.h:33-38`). Single-row sends equal the viewer's batching. |
| `GroupRoleUpdate` | `packRoleUpdateMessageBlock indra/newview/llgroupmgr.cpp:608-650`; `LLGroupMgrGroupData::sendRoleChanges :653-750`; codes `indra/newview/roles_constants.h:40-48` | `GroupsClient.CreateRoleAsync/UpdateRoleAsync/DeleteRoleAsync LibFopSLop.Client/GroupsClient.cs:85-132`; `WriteGroupRoleAsync LibFopSLop.Client/ClientSession.GroupAdministration.cs:67-71`; `SimMessages.GroupAdministration.cs:156-170` | FULL: RoleData {RoleID, Name, Description, Title, Powers, UpdateType}; Change 3/4/5 matches RC_UPDATE_ALL/RC_CREATE/RC_DELETE. Single-row sends equal the viewer's batching. |
| `EjectGroupMemberRequest` | `LLGroupMgr::sendGroupMemberEjects indra/newview/llgroupmgr.cpp:1978-2045` | `GroupsClient.EjectMemberAsync LibFopSLop.Client/GroupsClient.cs:61-64`; `ClientSession.GroupAdministration.cs:40-53`; `SimMessages.GroupAdministration.cs:88-96` | FULL: GroupData plus EjectData; self-eject is rejected as in the viewer. One member per call equals the viewer's batching. |
| `EjectGroupMemberReply` | Registration `indra/newview/llstartup.cpp:3066`; `LLGroupMgr::processEjectGroupMemberReply indra/newview/llgroupmgr.cpp:1393-1442` | Dispatch `LibFopSLop.Client/ClientSession.cs:783-784`; `HandleReply :124-129`; `TryReadLeaveGroupReply` layout reuse `SimMessages.Groups.cs:35-53` | FULL: AgentID, GroupID and Success are decoded and correlated to the pending eject. |
| `UpdateGroupInfo` | `LLGroupMgr::sendUpdateGroupInfo indra/newview/llgroupmgr.cpp:1846-1874` | `GroupsClient.UpdateSettingsAsync LibFopSLop.Client/GroupsClient.cs:136-143`; `ClientSession.GroupAdministration.cs:73-77`; `SimMessages.GroupAdministration.cs:172-186` | FULL: zero-coded GroupData field order, including the Variable 2 Charter. |
| `GroupNoticesListRequest` | `LLPanelGroupNotices::onClickRefreshNotices indra/newview/llpanelgroupnotices.cpp:454-471` | `GroupsClient.RequestNoticeHistoryAsync LibFopSLop.Client/GroupsClient.cs:21-25`; `ClientSession.Groups.cs:252-258` | FULL: AgentData plus Data {GroupID}. |
| `GroupNoticesListReply` | Registration `indra/newview/llstartup.cpp:3097`; `LLPanelGroupNotices::processGroupNoticesListReply/processNotices indra/newview/llpanelgroupnotices.cpp:475-583` | Dispatch `LibFopSLop.Client/ClientSession.cs:783-784`; `HandleReply LibFopSLop.Client/ClientSession.GroupAdministration.cs:110-116`; `SimMessages.GroupAdministration.cs:98-142`; `GroupNoticePageEvent` | FULL: every Data row and the single null-id sentinel are handled; the viewer's clear/dedupe is UI list state. |
| `GroupNoticeRequest` | `LLPanelGroupNotices::onSelectNotice indra/newview/llpanelgroupnotices.cpp:585-602`; response `LLIMProcessing::processNewMessage indra/newview/llimprocessing.cpp:674-830` | `GroupsClient.RequestNoticeAsync LibFopSLop.Client/GroupsClient.cs:28-31`; send `ClientSession.Groups.cs:252-258`; IM dispatch `ClientSession.Conversations.cs:167-169`; `PublishGroupNotice ClientSession.Groups.cs:365-381`; `SimMessages.Groups.cs:55-67` | FULL: Data {GroupNoticeID} body and the requested-notice binary bucket produce `RequestedGroupNoticeEvent`. |
| `GroupAccountSummaryRequest` | `LLGroupMoneyPlanningTabEventHandler::requestData indra/newview/llpanelgrouplandmoney.cpp:1358-1379` | `GroupsClient.GetAccountSummaryAsync LibFopSLop.Client/GroupsClient.cs:269-273`; `LibFopSLop.Client/ClientSession.GroupAccounts.cs:34-39,55-84`; `SimMessages.GroupAccounts.cs:7-15,140-151` | FULL: AgentData {AgentID, SessionID, GroupID} plus MoneyData {RequestID, IntervalDays, CurrentInterval}; the viewer's summary tab sends CurrentInterval 0 only. |
| `GroupAccountSummaryReply` | Registration `indra/newview/llstartup.cpp:3076`; `LLPanelGroupLandMoney::processGroupAccountSummaryReply indra/newview/llpanelgrouplandmoney.cpp:1489-1540`; planning `processReply :1380-1470` | Dispatch `LibFopSLop.Client/ClientSession.cs:780-781`; `ObserveGroupAccount LibFopSLop.Client/ClientSession.GroupAccounts.cs:102-123`; `SimMessages.GroupAccounts.cs:22-62`; validation `:160-179` | Missing: no AgentID/GroupID validation; AgentID is dropped; unsolicited events skip agent/group/interval checks. |
| `GroupAccountDetailsRequest` | `LLGroupMoneyDetailsTabEventHandler::requestData indra/newview/llpanelgrouplandmoney.cpp:1039-1063`; interval UI `:866-868,884-889,973-983`; `indra/newview/lluiconstants.h:43-44` | `GroupsClient.GetAccountDetailsAsync LibFopSLop.Client/GroupsClient.cs:276-280`; `ClientSession.GroupAccounts.cs:41-45,55-84`; validation `:181-193` | Missing: CurrentInterval 2-8 are rejected although the viewer's Earlier control sends them. |
| `GroupAccountDetailsReply` | Registration `indra/newview/llstartup.cpp:3077`; `LLPanelGroupLandMoney::processGroupAccountDetailsReply indra/newview/llpanelgrouplandmoney.cpp:1132-1176`; details `processReply :1061-1129` | Dispatch `LibFopSLop.Client/ClientSession.cs:780-781`; `ObserveGroupAccount LibFopSLop.Client/ClientSession.GroupAccounts.cs:124-137`; `SimMessages.GroupAccounts.cs:64-98`; validation `:160-179` | Missing: no AgentID/GroupID validation; AgentID is dropped. |
| `GroupAccountTransactionsRequest` | `LLGroupMoneySalesTabEventHandler::requestData indra/newview/llpanelgrouplandmoney.cpp:1180-1204`; interval UI `:866-868,884-889,973-983`; `indra/newview/lluiconstants.h:43-44` | `GroupsClient.GetAccountTransactionsAsync LibFopSLop.Client/GroupsClient.cs:283-287`; `ClientSession.GroupAccounts.cs:48-52,55-84`; validation `:181-193` | Missing: CurrentInterval 2-8 are rejected although the viewer's Earlier control sends them. |
| `GroupAccountTransactionsReply` | Registration `indra/newview/llstartup.cpp:3078`; `LLPanelGroupLandMoney::processGroupAccountTransactionsReply indra/newview/llpanelgrouplandmoney.cpp:1309-1345`; sales `processReply :1197-1306` | Dispatch `LibFopSLop.Client/ClientSession.cs:780-781`; `ObserveGroupAccount :139-155`; `SimMessages.GroupAccounts.cs:100-138`; completion `:73-83,160-163` | Missing: no AgentID/GroupID validation; only the first reply completes, so later pages are emitted as unsolicited events instead of appended. |
| `GroupMembersRequest` | `LLGroupMgr::sendGroupMembersRequest indra/newview/llgroupmgr.cpp:1692-1712`; capability fallback `:2290-2299`; post-ban refresh `:812` | No `MessageId` or builder (`LibFopSLop.Protocol/Wire/Packet.cs` has no 0xFFFF016E/0xFFFF016F); capability-only roster `LibFopSLop.Client/ClientSession.Groups.cs:157-220`, `LibFopSLop.Client/GroupsClient.cs:240-244`, `LibFopSLop.Protocol/Http/RegionCapabilities.cs:37` | Missing: no UDP request path at all. |
| `GroupMembersReply` | Registration `indra/newview/llstartup.cpp:3091`; `LLGroupMgr::processGroupMembersReply indra/newview/llgroupmgr.cpp:934-1027`; template `scripts/messages/message_template.msg:8123-8144` | No decoder or handler; capability-only parse `LibFopSLop.Client/ClientSession.Groups.cs:181-220` ignores last_login, powers, donated_square_meters and defaults | Missing: no UDP reply path; member powers/title/online/donation are not exposed from the roster either. |
| `StartGroupProposal` | No sender or handler in `indra/newview`; capability requested at `indra/newview/llviewerregion.cpp:3341`; template UDPDeprecated `scripts/messages/message_template.msg:8058` | No codec; capability name requested at `LibFopSLop.Protocol/Http/RegionCapabilities.cs:44` | FULL (legacy/blocked): no live viewer path; no headless behavior missing. |
| `GroupProposalBallot` | No sender or handler; capability requested at `indra/newview/llviewerregion.cpp:3302`; template UDPDeprecated `scripts/messages/message_template.msg:8078` | No codec; capability name requested at `LibFopSLop.Protocol/Http/RegionCapabilities.cs:37` | FULL (legacy/blocked): no live viewer path; no headless behavior missing. |
| `GroupVoteHistoryRequest` | No send or handler reference outside the template (`scripts/messages/message_template.msg:8002`) and generated prehash; the voting UI is gone | No codec | FULL (legacy/blocked): no live viewer path; no headless behavior missing. |
| `GroupVoteHistoryReply` | No such template: `message_template.msg` defines only GroupVoteHistoryRequest (Low 361) and GroupVoteHistoryItemReply (Low 362) | No codec | FULL (not applicable): the message does not exist and the viewer has no path. |
| `GroupVoteHistoryItemReply` | No send or handler reference outside the template (`scripts/messages/message_template.msg:8022`) and generated prehash | No codec | FULL (legacy/blocked): no live viewer path; no headless behavior missing. |

## Deficiency notes

1. `AgentDataUpdateRequest` - The send body is correct but the library has no startup or post-change
   trigger. The viewer requests agent data after login (and after drop, leave, eject, join and group
   creation) so active-group data is fresh; the library leaves this to an explicit
   `RequestActiveAsync` call and its own drop/leave/eject handlers do not request it.

2. `AgentDataUpdate` - `TryReadActiveGroup` skips FirstName/LastName/GroupTitle and discards
   GroupPowers/GroupName; only ActiveGroupID reaches the event. The viewer applies GroupTitle,
   GroupPowers and GroupName and clears them when ActiveGroupID is null. Group powers are protocol
   state needed for permission decisions and have no readback in the library.

3. `AgentGroupDataUpdate` - The event-queue path parses only GroupID and GroupName. GroupPowers,
   AcceptNotices, GroupInsigniaID, Contribution and NewGroupData.ListInProfile are dropped, and no
   membership row is retained. The viewer stores every row in `gAgent.mGroups` and replaces existing
   rows. The LLUDP form is UDPDeprecated and not decoded, which is acceptable on current grids, but
   the event-queue form is live and loses the fields above.

4. `AgentDropGroup` - The library publishes `GroupMembershipEndedEvent` and closes group chat but
   does not remove a membership row (there is none), does not clear the active group when it matches,
   does not send AgentDataUpdateRequest and does not ignore unknown groups. The viewer does all four.

5. `GroupTitlesReply` - The viewer filters out rows with an empty Title; the library returns them.
   This is a minor branch but it means a caller can receive title rows the viewer would never store.

6. `LeaveGroupReply` - A successful reply does not trigger the viewer's AgentDataUpdateRequest,
   cached-group cleanup or a membership removal signal. Group chat is removed, but callers are not
   told that membership ended unless the simulator also emits an event-queue AgentDropGroup.

7. `GroupAccountSummaryReply` - AgentID and GroupID are decoded but not compared, AgentID is dropped
   from the public record, and unsolicited replies bypass the agent/group/interval checks. The viewer
   rejects a reply for another agent or group.

8. `GroupAccountDetailsRequest` - The shared request validator permits CurrentInterval 0 or 1 only.
   The viewer's Earlier control walks CurrentInterval from 0 up to 8 (SUMMARY_MAX) and sends 2-8 in
   this message, so older-period details cannot be requested.

9. `GroupAccountDetailsReply` - AgentID and GroupID are decoded but not compared, AgentID is dropped
   from the public record, and unsolicited replies skip the checks. The viewer rejects a reply for
   another agent or group.

10. `GroupAccountTransactionsRequest` - Same CurrentInterval 0/1 restriction; the viewer sends 2-8
    through this message when browsing earlier periods.

11. `GroupAccountTransactionsReply` - Same missing AgentID/GroupID validation, plus only the first
    reply completes the awaited read. The viewer keeps the request id registered and appends rows
    from every reply, so a multi-reply transaction history is truncated in the library result and its
    later pages appear as unsolicited events.

12. `GroupMembersRequest` - The message is entirely absent from the library. The library reads
    rosters only through the GroupMemberData capability; the viewer still uses the UDP request when
    that capability is absent and after a ban/eject. This contradicts the README statement that the
    viewer replaced these messages with the capability.

13. `GroupMembersReply` - The message is entirely absent from the library. The viewer validates the
    agent and request id, stores Contribution, OnlineStatus, AgentPowers, Title and IsOwner per
    member, completes on MemberCount and auto-requests titles if none are loaded. The capability
    parser also ignores last_login, powers, donated_square_meters and the roster defaults.

## Legacy and blocked paths

- `StartGroupProposal` and `GroupProposalBallot`: the template marks both UDPDeprecated
  (`scripts/messages/message_template.msg:8058,8078`). Their replacement is the same-name HTTP
  capability (`StartGroupProposal` and `GroupProposalBallot`). The viewer still requests those
  capability names in its seed list (`indra/newview/llviewerregion.cpp:3302,3341`) but no newview
  code sends either message or consumes either capability. The library requests the same capability
  names and carries no codec. There is no live viewer behavior to match; no headless behavior is
  missing.
- `GroupVoteHistoryRequest` and `GroupVoteHistoryItemReply`: present in the template
  (`scripts/messages/message_template.msg:8002,8022`) but referenced only by generated prehash code;
  no newview sender, handler or capability consumer exists. The group voting UI has been removed.
  The library has no codec, which is correct for parity; no headless behavior is missing.
- `GroupVoteHistoryReply`: this template does not exist. The template defines
  `GroupVoteHistoryRequest` (Low 361) and `GroupVoteHistoryItemReply` (Low 362) only. The row is
  marked full because there is nothing to implement and the viewer has no path; it should not be
  added to the library.

## Biggest gaps

1. Own-group state is not modeled. `AgentDataUpdate`, `AgentGroupDataUpdate` and `AgentDropGroup`
   drop group title, powers, name, accept-notices, contribution, insignia and list-in-profile, and no
   membership or active-group store exists. This is the largest behavioral gap because it removes
   the state the viewer uses for permission-sensitive group operations and membership readback.

2. The legacy UDP roster path is missing. `GroupMembersRequest`/`GroupMembersReply` are live viewer
   code (capability fallback and post-ban refresh) but have no library codec, so grids without
   GroupMemberData cannot be read and post-ban roster refresh is unavailable.

3. Request sequencing after membership changes is incomplete. The library never sends
   `AgentDataUpdateRequest` at startup or after drop/leave/eject, and `LeaveGroupReply` performs no
   follow-up refresh.

4. Group accounting history is partially unreachable and weakly validated. Details and transactions
   reject the viewer's CurrentInterval 2-8, account replies accept mismatched AgentID/GroupID, and a
   multi-page transactions reply is not accumulated.

5. `GroupTitlesReply` does not apply the viewer's empty-title filter (minor).

## Non-deficiencies recorded for context

- The viewer batches InviteGroupRequest InviteData rows, GroupRoleChanges RoleChange rows,
  GroupRoleUpdate RoleData rows and EjectGroupMemberRequest EjectData rows. The library emits one row
  per call; the wire semantics are equivalent and repeated calls can express every viewer batch.
- The viewer's GroupProfileReply computes RoleCount+1 (Everyone) and discards MemberTitle/Powers/Money;
  the library returns the raw wire fields. This is a local model/UI transform, not missing wire data.
- GroupRoleMembersReply's implicit Everyone-role expansion and known role/member validation happen
  against the viewer's cached roster; the library returns the raw pair set, which contains every wire
  field.
- GroupNoticesListReply's clear-before-refresh and known-id dedupe are UI list state; the library
  surfaces each page and its null-id sentinel correctly.
- GroupAccountDetails/Transactions replies are handled by open viewer panels only; the library's
  unsolicited-reply events are an API addition, not a viewer requirement.
- `GroupProfileReply`/`GroupRoleDataReply`/`GroupRoleMembersReply`/`GroupTitlesReply` checks for a
  stale request id are implemented by pending-state matching in the library; the viewer's extra
  group-data-existence checks are consequences of its cache model.

No live run was performed for this audit; all findings are source-to-source.
