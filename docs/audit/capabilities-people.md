# HTTP capabilities audit: social, profile, groups and experiences

Date: 2026-11-28.

Reference checkout: `D:\libs\viewer`, revision `8d33f671515dbc14cc15b10038c5afe21be0a99d`
(read-only). Source-to-source parity only; no rendering or UI-only effects are in scope.

The 34 capabilities below are audited from the viewer's actual consumers (a seed-list name
alone is not evidence), then traced through the library's request construction, response
parsing, validation, readback, error branches and applied state. The machine-readable
ledger is `docs/audit/capabilities-people.json`.

## Summary

| Result | Count |
|---|---|
| Fully implemented | 12 |
| Missing behavior | 22 |

Unimplemented capabilities: `AgentState` and `GroupExperiences` (both seed-granted but with
no library method). `IsExperienceContributor` has no viewer consumer beyond seed registration
and is recommended for out-of-scope treatment. `GroupExperiences` is already tracked as needing
a group id.

## Results

| Capability | Viewer consumer(s) | Library implementation | Value |
|---|---|---|---|
| `AbuseCategories` | `llfloaterreporter.cpp:215-235,416-470` | `ClientSession.CapabilityExtras.cs:20-43` | Fully implemented. |
| `ProductInfoRequest` | `llproductinforequest.cpp:40-80` | `ClientSession.CapabilityExtras.cs:45-67` | Fully implemented. |
| `ServerReleaseNotes` | `llfloaterabout.cpp:213-287`; `llviewerregion.cpp:397,3726-3737` | `ClientSession.CapabilityExtras.cs:69-79`; `GridHttp.cs:215-258` | Missing: `Location` header not exposed. |
| `UserInfo` | `llagent.cpp:4753-4803,4826-4855` | `ClientSession.CapabilityExtras.cs:81-116` | Missing: GET `success`/`message` ignored. |
| `AgentProfile` | `llavatarpropertiesprocessor.cpp:118-128,266-361`; `llpanelavatar.cpp:125-171`; `llfloaterpreference.cpp:429-470`; `llpanelprofile.cpp:1831-1849` | `GridHttp.AgentProfile.cs:36-104`; `ClientSession.ResidentProfile.cs:7-13`; `ClientSession.ResidentProfileEdit.cs:118-183`; `ClientSession.ProfileImage.cs:21-46` | Fully implemented. |
| `AgentPreferences` | `llvoavatarself.cpp:2818-2851`; `llstartup.cpp:2678`; `llfloaterperms.cpp:174-175,210-258` | `ClientSession.Avatar.cs:68-114` | Missing: default object permissions and a hover-height setter. |
| `AgentState` | `llpathfindingmanager.cpp:358-387,539-564` | none (`RegionCapabilities.cs:28` seed only) | Missing: no implementation; recommend out of scope. |
| `AvatarPickerSearch` | `llfloateravatarpicker.cpp:409-475,479-580,747-790` | `GridHttp.ResidentSearch.cs:15-82`; `GridHttp.DisplayNames.cs:68-79` | Missing: empty display-name rows and HTTP 400 bodies. |
| `GetDisplayNames` | `llappviewer.cpp:5971-6000`; `llavatarnamecache.cpp:223-302,349-414`; `llavatarname.cpp:108-125` | `GridHttp.DisplayNames.cs:5-30,68-79` | Missing: batching, `bad_ids`, empty display-name fallback. |
| `SetDisplayName` | `llviewerdisplayname.cpp:59-125,128-223` | `GridHttp.DisplayNames.cs:32-42`; `ClientSession.DisplayNames.cs:147-235` | Missing: 409 recovery and current-language header. |
| `ChatSessionRequest` | `llimview.cpp:428-516,518-591,634-718,2288-2335,3160-3245,4225-4245,4425-4445`; `llfloaterimsession.cpp:1206-1245`; `llspeakers.cpp:822-947` | `ClientSession.Conversations.cs:69-125` | Missing: most verbs, alt params, fallback and accept readback. |
| `AcceptFriendship` | `llviewermessage.cpp:163-205,256-303`; `llimprocessing.cpp:1550-1560` | `GridHttp.FriendshipCapability.cs:10-16`; `ClientSession.MessageOffers.cs:159-169` | Fully implemented. |
| `DeclineFriendship` | `llviewermessage.cpp:208-250,305-340` | `GridHttp.FriendshipCapability.cs:22-27`; `ClientSession.MessageOffers.cs:172-182` | Fully implemented. |
| `AcceptGroupInvite` | `llviewermessage.cpp:584-670`; `llimprocessing.cpp:1557-1559` | `GridHttp.GroupInvite.cs:10-34`; `ClientSession.MessageOffers.cs:195-205` | Fully implemented. |
| `DeclineGroupInvite` | `llviewermessage.cpp:584-670` | `GridHttp.GroupInvite.cs:10-34`; `ClientSession.MessageOffers.cs:195-205` | Fully implemented. |
| `GroupAPIv1` | `llgroupmgr.cpp:2048-2125,2128-2170,2174-2205` | `ClientSession.Groups.cs:45-72` | Missing: ban dates and POST result/update refresh. |
| `GroupMemberData` | `llgroupmgr.cpp:2211-2310,2328-2410` | `ClientSession.Groups.cs:157-216`; `SecondLifeClient.Groups.cs:18` | Missing: sort keys and most member fields. |
| `HomeLocation` | `llagent.cpp:2576-2672` | `GridHttp.AgentSettings.cs:54-77`; `ClientSession.AgentSettings.cs:17-24` | Missing: echoed position not read or applied. |
| `UpdateAgentInformation` | `llagent.cpp:2946-3011` | `GridHttp.AgentSettings.cs:29-47` | Fully implemented. |
| `UpdateAgentLanguage` | `llagentlanguage.cpp:56-71` | `GridHttp.AgentSettings.cs:14-23` | Fully implemented. |
| `ReadOfflineMsgs` | `llimprocessing.cpp:1546-1572,1574-1712` | `GridHttp.OfflineMessages.cs:19-141`; `ClientSession.OfflineMessages.cs:10-31` | Missing: bucket bytes, metadata, session-id fallback, empty reply. |
| `PersistentChatConversationsRequest` | `llchatservicehistory.cpp:67-68,355-365`; `llchatservicehistorycore.cpp:1139-1192` | `GridHttp.PersistentChat.cs:35-57` | Missing: viewer response validation. |
| `PersistentChatHistoryRequest` | `llchatservicehistory.cpp:1380-1445`; `llchatservicehistorycore.cpp:1197-1270` | `GridHttp.PersistentChat.cs:63-113` | Missing: limit/cursor echo and page ordering validation. |
| `ExperiencePreferences` | `llexperiencecache.cpp:754-849`; `llfloaterexperienceprofile.cpp:883-897` | `GridHttp.Experiences.cs:74-102` | Missing: PUT/DELETE reply readback. |
| `FindExperienceByName` | `llexperiencecache.cpp:87,635-663` | `GridHttp.Experiences.cs:12,28-34` | Missing: wrong page size (20 vs 30). |
| `GetExperienceInfo` | `llexperiencecache.cpp:326-380` | `GridHttp.Experiences.cs:15-25,163-185` | Missing: batching/page size and `error_ids`. |
| `GetExperiences` | `llfloaterexperiences.cpp:135-158,363-412` | `GridHttp.Experiences.cs:40-44` | Fully implemented. |
| `AgentExperiences` | `llfloaterexperiences.cpp:155,241-262,296-312,344-386` | `GridHttp.Experiences.cs:46-50`; `ExperiencesClient.cs:26-30` | Missing: purchase POST and `purchase` field. |
| `GetAdminExperiences` | `llfloaterexperiences.cpp:152-153,270-285` | `GridHttp.Experiences.cs:52-56` | Fully implemented. |
| `GetCreatorExperiences` | `llfloaterexperiences.cpp:153,270-285`; `llcompilequeue.cpp:558-570`; `llpreviewscript.cpp:1583-1600` | `GridHttp.Experiences.cs:58-62` | Fully implemented. |
| `IsExperienceAdmin` | `llfloaterexperienceprofile.cpp:901-925` | `GridHttp.Experiences.cs:105-114` | Missing: reads `admin`, viewer reads `status`. |
| `IsExperienceContributor` | seed only: `llviewerregion.cpp:3294` | `GridHttp.Experiences.cs:117-126` | Missing: unused in viewer; recommend out of scope. |
| `RegionExperiences` | `llexperiencecache.cpp:708-751`; `llfloaterregioninfo.cpp:295-305,3121-3135,3277-3289` | `GridHttp.Experiences.cs:64-68,127-131` | Missing: wrong GET key and no POST setter. |
| `GroupExperiences` | `llexperiencecache.cpp:666-704`; `llpanelgroupexperiences.cpp:70-118` | none (`RegionCapabilities.cs:36` seed only) | Missing: no implementation. |

