# Directory, profile, event and generic-message LLUDP audit

Source-to-source parity audit of 32 LLUDP template messages in the legacy directory, avatar
pick/classified, avatar profile, event, generic-message and agent-data-update families.

- Viewer checkout: `D:\libs\viewer`, revision `8d33f671515dbc14cc15b10038c5afe21be0a99d`.
- Library checkout: `C:\Users\Nop\source\repos\LibFopSLop`.
- Date: 2026-11-28.
- Scope: viewer send constructions, registered handlers and the state they apply, versus the
  library codec/session/feature code. Rendering and UI-only effects are excluded.
- Method: source trace only. A template entry, prehash name, ACK or successful send is not treated
  as evidence. No library or test code was modified, and no live run was performed for this audit.

Verdicts use only two values:

- `Fully implemented.` — the viewer path and the corresponding library path were traced and no
  missing behavior is known.
- `Missing:<br>- ...` — concrete missing field, direction, branch, validation, readback or error,
  with viewer and library locations.

Of the 32 messages, **17 are fully implemented and 15 are deficient**. Two messages
(`AvatarNotesUpdate`, `AvatarInterestsUpdate`) have no current viewer sender or handler at all, and
two registered handlers (`AvatarGroupsReply`, `AvatarInterestsReply`) apply nothing in the viewer.

## Summary matrix

| Message | Direction | Viewer use | Library path | Verdict |
|---|---|---|---|---|
| `DirFindQuery` | Send | People/groups/events panels | `DirectoryClient.cs:44-71`, `SimMessages.Directory.cs:208-224` | Missing |
| `DirPlacesQuery` | Send | Places panel | `DirectoryClient.cs:105-115,158-176` | Missing |
| `DirPlacesReply` | Handler | Places list | `DirectoryClient.cs:250-268` | Missing |
| `DirPeopleReply` | Handler | People list | `DirectoryClient.cs:254-261` | Missing |
| `DirGroupsReply` | Handler | Groups list | `DirectoryClient.cs:291-298` | Missing |
| `DirEventsReply` | Handler | Events list | `DirectoryClient.cs:272-279` | Missing |
| `DirClassifiedQuery` | Send | Classifieds panel | `DirectoryClient.cs:94-103`, `SimMessages.Directory.cs:119-137` | Missing |
| `DirClassifiedReply` | Handler | Classifieds list | `DirectoryClient.cs:281-289` | Missing |
| `AvatarClassifiedReply` | Handler | Profile classified tabs | `ClientSession.AvatarProperties.cs:122-140,217-227` | Fully implemented |
| `ClassifiedInfoRequest` | Send | Classified detail | `ClientSession.AvatarProperties.cs:161-180` | Fully implemented |
| `ClassifiedInfoReply` | Handler | Classified detail | `ClientSession.AvatarProperties.cs:240-254` | Fully implemented |
| `ClassifiedInfoUpdate` | Send | Create/edit classified | none | Missing |
| `ClassifiedDelete` | Send | Delete classified | none | Missing |
| `PickInfoRequest` | Send | `pickinforequest` generic method | `ClientSession.AvatarProperties.cs:142-159` | Fully implemented |
| `PickInfoReply` | Handler | Pick panel | `ClientSession.AvatarProperties.cs:228-239` | Fully implemented |
| `PickInfoUpdate` | Send | Create/edit pick | `ClientSession.AvatarProperties.cs:66-102` | Fully implemented |
| `PickDelete` | Send | Delete pick | `ClientSession.AvatarProperties.cs:105-120` | Fully implemented |
| `AvatarPropertiesRequest` | Send | Legacy profile panel/icon cache | `ClientSession.AvatarLegacy.cs:32-63` | Fully implemented |
| `AvatarPropertiesReply` | Handler | Legacy profile | `ClientSession.AvatarLegacy.cs:109-126` | Fully implemented |
| `AvatarGroupsReply` | Handler | Registered, log only | `ClientSession.AvatarLegacy.cs:69-107` | Fully implemented |
| `AvatarInterestsReply` | Handler | Registered, no-op | none | Fully implemented |
| `AvatarNotesUpdate` | None | No viewer caller | none | Fully implemented (no viewer path) |
| `AvatarInterestsUpdate` | None | No viewer caller | none | Fully implemented (no viewer path) |
| `AvatarPickerRequest` | Send | UDP fallback only | capability only (`NamesClient.cs:20-24`) | Missing |
| `AvatarPickerReply` | Handler | UDP fallback only | none | Missing |
| `PlacesQuery` | Send | Login and land panels | none | Missing |
| `EventInfoRequest` | Send | Event panel/notifier | `ClientSession.Events.cs:23-55` | Fully implemented |
| `EventInfoReply` | Handler | Event panel/notifier | `ClientSession.Events.cs:66-79` | Fully implemented |
| `EventNotificationAddRequest` | Send | Event notifier | `ClientSession.Events.cs:58-64` | Fully implemented |
| `EventNotificationRemoveRequest` | Send | Event notifier | `ClientSession.Events.cs:58-64` | Fully implemented |
| `GenericMessage` | Send+Handler | Generic dispatch | `ClientSession.Environment.cs:63-80` | Missing |
| `AgentDataUpdate` | Handler | Active group state | `ClientSession.Groups.cs:327-334` | Missing |

## Deficient messages

### DirFindQuery

Viewer: `LLPanelDirBrowser::sendDirFindQuery` (`llpaneldirbrowser.cpp:1079-1097`) builds
`AgentData AgentID/SessionID` and `QueryData QueryID/QueryText/QueryFlags/QueryStart` and sends
reliably. The people, groups and events panels choose different scopes and text
(`llpaneldirpeople.cpp:134-142`, `llpaneldirgroups.cpp:149-181`, `llpaneldirevents.cpp:152-184`).

Library: `DirectoryClient.FindPeopleAsync/FindEventsAsync/FindGroupsAsync`
(`DirectoryClient.cs:44-71`) pick flags, `SendDirectoryQueryAsync` (`:226-232`) sends, and the codec
is `SimMessages.Directory.cs:208-224`.

Missing:

- Event search sends `DirFindFlags.Events` (0x8). The viewer sends `DFQ_DATE_EVENTS` (0x20) and
  always builds `<date>|<category>|<text>` (`llpaneldirevents.cpp:152,169-184`); the library uses
  0x8 (`DirectoryClient.cs:59`, `SimMessages.Directory.cs:98`) and its convenience API takes no
  date/category, with a doc that mentions only a category prefix (`DirectoryClient.cs:52-60`).
- Group search always adds `DFQ_NAME_SORT` and all three `DFQ_INC_*` bits
  (`DirectoryClient.cs:68`). The viewer's default is `DFQ_GROUPS|DFQ_FILTER_MATURE` and never sets
  NameSort; its alternate scope is settings/age gated (`llpaneldirgroups.cpp:149-181`). The
  library's `DirFindFlags` has no `DFQ_FILTER_MATURE` constant at all
  (`SimMessages.Directory.cs:94-111`).
- People search adds all three `DFQ_INC_*` bits (`DirectoryClient.cs:47`), while the viewer sends
  only `DFQ_PEOPLE` (`llpaneldirpeople.cpp:134`).

### DirPlacesQuery

Viewer: the places panel builds flags from `ShowPGSims`/`ShowMatureSims`/`ShowAdultSims` and
`canAccessMature`/`canAccessAdult` (`llpaneldirplaces.cpp:110-128`), then writes
`AgentData` and `QueryData QueryID/QueryText/QueryFlags/Category/SimName/QueryStart`
(`:155-183`).

Library: `DirectoryClient.FindPlacesAsync` (`DirectoryClient.cs:105-115`) and
`QueryDirectoryPlacesAsync` (`:158-176`) write the same body including the viewer's always-empty
SimName, but the flags are fixed to `DFQ_INC_PG|DFQ_INC_MATURE|DFQ_DWELL_SORT`.