## Deficiency detail

### ServerReleaseNotes
- The viewer expects the redirect target in the `Location` response header
  (`llfloaterabout.cpp:238-241,270`). `GetServerReleaseNotesAsync` returns only status and
  body, and `CapabilityResponse` exposes no response headers
  (`ClientSession.CapabilityExtras.cs:74-79`; `GridHttp.Capabilities.cs:234-258`).
- The viewer disables TLS peer verification for this request because the redirect target has
  an untrusted certificate (`llfloaterabout.cpp:239`); the library always uses the default
  validating handler (`GridHttp.cs:16-35`).

### UserInfo
- The viewer rejects a GET whose `success` is false and logs `message`
  (`llagent.cpp:4781-4789`); `GetUserInfoAsync` never checks `success` or `message` and
  returns an all-empty record (`ClientSession.CapabilityExtras.cs:81-94`).

### AgentPreferences
- Default object permissions: the viewer POSTs
  `default_object_perm_masks.{Group,Everyone,NextOwner}` with up to five retries five seconds
  apart (`llfloaterperms.cpp:174-175,210-258`). The library has no such request and no retry
  branch; its only `AgentPreferences` use is hover height (`ClientSession.Avatar.cs:68-114`).
- Hover height: the viewer sends the avatar's current offset at login and when it changes
  (`llstartup.cpp:2678`; `llvoavatarself.cpp:2818-2851`). The library posts a hardcoded 0 at
  region start and exposes no setter (`ClientSession.Avatar.cs:88-100`).