Missing:

- There is no flags parameter. The library always requests mature places (the viewer's default is
  PG-only: PG on, mature/adult off) and can never add `DFQ_INC_ADULT` even when account access and
  settings allow it (`DirectoryClient.cs:112`).

### DirPlacesReply

Viewer: `llstartup.cpp:3101` registers `LLPanelDirBrowser::processDirPlacesReply`
(`llpaneldirbrowser.cpp:470-548`). It reads `StatusData[0]` and raises `SearchWordBanned` before
using any rows, then reads `QueryReplies ParcelID/Name/ForSale/Auction/Dwell` and skips null parcel
ids.

Library: dispatch at `ClientSession.cs:650`, observation at `DirectoryClient.cs:250-268`, parser at
`SimMessages.Directory.cs:360-435`.

Missing:

- The parsed status list is discarded (`out _` at `DirectoryClient.cs:264`). `SimMessages` only
  attaches a status to a reply row (`:425-435`), so a zero-row banned-word or empty-status reply is
  returned as an ordinary empty result and the viewer's error signal is lost.
- Rows with a null `ParcelID` are skipped by the viewer (`llpaneldirbrowser.cpp:524`) but returned
  with `Guid.Empty` by the parser (`SimMessages.Directory.cs:389-401`).

### DirPeopleReply

Viewer: `llstartup.cpp:3102` registers `processDirPeopleReply` (`llpaneldirbrowser.cpp:390-469`).
It reads `QueryID` and `QueryReplies AgentID/FirstName/LastName` and skips null agent ids.

Library: dispatch at `ClientSession.cs:650`, observation at `DirectoryClient.cs:254-261`, parser at
`SimMessages.Directory.cs:226-265`.

Missing:

- The viewer drops rows whose `AgentID` is null (`llpaneldirbrowser.cpp:432`); the library returns
  every row, including `Guid.Empty` identities (`SimMessages.Directory.cs:240-253`, mapped at
  `DirectoryClient.cs:49`).

The viewer deliberately ignores Online/Group/Reputation; the library exposes them, which is extra
data, not a gap.

### DirGroupsReply

Viewer: `llstartup.cpp:3104` registers `processDirGroupsReply` (`llpaneldirbrowser.cpp:676-756`).
It reads `QueryID` and `QueryReplies GroupID/GroupName/Members/SearchOrder` and skips null group
ids.

Library: dispatch at `ClientSession.cs:650`, observation at `DirectoryClient.cs:291-298`, parser at
`SimMessages.Directory.cs:438-475`.

Missing:

- The viewer drops rows whose `GroupID` is null (`llpaneldirbrowser.cpp:717`); the parser returns
  them (`SimMessages.Directory.cs:452-463`) and `DirectoryClient.cs:70` maps them into results.

### DirEventsReply

Viewer: `llstartup.cpp:3103` registers `processDirEventsReply` (`llpaneldirbrowser.cpp:555-674`).
It checks `StatusData[0]` for `STATUS_SEARCH_EVENTS_BANNEDWORD`, reads
`OwnerID/Name/EventID/Date/UnixTime/EventFlags`, and skips null owner ids.

Library: dispatch at `ClientSession.cs:650`, observation at `DirectoryClient.cs:272-279`, parser at
`SimMessages.Directory.cs:298-359`.

Missing:

- The parsed status list is discarded (`out _` at `DirectoryClient.cs:273`); status is only
  attached to a returned row (`SimMessages.Directory.cs:349-353`), so a zero-row banned-word/empty
  reply loses the viewer's error signal.
- The viewer skips rows whose `OwnerID` is null (`llpaneldirbrowser.cpp:612`); the parser returns
  them (`SimMessages.Directory.cs:315-325`).

### DirClassifiedQuery

Viewer: `LLPanelDirClassified::performQuery` (`llpaneldirclassified.cpp:73-108`) packs the query
flags with `pack_classified_flags_request` into a `U32` and writes
`QueryID/QueryText/QueryFlags/Category/QueryStart`.

Library: `DirectoryClient.FindClassifiedsAsync` (`DirectoryClient.cs:94-103`) and
`SimMessages.Directory.cs:119-137`.

Missing:

- **Wire-format defect:** `QueryFlags` is written as `UInt8` (`SimMessages.Directory.cs:129,133`)
  while the viewer writes U32 (`llpaneldirclassified.cpp:96-104`) and the template declares U32
  (`scripts/messages/message_template.msg:812-822`). The category and query start are therefore
  shifted by three bytes on the wire.
- The convenience API defaults `includeMature` and `includeAdult` to true
  (`DirectoryClient.cs:94-99`), while the viewer defaults to PG-only and gates mature/adult on
  `canAccessMature`/`canAccessAdult` (`llpaneldirclassified.cpp:76-98`). The library has no
  equivalent access check.

Note: the current offline test `DirClassifiedQuerySendsPackedFlagsAndPairsRowsWithStatuses`
(`SessionTests.Directory.cs:145-183`) asserts the U8 offset layout, so it necessarily encodes the
defect and must change with any wire fix.

### DirClassifiedReply

Viewer: `llstartup.cpp:3105` registers `processDirClassifiedReply` (`llpaneldirbrowser.cpp:758-834`).
It checks AgentID, reads `StatusData[0]` for a banned word, then reads
`ClassifiedID/Name/CreationDate/ExpirationDate/PriceForListing` and skips null classified ids.

Library: dispatch at `ClientSession.cs:650`, observation at `DirectoryClient.cs:281-289`, parser at
`SimMessages.Directory.cs:140-202`.

Missing:

- The parsed status list is discarded (`out _` at `DirectoryClient.cs:282`); status is only carried
  on a returned row (`SimMessages.Directory.cs:191-200`), so zero-row status replies are lost.
- The viewer ignores rows with a null `ClassifiedID` (`llpaneldirbrowser.cpp:819`); the parser
  returns them (`SimMessages.Directory.cs:157-167`).

## Missing message families

### ClassifiedInfoUpdate and ClassifiedDelete

The library has no classified write surface at all. `Packet.cs:107-162` contains neither
`0xFFFF002D` nor `0xFFFF002E`, `SimMessages.AvatarProperties.cs` only has
`ClassifiedInfoRequest`, and `AvatarClient.cs:134-154` exposes classified reads only.

Viewer writes:

- `sendClassifiedInfoUpdate` (`llavatarpropertiesprocessor.cpp:641-669`) writes
  `ClassifiedID/Category/Name/Desc/ParcelID/ParentEstate=0/SnapshotID/PosGlobal/ClassifiedFlags/PriceForListing`;
  the profile panel generates a new id for creation or edits the current one
  (`llpanelprofileclassifieds.cpp:1303-1333`).
- `sendClassifiedDelete` (`llavatarpropertiesprocessor.cpp:590-604`) writes AgentData plus
  `ClassifiedID`; the panel sends it after confirmation (`llpanelprofileclassifieds.cpp:345-362`).

Both directions and the associated create/edit/delete API are missing.

### AvatarPickerRequest and AvatarPickerReply

The viewer's picker prefers the `AvatarPickerSearch` capability but retains a UDP fallback. When the
capability is absent it sends `AvatarPickerRequest` with `AgentData AgentID/SessionID/QueryID` and
`Data.Name` (`llfloateravatarpicker.cpp:552-582`), and applies `AvatarPickerReply` rows
`AvatarID/FirstName/LastName` keyed by AgentID/QueryID (`:669-740`, registered at
`llstartup.cpp:3099`).

The library implements only the capability search (`NamesClient.cs:20-24`,
`GridHttp.ResidentSearch.cs:14-19`). Its `MessageId` enum omits both `0xFFFF001A` and `0xFFFF001C`,
and there is no reply parser or event, so the fallback is unavailable.

### PlacesQuery (and PlacesReply)