### AgentState
- No library implementation. The viewer GETs the capability and reads the boolean
  `can_modify_navmesh` (`llpathfindingmanager.cpp:358-387,539-564`); the library has only the
  seed name (`LibFopSLop.Protocol/Http/RegionCapabilities.cs:28`).
- The only viewer consumer is the pathfinding navmesh editor, which this client does not
  implement; recommend marking this capability out of scope (`docs/protocol-notes.md:715`).

### AvatarPickerSearch
- An agent row with an empty `display_name` must fall back to `username`
  (`llavatarname.cpp:121-124`). `ReadName` returns null and `SearchResidentsAsync` throws
  `InvalidCapabilityResponse` for such a resident (`GridHttp.DisplayNames.cs:68-75`;
  `GridHttp.ResidentSearch.cs:49-57`).
- The viewer accepts an HTTP 400 response body and still reads `failure_reason` or `agents`
  from it (`llfloateravatarpicker.cpp:425-431,462-468`); the library throws `HttpFailure`
  on any non-2xx status (`GridHttp.cs:248-251`).

### GetDisplayNames
- The viewer batches lookups as repeated `ids=` parameters up to a 4096-character URL
  (`llavatarnamecache.cpp:378-414`); `GetDisplayNameAsync` sends exactly one `ids=` parameter
  (`GridHttp.DisplayNames.cs:5-16`).
- `bad_ids` rows are routed to the legacy name-resolution path
  (`llavatarnamecache.cpp:250-275`); the library throws `InvalidCapabilityResponse` when the
  requested id is absent from `agents` (`GridHttp.DisplayNames.cs:18-29`).
- An empty `display_name` must fall back to `username` (`llavatarname.cpp:121-124`);
  `ReadName` rejects the row (`GridHttp.DisplayNames.cs:68-75`).

### SetDisplayName
- An HTTP 409 Conflict reply must flush the cached name, re-request it and invalidate name
  tags (`llviewerdisplayname.cpp:149-157`); the library maps every non-200 reply to `Rejected`
  and never re-reads the name (`ClientSession.DisplayNames.cs:215-221`).
- The viewer sends the current UI language in `Accept-Language`
  (`llviewerdisplayname.cpp:110-113`); `PostDisplayNameAsync` hardcodes `en`
  (`GridHttp.DisplayNames.cs:40`).

### ChatSessionRequest
- Verbs absent: `start p2p voice` (`llimview.cpp:479-516`), `invite`
  (`llfloaterimsession.cpp:1220-1234`), `mute update` and `session update`
  (`llspeakers.cpp:822-861,933-947`), `fetch history` (`llimview.cpp:634-655`), and
  `decline invitation`/`decline p2p voice` (`llimview.cpp:3213-3245`). `PostConferenceAsync`
  only ever sends `start conference` or `accept invitation`
  (`ClientSession.Conversations.cs:69-125`).
- `start conference` and `start p2p voice` include `alt_params.voice_server_type`
  (`llimview.cpp:439-449,488-498`); the library body has only `params`, `method` and
  `session-id` (`ClientSession.Conversations.cs:84-88,119-125`).
- HTTP 400 on `start conference`/`start p2p voice` falls back to the legacy UDP conference
  (`llimview.cpp:456-470,503-516`); the library throws (`GridHttp.cs:248-251`).