`send_places_query` (`llviewermessage.cpp:6436-6458`) writes
`AgentData AgentID/SessionID/QueryID`, `TransactionData.TransactionID` and
`QueryData QueryText/QueryFlags/Category/SimName`. It is sent automatically after login to find
owned parcels (`llstartup.cpp:2681`) and from the land-holdings and group-land panels
(`llfloaterlandholdings.cpp:122`, `llpanelgrouplandmoney.cpp:274`).

The viewer registers `PlacesReply` at `llstartup.cpp:3096`, routes it by null or group query id
(`llviewermessage.cpp:536-553`), and applies it to the land-holdings list
(`llfloaterlandholdings.cpp:156-260`) and the group-land panel
(`llpanelgrouplandmoney.cpp:839`).

The library has neither `0xFFFF001D` nor `0xFFFF001E`, has no owned/group parcel listing API, and
only exposes the unrelated `ParcelInfoRequest/Reply` (`ParcelClient.cs:24-28`). The template marks
`PlacesReply` UDPDeprecated, but the current viewer still sends and consumes the pair, so this is a
current source-parity gap.

### GenericMessage

Viewer send: `send_generic_message` (`llviewergenericmessage.cpp:43-71`) writes AgentData
AgentID/SessionID/TransactionID, MethodData Method/Invoice and one ParamList block per parameter,
including a null parameter block when the list is empty. It accepts a caller-supplied invoice.

Viewer receive: `process_generic_message` (`llviewergenericmessage.cpp:74-95`) rejects messages whose
AgentData.AgentID is not the logged-in agent, then dispatches by method. Registered state handlers
include `emptymutelist` (`llmutelist.cpp:86-108`, registered at `:173`), which clears a stale cached
mute list and marks the server list empty, and `BulkUpdateInventory`
(`llinventorymodel.cpp:117-319`, registered at `:3779`), which applies item and folder updates.

Library: `ClientSession.cs:724-725` dispatches to `ObserveGenericMessage`
(`ClientSession.Environment.cs:63-80`), which applies only `PushExpEnvironment`. The parser
`SimMessages.GenericMessage.cs:6-38` discards the first two GUIDs without checking AgentID. The send
codec (`SimMessages.AvatarProperties.cs:6-31`) hardcodes a null TransactionID and invoice and writes
zero ParamList blocks for an empty parameter list.

Missing:

- `emptymutelist` and `BulkUpdateInventory` are ignored on the UDP path. An event-queue path handles
  a same-named `BulkUpdateInventory` (`ClientSession.InventoryLifecycle.cs:121-146`, called from
  `ClientSession.Capabilities.cs:344`), but it does not cover the UDP method.
- No AgentID validation.
- No non-null invoice, and no single null Parameter block for an empty parameter list.

UI-only generic methods (`ExperienceEvent` log, `URLFloater`, `classifiedclickthrough`) were not
counted.

### AgentDataUpdate

Viewer: `llstartup.cpp:3048` registers `LLAgent::processAgentDataUpdate`
(`llagent.cpp:3780-3813`). It validates AgentID, applies `GroupTitle`, and when `ActiveGroupID` is
non-null applies `GroupPowers` and `GroupName`; when null it clears the group id, powers and name.

Library: dispatch at `ClientSession.cs:777-778`; `TryReadActiveGroup`
(`SimMessages.Groups.cs:83-97`) skips `GroupTitle`, `GroupPowers` and `GroupName`;
`ClientSession.Groups.cs:327-334` publishes only `ActiveGroupEvent(GroupId)`.

Missing:

- The active group's title, powers and name are never surfaced or cleared. The library only reports
  the id.

## Fully implemented messages

The following were traced to the viewer send/handler and a matching library codec/session path.

- `AvatarClassifiedReply` — viewer reads AgentData AgentID/TargetID and Data rows and notifies
  observers (`llavatarpropertiesprocessor.cpp:426-450`, registered at `llstartup.cpp:3062`);
  library resolves the target waiter or publishes `AvatarClassifiedsReceivedEvent`
  (`ClientSession.AvatarProperties.cs:217-227`, parser `SimMessages.AvatarProperties.cs:72-106`).
- `ClassifiedInfoRequest` — viewer writes AgentData and Data.ClassifiedID
  (`llavatarpropertiesprocessor.cpp:680-693`); library codec and request path
  (`SimMessages.AvatarProperties.cs:33-39`, `ClientSession.AvatarProperties.cs:161-180`). The
  library rejects a concurrent duplicate with an error instead of silently resending.
- `ClassifiedInfoReply` — viewer reads all Data fields and notifies
  (`llavatarpropertiesprocessor.cpp:451-476`); library parser and observation
  (`SimMessages.AvatarProperties.cs:140-173`, `ClientSession.AvatarProperties.cs:240-254`).
- `PickInfoRequest` — viewer sends GenericMessage `pickinforequest` with creator then pick id
  (`llavatarpropertiesprocessor.cpp:671-678`); library matches (`ClientSession.AvatarProperties.cs:142-159`).
- `PickInfoReply` — viewer reads all pick fields and notifies
  (`llavatarpropertiesprocessor.cpp:495-523`); library parser and event
  (`SimMessages.AvatarProperties.cs:108-138`, `ClientSession.AvatarProperties.cs:228-239`).
- `PickInfoUpdate` — viewer writes PickID/CreatorID/TopPick=false/ParcelID/Name/Desc/SnapshotID/
  PosGlobal/SortOrder=0/Enabled (`llavatarpropertiesprocessor.cpp:606-639`). The library writes the
  same fields with CreatorID = own agent, empty ParcelID and SortOrder 0, then confirms by readback
  (`SimMessages.AvatarProperties.cs:41-62`, `ClientSession.AvatarProperties.cs:66-102`). The
  template and viewer both document ParcelID as simulator-filled; the readback is stricter than the
  viewer.
- `PickDelete` — viewer writes AgentData plus PickID (`llavatarpropertiesprocessor.cpp:575-588`);
  library sends and confirms the pick is no longer readable
  (`SimMessages.AvatarProperties.cs:64-70`, `ClientSession.AvatarProperties.cs:105-120`). The
  viewer's local pick-count decrement is UI bookkeeping.
- `AvatarPropertiesRequest` — viewer legacy send (`llavatarpropertiesprocessor.cpp:154-168`, used by
  `llavatariconctrl.cpp:248` and `llfloaterpreference.cpp:786`); library codec and legacy profile
  request (`SimMessages.AvatarLegacy.cs:42-47`, `ClientSession.AvatarLegacy.cs:32-63`). Both sides
  also implement the current AgentProfile capability path for the main profile
  (`llavatarpropertiesprocessor.cpp:113-149`, `ClientSession.ResidentProfile.cs:7-13`).
- `AvatarPropertiesReply` — viewer parses all fields including the single-byte-index versus string
  CharterMember branch (`llavatarpropertiesprocessor.cpp:379-411`); library parser matches
  (`SimMessages.AvatarLegacy.cs:85-128`, `ClientSession.AvatarLegacy.cs:109-126`). The viewer's
  BornOn-to-date conversion is local presentation; the library keeps the wire string.
- `AvatarGroupsReply` — the viewer registers the handler but only logs it
  (`llavatarpropertiesprocessor.cpp:525-537`, registered at `llstartup.cpp:3059`); it applies no
  state. The library parses and publishes the groups (`SimMessages.AvatarLegacy.cs:49-83`,
  `ClientSession.AvatarLegacy.cs:69-107`), which is additive.
- `AvatarInterestsReply` — the viewer registers an intentionally empty handler
  (`llavatarpropertiesprocessor.cpp:414-427`, registered at `llstartup.cpp:3058`). The library has
  no parser and ignores the message, matching the absence of applied state.
- `AvatarNotesUpdate` — no current viewer sender or handler exists; only the template
  (`scripts/messages/message_template.msg:4044-4060`) defines it. Current notes editing uses
  `saveAgentUserInfoCoro` / the AgentProfile capability (`llpanelprofile.cpp:2314-2318`). The
  library also writes notes through AgentProfile (`ClientSession.ResidentProfileEdit.cs:61,125-140`).