- The `accept invitation` reply body carries the session speaker/session state
  (`llimview.cpp:552-579`); `AcceptConferenceAsync` marks the session joined without parsing
  the reply (`ClientSession.Conversations.cs:97-117`).

### GroupAPIv1
- Ban entries carry `ban_date`, which the viewer stores (`llgroupmgr.cpp:2198-2201`);
  `GetGroupBansAsync` returns only ids and ignores the entry maps
  (`ClientSession.Groups.cs:53-61`).
- The POST reply's `ban_list` is applied and a `BAN_UPDATE` request triggers a follow-up GET
  (`llgroupmgr.cpp:2115-2124`); `SetGroupBanAsync` discards the reply and has no update or
  readback (`ClientSession.Groups.cs:67-72`).

### GroupMemberData
- Request: the viewer sends `sort_column` and `sort_descending`
  (`llgroupmgr.cpp:2235-2241`); the library body sends only `group_id`, `page_size` and
  `page_start` (`ClientSession.Groups.cs:189-198`).
- Response: the viewer applies `defaults.default_powers`, member `powers`,
  `donated_square_meters` and `last_login` (`llgroupmgr.cpp:2349-2408`); `GroupMember`
  exposes only id, owner and title (`SecondLifeClient.Groups.cs:18`;
  `ClientSession.Groups.cs:199-216`).
- The default title is `titles[0]` when a member has no title (`llgroupmgr.cpp:2357,2365`);
  the library uses an empty string (`ClientSession.Groups.cs:201-214`).
- When the capability is absent the viewer falls back to UDP `GroupMembersRequest`
  (`llgroupmgr.cpp:2294-2299`); the library surfaces `CapabilityNotGranted`
  (`GridHttp.Capabilities.cs:21`).

### HomeLocation
- The viewer requires the echoed `HomeLocation.LocationPos` and applies it as the new home
  position (`llagent.cpp:2645-2672`). `SetHomeLocationAsync` parses only `success` and never
  reads the echoed position or stores it (`GridHttp.AgentSettings.cs:65-76`;
  `ClientSession.AgentSettings.cs:17-24`).

### ReadOfflineMsgs
- `binary_bucket` bytes are dropped; only their length is kept
  (`llimprocessing.cpp:1659-1667,1697-1712`; `GridHttp.OfflineMessages.cs:82-84,85-99`).
- `metadata` is parsed and passed to message processing (`llimprocessing.cpp:1680-1685`);
  the record has no metadata field (`GridHttp.OfflineMessages.cs:6-8`).
- A null `transaction-id` with `IM_FROM_TASK` must fall back to `asset_id` as the session id
  (`llimprocessing.cpp:1687-1691`); the library exposes both fields but computes no session
  id (`GridHttp.OfflineMessages.cs:94-95`).
- An empty body or empty map means there are no messages
  (`llimprocessing.cpp:1593-1599`); the library throws `InvalidCapabilityResponse` unless the
  body is an empty array (`GridHttp.OfflineMessages.cs:38-54`).

### PersistentChatConversationsRequest
- The viewer rejects the whole list unless every row has a known `conversation_type`
  (`direct`, `group` or `adhoc`), a bounded `conversation_id`, a canonical
  `other_participant_id`, a time-UUID `last_msg_id` matching the derived direct conversation
  id, and no more than 10,000 rows (`llchatservicehistorycore.cpp:1139-1192`).
  `GetPersistentChatConversationsAsync` accepts any map with four string/UUID fields and
  applies no size, type or derivation checks (`GridHttp.PersistentChat.cs:38-56`).

### PersistentChatHistoryRequest
- The viewer requires the reply to echo `limit` 100 and the exact `before_msg_id` cursor, and
  validates a strictly descending UUIDv1 message sequence, the dialog type, from-id
  membership and text bounds (`llchatservicehistorycore.cpp:1197-1270`). The library checks
  only the conversation id echo and row field types, and reads but does not compare the
  echoed limit or cursor (`GridHttp.PersistentChat.cs:84-112,129-132`).

### ExperiencePreferences
- The viewer applies the permission returned by the PUT/DELETE reply
  (`llmessage/llexperiencecache.cpp:833-848`; `llfloaterexperienceprofile.cpp:883-897`).
  `SetExperiencePreferenceAsync` and `ForgetExperiencePreferenceAsync` discard the reply body
  (`GridHttp.Experiences.cs:85-102`), so the mutation readback requires an extra GET.

### FindExperienceByName
- The viewer searches with `page_size=30` (`llexperiencecache.cpp:87,641`); the library sends
  `ExperienceSearchPageSize = 20` (`GridHttp.Experiences.cs:12,32`).