- `AvatarInterestsUpdate` — no current viewer sender or handler exists; only the template
  (`scripts/messages/message_template.msg:4004-4022`) defines it. There is no interests UI or
  library API. There is no viewer behavior to reproduce.
- `EventInfoRequest` — viewer sends AgentData plus EventData.EventID reliably
  (`lleventnotifier.cpp:193-204`, `llpaneleventinfo.cpp:93-104`); library codec and request path
  (`SimMessages.Events.cs:17-23`, `ClientSession.Events.cs:23-55`).
- `EventInfoReply` — viewer unpacks the full event record and notifies the panel
  (`lleventnotifier.cpp:207-212,296-335`, registered at `llstartup.cpp:3110`); library parser,
  agent validation and event publication (`SimMessages.Events.cs:32-60`,
  `ClientSession.Events.cs:66-79`). The viewer's local 5-minute alert timer is UI-only.
- `EventNotificationAddRequest` / `EventNotificationRemoveRequest` — viewer sends AgentData plus
  EventData.EventID reliably and expects no reply (`lleventnotifier.cpp:284-295`); library sends
  the same body and completes on send (`SimMessages.Events.cs:25-29`,
  `ClientSession.Events.cs:58-64`).

## Biggest gaps

1. **Classified management is absent.** `ClassifiedInfoUpdate` and `ClassifiedDelete` have no
   message id, codec or API, so a headless client cannot create, edit or delete classifieds.
2. **`PlacesQuery`/`PlacesReply` are absent.** The viewer's post-login owned-parcel query and the
   land-holdings/group-land listing paths have no library equivalent.
3. **`DirClassifiedQuery` is malformed on the wire.** `QueryFlags` is U8 instead of U32, shifting
   every following field.
4. **Directory query flags do not mirror the viewer.** Event search uses `DFQ_EVENTS` instead of
   `DFQ_DATE_EVENTS` and does not build the date/category text; groups and people carry different
   inclusion/sort bits; places always include mature and cannot include adult.
5. **`AgentDataUpdate` discards applied state.** Only the active group id is surfaced; title,
   powers and name are never exposed or cleared.
6. **`GenericMessage` dispatches only `PushExpEnvironment`.** `emptymutelist` and
   `BulkUpdateInventory` are ignored on the UDP path, AgentID is not validated, and the sender
   cannot carry an invoice or an empty-list parameter block.
7. **Directory reply statuses are lost when there are no rows.** Places, events and classifieds
   discard the parsed `StatusData`, turning banned-word/empty statuses into ordinary empty results.
8. **Avatar-picker UDP fallback is absent.** Only the `AvatarPickerSearch` capability path exists.
9. **Minor validation divergence.** People, groups, places, events and classified reply parsers
   return null-id rows that the viewer filters out.

## Notes and limitations

- `AvatarGroupsReply` and `AvatarInterestsReply` are counted as fully implemented because the
  viewer registers them but applies nothing: one only logs, the other is an empty no-op. The library
  parses the groups reply and ignores the interests reply; neither adds or loses viewer-visible
  state.
- `AvatarNotesUpdate` and `AvatarInterestsUpdate` are template-only. The viewer writes notes through
  AgentProfile now, and the interests UI is gone. The library matches the modern path and does not
  implement the obsolete UDP messages; this is not a parity deficiency.
- The `DirClassifiedQuery` flags defect is independent of the packed bit values, which do match
  `pack_classified_flags_request` (`llclassifiedflags.cpp:39-48`). Only the wire field width is
  wrong.
- `PickInfoUpdate` leaves `ParcelID` empty and `SortOrder` zero, matching the viewer's only caller
  and the template comment that the simulator fills/replaces ParcelID.
- This audit did not run the test suite or a live grid session. All findings are source traces at
  the stated revision. The generated coverage matrix remains a separate inventory and was not used
  as proof of viewer use.