### GetExperienceInfo
- The viewer batches up to 81 `public_id` parameters with `page_size=81`
  (`llexperiencecache.cpp:352-371`); the library always sends one id with `page_size=1`
  (`GridHttp.Experiences.cs:22-23`).
- The viewer processes `error_ids` from the reply and marks those experiences invalid/missing
  (`llexperiencecache.cpp:308-325`); `ReadExperienceRowsAsync` reads only `experience_keys`
  (`GridHttp.Experiences.cs:163-185`).

### AgentExperiences
- The viewer also POSTs an empty body to acquire/purchase an experience and then reads the
  updated `experience_ids` and the `purchase` flag
  (`llfloaterexperiences.cpp:241-262,344-386`). The library exposes only the GET and has no
  acquire verb or `purchase` field (`GridHttp.Experiences.cs:46-50`;
  `ExperiencesClient.cs:26-30`).

### IsExperienceAdmin
- The viewer reads the boolean `status` field (`llfloaterexperienceprofile.cpp:919`);
  `IsExperienceAdminAsync` reads an `admin` field instead
  (`GridHttp.Experiences.cs:108-113`), so a viewer-shaped reply is reported false.

### IsExperienceContributor
- The capability has no viewer consumer beyond seed registration
  (`llviewerregion.cpp:3294`); there is no viewer behavior to match. Recommend marking it out
  of scope; the library's `contributor` response key is unverified
  (`GridHttp.Experiences.cs:117-126`).

### RegionExperiences
- GET: the viewer reads `allowed`, `blocked`, `trusted` and `default`
  (`llfloaterregioninfo.cpp:3121-3135`); `GetRegionExperiencesAsync` reads
  `experience_ids` (`GridHttp.Experiences.cs:64-68,127-131`), so viewer-shaped replies yield
  an empty list.
- POST: the viewer updates the region lists with `{allowed, blocked, trusted}`
  (`llexperiencecache.cpp:714-744`; `llfloaterregioninfo.cpp:3277-3289`); the library has no
  setter.

### GroupExperiences
- No library implementation: the viewer GETs `<cap>?<group id>` and reads `experience_ids`
  (`llexperiencecache.cpp:678-704`; `llpanelgroupexperiences.cpp:70-77`).
  `GridHttp.Experiences.cs` has no GroupExperiences method and only the seed name exists
  (`RegionCapabilities.cs:36`). Already tracked as needing a group id in
  `docs/udp-message-coverage.md:670`.

## Biggest gaps

1. `ChatSessionRequest` covers only conference start and invitation accept; the viewer's
   p2p-voice, invite, moderation (`mute update`/`session update`), history-fetch and decline
   verbs are absent, as are `alt_params`, the HTTP 400 legacy fallback and the accept-reply
   speaker state.
2. Experience capabilities: `GroupExperiences` and the `AgentExperiences` acquisition POST
   are unimplemented; `RegionExperiences` reads the wrong reply key and has no setter;
   `IsExperienceAdmin` reads `admin` instead of `status`; `FindExperienceByName` uses page
   size 20 instead of 30; `GetExperienceInfo` drops `error_ids` and does not batch.
3. `ReadOfflineMsgs` loses the `binary_bucket` payload and `metadata`, never computes the
   `IM_FROM_TASK` session id, and rejects the empty reply the viewer treats as "no messages".
4. `GetDisplayNames`/`AvatarPickerSearch` cannot represent residents whose `display_name` is
   empty (the viewer falls back to `username`), and `GetDisplayNames` omits batched ids,
   `bad_ids` and the viewer's HTTP 400 handling.
5. `ServerReleaseNotes` cannot return the `Location` header, which is the entire result the
   viewer reads; `AgentPreferences` lacks the default-object-permissions POST and any hover
   height setter; `GroupMemberData` drops sort parameters and most member fields.
6. `PersistentChatHistoryRequest`/`PersistentChatConversationsRequest` skip the viewer's
   strict page/list validation (limit and cursor echoes, UUIDv1 ordering, type and size
   bounds).

## Out of scope or tracked

- `AgentState`: used only by the pathfinding navmesh editor
  (`llpathfindingmanager.cpp:358-387,539-564`); no pathfinding feature exists in the client.
  Recommend out of scope.
- `IsExperienceContributor`: no viewer consumer beyond the seed list
  (`llviewerregion.cpp:3294`). Recommend out of scope.
- `GroupExperiences`: real viewer consumer (`llpanelgroupexperiences.cpp:70-118`) but already
  tracked in the capability TODO list because the test accounts cannot name a group.
