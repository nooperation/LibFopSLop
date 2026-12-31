using System.Numerics;
using System.Runtime.Versioning;
using System.Text.Json;
using LibFopSLop.Cli;
using LibFopSLop.Client;
using LibFopSLop.LiveTests.Features;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.LiveTests
{
    internal static class Program
    {
        [SupportedOSPlatform("windows")]
        public static async Task<int> Main(string[] args)
        {
            Guid? mutedId = null;
            if (args.Length >= 2 && args[^2] == "--mute" && Guid.TryParse(args[^1], out var id) == true && id != Guid.Empty)
            {
                mutedId = id;
                args = args[..^2];
            }

            var useSecondStart = false;
            if (args.Length >= 2 && args[^2] == "--start-profile" && args[^1] is "first" or "second")
            {
                useSecondStart = args[^1] == "second";
                args = args[..^2];
            }

            string? locationOverride = null;
            if (args.Length >= 2 && args[^2] == "--location")
            {
                locationOverride = args[^1];
                args = args[..^2];
            }

            Guid? targetId = null;
            if (args.Length >= 2 && args[^2] == "--target" && Guid.TryParse(args[^1], out var target) == true && target != Guid.Empty)
            {
                targetId = target;
                args = args[..^2];
            }

            var (botCount, feature) = args switch
            {
                [] or ["--bots", "1"] => (1, "baseline"),
                ["--bots", "2"] => (2, "baseline"),
                ["--feature", "objects"] or ["--bots", "2", "--feature", "objects"] => (2, "objects"),
                ["--feature", "object-editing"] or ["--bots", "2", "--feature", "object-editing"] => (2, "object-editing"),
                ["--feature", "object-linking"] or ["--bots", "2", "--feature", "object-linking"] => (2, "object-linking"),
                ["--feature", "object-inventory"] or ["--bots", "2", "--feature", "object-inventory"] => (2, "object-inventory"),
                ["--feature", "object-scripts"] or ["--bots", "2", "--feature", "object-scripts"] => (2, "object-scripts"),
                ["--feature", "object-script-upload"] or ["--bots", "2", "--feature", "object-script-upload"] => (2, "object-script-upload"),
                ["--feature", "object-script-source"] or ["--bots", "2", "--feature", "object-script-source"] => (2, "object-script-source"),
                ["--feature", "script-permissions"] or ["--bots", "2", "--feature", "script-permissions"] => (2, "script-permissions"),
                ["--feature", "script-dialogs"] or ["--bots", "2", "--feature", "script-dialogs"] => (2, "script-dialogs"),
                ["--feature", "rlv"] or ["--bots", "2", "--feature", "rlv"] => (2, "rlv"),
                ["--feature", "script-permission-revoke"] or ["--bots", "2", "--feature", "script-permission-revoke"] => (2, "script-permission-revoke"),
                ["--feature", "money-balance"] or ["--bots", "2", "--feature", "money-balance"] => (2, "money-balance"),
                ["--feature", "inventory-notecards"] or ["--bots", "2", "--feature", "inventory-notecards"] => (2, "inventory-notecards"),
                ["--feature", "inventory-scripts"] or ["--bots", "2", "--feature", "inventory-scripts"] => (2, "inventory-scripts"),
                ["--feature", "inventory-offers"] or ["--bots", "2", "--feature", "inventory-offers"] => (2, "inventory-offers"),
                ["--feature", "inventory-folder-offers"] or ["--bots", "2", "--feature", "inventory-folder-offers"] => (2, "inventory-folder-offers"),
                ["--feature", "object-take-copy"] or ["--bots", "2", "--feature", "object-take-copy"] => (2, "object-take-copy"),
                ["--feature", "object-rez-together"] => (2, "object-rez-together"),
                ["--feature", "object-take"] or ["--bots", "2", "--feature", "object-take"] => (2, "object-take"),
                ["--feature", "object-rez-inventory"] or ["--bots", "2", "--feature", "object-rez-inventory"] => (2, "object-rez-inventory"),
                ["--feature", "inventory-attach"] or ["--bots", "2", "--feature", "inventory-attach"] => (2, "inventory-attach"),
                ["--feature", "inventory-detach-inv"] or ["--bots", "2", "--feature", "inventory-detach-inv"] => (2, "inventory-detach-inv"),
                ["--feature", "task-inventory-insert"] or ["--bots", "2", "--feature", "task-inventory-insert"] => (2, "task-inventory-insert"),
                ["--feature", "task-save-back"] or ["--bots", "2", "--feature", "task-save-back"] => (2, "task-save-back"),
                ["--feature", "object-inventory-metadata"] or ["--bots", "2", "--feature", "object-inventory-metadata"] => (2, "object-inventory-metadata"),
                ["--feature", "object-sale-info"] or ["--bots", "2", "--feature", "object-sale-info"] => (2, "object-sale-info"),
                ["--feature", "object-drag"] or ["--bots", "2", "--feature", "object-drag"] => (2, "object-drag"),
                ["--feature", "object-surface"] or ["--bots", "2", "--feature", "object-surface"] => (2, "object-surface"),
                ["--feature", "object-shape-parameters"] or ["--bots", "2", "--feature", "object-shape-parameters"] => (2, "object-shape-parameters"),
                ["--feature", "object-extra-params"] or ["--bots", "2", "--feature", "object-extra-params"] => (2, "object-extra-params"),
                ["--feature", "object-sculpt-base"] or ["--bots", "2", "--feature", "object-sculpt-base"] => (2, "object-sculpt-base"),
                ["--feature", "object-duplicate"] or ["--bots", "2", "--feature", "object-duplicate"] => (2, "object-duplicate"),
                ["--feature", "object-derez-reject"] or ["--bots", "2", "--feature", "object-derez-reject"] => (2, "object-derez-reject"),
                ["--feature", "render-materials"] or ["--bots", "2", "--feature", "render-materials"] => (2, "render-materials"),
                ["--feature", "script-metadata"] or ["--bots", "2", "--feature", "script-metadata"] => (2, "script-metadata"),
                ["--feature", "attachment-resources"] or ["--bots", "2", "--feature", "attachment-resources"] => (2, "attachment-resources"),
                ["--feature", "interest-list"] or ["--bots", "2", "--feature", "interest-list"] => (2, "interest-list"),
                ["--feature", "object-detach"] or ["--bots", "2", "--feature", "object-detach"] => (2, "object-detach"),
                ["--feature", "object-group"] or ["--bots", "2", "--feature", "object-group"] => (2, "object-group"),
                ["--feature", "object-duplicate-ray"] or ["--bots", "2", "--feature", "object-duplicate-ray"] => (2, "object-duplicate-ray"),
                ["--feature", "agent-pause"] or ["--bots", "2", "--feature", "agent-pause"] => (2, "agent-pause"),
                ["--feature", "object-ownership"] or ["--bots", "2", "--feature", "object-ownership"] => (2, "object-ownership"),
                ["--feature", "object-properties-family"] or ["--bots", "2", "--feature", "object-properties-family"] => (2, "object-properties-family"),
                ["--feature", "sound-observation"] or ["--bots", "2", "--feature", "sound-observation"] => (2, "sound-observation"),
                ["--feature", "object-attach-drop"] or ["--bots", "2", "--feature", "object-attach-drop"] => (2, "object-attach-drop"),
                ["--feature", "simulator-features"] or ["--bots", "2", "--feature", "simulator-features"] => (2, "simulator-features"),
                ["--feature", "profile-image"] or ["--bots", "2", "--feature", "profile-image"] => (2, "profile-image"),
                ["--feature", "coarse-location"] or ["--bots", "2", "--feature", "coarse-location"] => (2, "coarse-location"),
                ["--feature", "region-diagnostics"] or ["--bots", "2", "--feature", "region-diagnostics"] => (2, "region-diagnostics"),
                ["--feature", "mute-list"] or ["--bots", "2", "--feature", "mute-list"] => (2, "mute-list"),
                ["--feature", "region-extras"] or ["--bots", "2", "--feature", "region-extras"] => (2, "region-extras"),
                ["--feature", "sim-alerts"] or ["--bots", "2", "--feature", "sim-alerts"] => (2, "sim-alerts"),
                ["--feature", "sim-notices"] or ["--bots", "2", "--feature", "sim-notices"] => (2, "sim-notices"),
                ["--feature", "event-info"] or ["--bots", "2", "--feature", "event-info"] => (2, "event-info"),
                ["--feature", "self-appearance"] or ["--bots", "2", "--feature", "self-appearance"] => (2, "self-appearance"),
                ["--feature", "nearby-chat"] or ["--bots", "2", "--feature", "nearby-chat"] => (2, "nearby-chat"),
                ["--feature", "neighbor-observation"] or ["--bots", "2", "--feature", "neighbor-observation"] => (2, "neighbor-observation"),
                ["--feature", "cross-region-walk"] or ["--bots", "2", "--feature", "cross-region-walk"] => (2, "cross-region-walk"),
                ["--feature", "gui-peer-chat"] => (1, "gui-peer-chat"),
                ["--feature", "gui-peer-mention-im"] => (1, "gui-peer-mention-im"),
                ["--feature", "gui-peer-bump"] => (1, "gui-peer-bump"),
                ["--feature", "gui-peer-bump-maps"] => (1, "gui-peer-bump-maps"),
                ["--feature", "gui-peer-sit-targets"] => (1, "gui-peer-sit-targets"),
                ["--feature", "gui-peer-sit-targets-cleanup"] => (1, "gui-peer-sit-targets-cleanup"),
                ["--feature", "gui-peer-sound"] => (1, "gui-peer-sound"),
                ["--feature", "gui-peer-voice"] => (1, "gui-peer-voice"),
                ["--feature", "gui-peer-voice-hear"] => (1, "gui-peer-voice-hear"),
                ["--feature", "gui-peer-voice-call"] => (1, "gui-peer-voice-call"),
                ["--feature", "inventory-skeleton"] => (1, "inventory-skeleton"),
                ["--feature", "library-skirt"] => (1, "library-skirt"),
                ["--feature", "gui-peer-watch"] => (1, "gui-peer-watch"),
                ["--feature", "gui-peer-walk"] => (1, "gui-peer-walk"),
                ["--feature", "gui-peer-away"] => (1, "gui-peer-away"),
                ["--feature", "gui-peer-title"] => (1, "gui-peer-title"),
                ["--feature", "gui-peer-pointat"] => (1, "gui-peer-pointat"),
                ["--feature", "gui-peer-pointat-send"] => (1, "gui-peer-pointat-send"),
                ["--feature", "gui-peer-effects"] => (1, "gui-peer-effects"),
                ["--feature", "gui-peer-reset"] => (1, "gui-peer-reset"),
                ["--feature", "gui-peer-neighbor"] => (1, "gui-peer-neighbor"),
                ["--feature", "gui-peer-teleport-request"] => (1, "gui-peer-teleport-request"),
                ["--feature", "gui-peer-friend-offer"] => (1, "gui-peer-friend-offer"),
                ["--feature", "gui-peer-console"] => (1, "gui-peer-console"),
                ["--feature", "gui-group-chat"] => (1, "gui-group-chat"),
                ["--feature", "gui-script-fixture"] => (1, "gui-script-fixture"),
                ["--feature", "gui-debug-chat-fixture"] => (1, "gui-debug-chat-fixture"),
                ["--feature", "gui-group-notice-fixture"] => (1, "gui-group-notice-fixture"),
                ["--feature", "cleanup-gui-fixtures"] => (2, "cleanup-gui-fixtures"),
                ["--feature", "notecard-recovery"] => (1, "notecard-recovery"),
                ["--feature", "chat-conference"] or ["--bots", "2", "--feature", "chat-conference"] => (2, "chat-conference"),
                ["--feature", "link-order"] or ["--bots", "2", "--feature", "link-order"] => (2, "link-order"),
                ["--feature", "object-hover-text"] or ["--bots", "2", "--feature", "object-hover-text"] => (2, "object-hover-text"),
                ["--feature", "mute-chat"] or ["--bots", "2", "--feature", "mute-chat"] => (2, "mute-chat"),
                ["--feature", "name-cache"] or ["--bots", "2", "--feature", "name-cache"] => (2, "name-cache"),
                ["--feature", "avatar-legacy-profile"] or ["--bots", "2", "--feature", "avatar-legacy-profile"] => (2, "avatar-legacy-profile"),
                ["--feature", "directory-search"] or ["--bots", "2", "--feature", "directory-search"] => (2, "directory-search"),
                ["--feature", "money-gift"] or ["--bots", "2", "--feature", "money-gift"] => (2, "money-gift"),
                ["--feature", "calling-card"] or ["--bots", "2", "--feature", "calling-card"] => (2, "calling-card"),
                ["--feature", "friendship"] or ["--bots", "2", "--feature", "friendship"] => (2, "friendship"),
                ["--feature", "friend-tracking"] or ["--bots", "2", "--feature", "friend-tracking"] => (2, "friend-tracking"),
                ["--feature", "friend-offline"] or ["--bots", "2", "--feature", "friend-offline"] => (2, "friend-offline"),
                ["--feature", "set-always-run"] or ["--bots", "2", "--feature", "set-always-run"] => (2, "set-always-run"),
                ["--feature", "agent-hide-title"] or ["--bots", "2", "--feature", "agent-hide-title"] => (2, "agent-hide-title"),
                ["--feature", "avatar-render-info"] or ["--bots", "2", "--feature", "avatar-render-info"] => (2, "avatar-render-info"),
                ["--feature", "teleport-failed"] => (1, "teleport-failed"),
                ["--feature", "teleport-cancel"] or ["--bots", "2", "--feature", "teleport-cancel"] => (2, "teleport-cancel"),
                ["--feature", "viewer-effects"] or ["--bots", "2", "--feature", "viewer-effects"] => (2, "viewer-effects"),
                ["--feature", "teleport-landmark"] or ["--bots", "2", "--feature", "teleport-landmark"] => (2, "teleport-landmark"),
                ["--feature", "teleport-lure"] or ["--bots", "2", "--feature", "teleport-lure"] => (2, "teleport-lure"),
                ["--feature", "object-metrics"] or ["--bots", "2", "--feature", "object-metrics"] => (2, "object-metrics"),
                ["--feature", "persistent-chat"] or ["--bots", "2", "--feature", "persistent-chat"] => (2, "persistent-chat"),
                ["--feature", "viewer-asset"] or ["--bots", "2", "--feature", "viewer-asset"] => (2, "viewer-asset"),
                ["--feature", "agent-profile"] or ["--bots", "2", "--feature", "agent-profile"] => (2, "agent-profile"),
                ["--feature", "region-reads"] or ["--bots", "2", "--feature", "region-reads"] => (2, "region-reads"),
                ["--feature", "task-notecard-save"] or ["--bots", "2", "--feature", "task-notecard-save"] => (2, "task-notecard-save"),
                ["--feature", "gesture-save"] or ["--bots", "2", "--feature", "gesture-save"] => (2, "gesture-save"),
                ["--feature", "gesture-trigger"] or ["--bots", "2", "--feature", "gesture-trigger"] => (2, "gesture-trigger"),
                ["--feature", "material-save"] or ["--bots", "2", "--feature", "material-save"] => (2, "material-save"),
                ["--feature", "settings-save"] or ["--bots", "2", "--feature", "settings-save"] => (2, "settings-save"),
                ["--feature", "task-special-save"] or ["--bots", "2", "--feature", "task-special-save"] => (2, "task-special-save"),
                ["--feature", "material-inspect"] or ["--bots", "2", "--feature", "material-inspect"] => (2, "material-inspect"),
                ["--feature", "gesture-inspect"] or ["--bots", "2", "--feature", "gesture-inspect"] => (2, "gesture-inspect"),
                ["--feature", "agent-settings"] or ["--bots", "2", "--feature", "agent-settings"] => (2, "agent-settings"),
                ["--feature", "pathfinding-reads"] => (1, "pathfinding-reads"),
                ["--feature", "inventory-thumbnail"] => (1, "inventory-thumbnail"),
                ["--feature", "library-copy"] => (1, "library-copy"),
                ["--feature", "environment-legacy"] => (1, "environment-legacy"),
                ["--feature", "notecard-copy"] => (1, "notecard-copy"),
                ["--feature", "group-reads"] => (1, "group-reads"),
                ["--feature", "group-mutations"] => (1, "group-mutations"),
                ["--feature", "group-role-changes"] or ["--bots", "2", "--feature", "group-role-changes"] => (2, "group-role-changes"),
                ["--feature", "agent-preferences"] or ["--bots", "2", "--feature", "agent-preferences"] => (2, "agent-preferences"),
                ["--feature", "experiences"] or ["--bots", "2", "--feature", "experiences"] => (2, "experiences"),
                ["--feature", "group-invite-offline"] or ["--bots", "2", "--feature", "group-invite-offline"] => (2, "group-invite-offline"),
                ["--feature", "offline-friendship"] or ["--bots", "2", "--feature", "offline-friendship"] => (2, "offline-friendship"),
                ["--feature", "offline-friendship-live"] or ["--bots", "2", "--feature", "offline-friendship-live"] => (2, "offline-friendship-live"),
                ["--feature", "offline-friendship-decline"] or ["--bots", "2", "--feature", "offline-friendship-decline"] => (2, "offline-friendship-decline"),
                ["--feature", "use-cached-mute-list"] => (1, "use-cached-mute-list"),
                ["--feature", "xfer-abort"] => (1, "xfer-abort"),
                ["--feature", "parcel-object-owners"] => (1, "parcel-object-owners"),
                ["--feature", "parcel-after-teleport"] => (1, "parcel-after-teleport"),
                ["--feature", "model-quote"] => (2, "model-quote"),
                ["--feature", "parcel-after-far-teleport"] => (1, "parcel-after-far-teleport"),
                ["--feature", "neighbours-after-far-teleport"] => (1, "neighbours-after-far-teleport"),
                ["--feature", "neighbours-reopened"] => (1, "neighbours-reopened"),
                ["--feature", "camera-constraint"] or ["--bots", "2", "--feature", "camera-constraint"] => (2, "camera-constraint"),
                ["--feature", "capability-audit"] or ["--bots", "2", "--feature", "capability-audit"] => (2, "capability-audit"),
                ["--feature", "capability-extras"] or ["--bots", "2", "--feature", "capability-extras"] => (2, "capability-extras"),
                ["--feature", "object-buy"] or ["--bots", "2", "--feature", "object-buy"] => (2, "object-buy"),
                ["--feature", "parcel-read"] or ["--bots", "2", "--feature", "parcel-read"] => (2, "parcel-read"),
                ["--feature", "land-query"] or ["--bots", "2", "--feature", "land-query"] => (2, "land-query"),
                ["--feature", "parcel-info"] or ["--bots", "2", "--feature", "parcel-info"] => (2, "parcel-info"),
                ["--feature", "voice-provision"] => (1, "voice-provision"),
                ["--feature", "voice-ice"] => (1, "voice-ice"),
                ["--feature", "voice-listen"] => (2, "voice-listen"),
                ["--feature", "voice-session"] => (2, "voice-session"),
                ["--feature", "offline-messages"] or ["--bots", "2", "--feature", "offline-messages"] => (2, "offline-messages"),
                ["--feature", "asset-upload"] or ["--bots", "2", "--feature", "asset-upload"] => (2, "asset-upload"),
                ["--feature", "asset-upload-sound"] or ["--bots", "2", "--feature", "asset-upload-sound"] => (2, "asset-upload-sound"),
                ["--feature", "profile-picks-classifieds"] or ["--bots", "2", "--feature", "profile-picks-classifieds"] => (2, "profile-picks-classifieds"),
                ["--feature", "environment-eep"] or ["--bots", "2", "--feature", "environment-eep"] => (2, "environment-eep"),
                ["--feature", "group-account"] or ["--bots", "2", "--feature", "group-account"] => (2, "group-account"),
                ["--feature", "group-notice-detail"] or ["--bots", "2", "--feature", "group-notice-detail"] => (2, "group-notice-detail"),
                ["--feature", "object-media"] or ["--bots", "2", "--feature", "object-media"] => (2, "object-media"),
                ["--feature", "pbr-material"] or ["--bots", "2", "--feature", "pbr-material"] => (2, "pbr-material"),
                ["--feature", "teleport-remote"] or ["--bots", "2", "--feature", "teleport-remote"] => (2, "teleport-remote"),
                ["--feature", "object-pay-price"] or ["--bots", "2", "--feature", "object-pay-price"] => (2, "object-pay-price"),
                ["--feature", "object-camera"] or ["--bots", "2", "--feature", "object-camera"] => (2, "object-camera"),
                ["--feature", "object-undo"] or ["--bots", "2", "--feature", "object-undo"] => (2, "object-undo"),
                ["--feature", "object-create-ray"] or ["--bots", "2", "--feature", "object-create-ray"] => (2, "object-create-ray"),
                ["--feature", "smoke-simulators"] or ["--bots", "2", "--feature", "smoke-simulators"] => (2, "smoke-simulators"),
                ["--feature", "parity-audit"] or ["--bots", "2", "--feature", "parity-audit"] => (2, "parity-audit"),
                ["--feature", "object-physics"] or ["--bots", "2", "--feature", "object-physics"] => (2, "object-physics"),
                ["--feature", "object-click-action"] or ["--bots", "2", "--feature", "object-click-action"] => (2, "object-click-action"),
                ["--feature", "task-inventory-copy"] or ["--bots", "2", "--feature", "task-inventory-copy"] => (2, "task-inventory-copy"),
                ["--feature", "personal-script-upload"] or ["--bots", "2", "--feature", "personal-script-upload"] => (2, "personal-script-upload"),
                ["--feature", "personal-task-script"] or ["--bots", "2", "--feature", "personal-task-script"] => (2, "personal-task-script"),
                ["--feature", "personal-task-notecard"] or ["--bots", "2", "--feature", "personal-task-notecard"] => (2, "personal-task-notecard"),
                ["--feature", "script-controls"] or ["--bots", "2", "--feature", "script-controls"] => (2, "script-controls"),
                ["--feature", "teleport-local"] or ["--bots", "2", "--feature", "teleport-local"] => (2, "teleport-local"),
                ["--feature", "object-script-control"] or ["--bots", "2", "--feature", "object-script-control"] => (2, "object-script-control"),
                ["--feature", "object-inventory-removal"] or ["--bots", "2", "--feature", "object-inventory-removal"] => (2, "object-inventory-removal"),
                ["--feature", "object-touch"] or ["--bots", "2", "--feature", "object-touch"] => (2, "object-touch"),
                ["--feature", "object-seating"] or ["--bots", "2", "--feature", "object-seating"] => (2, "object-seating"),
                ["--feature", "object-seat-approach"] or ["--bots", "2", "--feature", "object-seat-approach"] => (2, "object-seat-approach"),
                ["--feature", "animations"] or ["--bots", "2", "--feature", "animations"] => (2, "animations"),
                ["--feature", "map-region"] or ["--bots", "2", "--feature", "map-region"] => (2, "map-region"),
                ["--feature", "map-layers"] => (1, "map-layers"),
                ["--feature", "flight-movement"] => (1, "flight-movement"),
                ["--feature", "walk-to"] => (1, "walk-to"),
                ["--feature", "outfit-links"] => (1, "outfit-links"),
                ["--feature", "inventory-links"] => (1, "inventory-links"),
                ["--feature", "inventory-flags-folders"] => (1, "inventory-flags-folders"),
                ["--feature", "outfit-update"] => (1, "outfit-update"),
                ["--feature", "active-group"] => (1, "active-group"),
                ["--feature", "group-chat"] or ["--bots", "2", "--feature", "group-chat"] => (2, "group-chat"),
                ["--feature", "resident-search"] or ["--bots", "2", "--feature", "resident-search"] => (2, "resident-search"),
                ["--feature", "resident-profile"] or ["--bots", "2", "--feature", "resident-profile"] => (2, "resident-profile"),
                ["--feature", "resident-profile-edit"] or ["--bots", "2", "--feature", "resident-profile-edit"] => (2, "resident-profile-edit"),
                ["--feature", "resident-firstlife-edit"] or ["--bots", "2", "--feature", "resident-firstlife-edit"] => (2, "resident-firstlife-edit"),
                ["--feature", "resident-notes"] or ["--bots", "2", "--feature", "resident-notes"] => (2, "resident-notes"),
                ["--feature", "resident-hide-age"] or ["--bots", "2", "--feature", "resident-hide-age"] => (2, "resident-hide-age"),
                ["--feature", "resident-search-visibility"] or ["--bots", "2", "--feature", "resident-search-visibility"] => (2, "resident-search-visibility"),
                _ => (0, ""),
            };

            if (botCount == 0
                || (useSecondStart == true && feature == "baseline")
                || (locationOverride is not null && string.IsNullOrWhiteSpace(locationOverride) == true))
            {
                Console.Error.WriteLine("Usage: LibFopSLop.LiveTests [--bots 1|2] | --feature objects|object-editing|object-linking|object-inventory|object-scripts|object-script-upload|object-script-control"
                    + "|object-inventory-removal|object-touch|object-seating|parity-audit|object-seat-approach|resident-search|resident-profile|resident-profile-edit|resident-firstlife-edit|resident-notes"
                    + "|resident-hide-age|resident-search-visibility|animations|object-script-source|map-region|map-layers|outfit-links|outfit-update|inventory-links|inventory-flags-folders|inventory-detach-inv|active-group|group-chat|neighbor-observation|script-permissions|script-dialogs|rlv|script-permission-revoke|money-balance|inventory-notecards|inventory-scripts|inventory-offers|inventory-folder-offers|object-take-copy|object-take|object-rez-together|object-rez-inventory|inventory-attach|task-inventory-insert|object-inventory-metadata|object-sale-info|object-drag|object-surface|object-shape-parameters|object-extra-params|object-sculpt-base|object-duplicate|object-derez-reject|render-materials|script-metadata|attachment-resources|interest-list|object-detach|object-group|object-duplicate-ray|agent-pause|object-ownership|object-properties-family|sound-observation|object-attach-drop|simulator-features|profile-image|profile-picks-classifieds|environment-eep|group-account|object-media|pbr-material|teleport-remote|object-buy|object-pay-price|object-camera|object-undo|smoke-simulators|coarse-location|region-diagnostics|region-extras|avatar-legacy-profile|directory-search|money-gift|calling-card|friendship|friend-tracking|friend-offline|set-always-run|teleport-failed|teleport-cancel|teleport-landmark|teleport-lure|object-metrics|persistent-chat|viewer-effects|viewer-asset|agent-profile|region-reads|model-quote|task-notecard-save|gesture-save|gesture-inspect|gesture-trigger|agent-settings|agent-preferences|pathfinding-reads|inventory-thumbnail|library-copy|environment-legacy|notecard-copy|group-reads|group-mutations|group-role-changes|experiences|group-invite-offline|offline-friendship|offline-friendship-live|offline-friendship-decline|use-cached-mute-list|xfer-abort|parcel-object-owners|camera-constraint|capability-audit|capability-extras|mute-list|parcel-read|parcel-info|offline-messages|asset-upload|asset-upload-sound|object-physics|object-click-action|task-inventory-copy|personal-script-upload|personal-task-script|personal-task-notecard|script-controls|teleport-local|self-appearance|chat-conference|gui-peer-chat|gui-peer-bump|gui-peer-bump-maps|gui-peer-sit-targets|gui-peer-sit-targets-cleanup|gui-peer-sound|gui-peer-watch|gui-peer-walk|gui-peer-away|gui-peer-title|gui-peer-pointat|gui-peer-pointat-send|gui-peer-reset|gui-peer-effects|gui-peer-neighbor|gui-peer-teleport-request|gui-peer-friend-offer|gui-group-chat|flight-movement|walk-to|cross-region-walk|inventory-skeleton"
                    + " [--location REGION/X/Y/Z] [--start-profile first|second] [--mute UUID]");
                return 2;
            }
            if (OperatingSystem.IsWindows() == false)
            {
                WriteStatus("failure", "SmokeCredentialProtectionRequiresWindows");
                return 2;
            }

            // Loading the active gesture set downloads every active gesture asset serially, and real
            // accounts can have dozens (the sandbox account has 22), so that feature needs headroom on
            // top of the ordinary per-bot budget.
            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(
                65 * botCount + (feature == "baseline" ? 0 : 120) + (feature is "gesture-trigger" or "rlv" ? 180 : 0) + (feature is "gui-peer-bump-maps" or "gui-peer-sit-targets" ? 660 : 0) + (feature == "gui-peer-console" ? 1200 : 0)));

            void Cancel(object? sender, ConsoleCancelEventArgs args)
            {
                args.Cancel = true;
                shutdown.Cancel();
            }

            Console.CancelKeyPress += Cancel;
            try
            {
                return await RunAsync(botCount, feature, mutedId, targetId, useSecondStart, locationOverride, shutdown.Token);
            }
            catch (OperationCanceledException) when (shutdown.IsCancellationRequested == true)
            {
                WriteStatus("failure", "LiveTestCanceledOrTimedOut");
                return 1;
            }
            finally
            {
                Console.CancelKeyPress -= Cancel;
            }
        }

        [SupportedOSPlatform("windows")]
        private static async Task<int> RunAsync(int botCount, string feature, Guid? mutedId, Guid? targetId, bool useSecondStart, string? locationOverride, CancellationToken token)
        {
            var needsSecondProfile = botCount == 2 || feature is "gui-peer-chat" or "gui-peer-mention-im" or "gui-peer-bump" or "gui-peer-bump-maps" or "gui-peer-sit-targets" or "gui-peer-sit-targets-cleanup" or "gui-peer-sound" or "gui-peer-voice" or "gui-peer-voice-hear" or "gui-peer-voice-call" or "gui-peer-watch" or "gui-peer-walk" or "gui-peer-away" or "gui-peer-title" or "gui-peer-pointat" or "gui-peer-pointat-send" or "gui-peer-reset" or "gui-peer-effects" or "gui-peer-neighbor" or "gui-peer-teleport-request" or "gui-peer-friend-offer" or "gui-peer-console" or "gui-group-chat" or "gui-script-fixture";
            var settings = await SmokeCredentials.ReadSmokeProfilesAsync(needsSecondProfile, false, token);
            var simulators = settings.Simulators ?? Array.Empty<SmokeSimulatorProfile>();
            if (settings.Error is not null)
            {
                WriteStatus("failure", settings.Error);
                return 2;
            }
            if (settings.Migrated == true)
            {
                WriteStatus("credentials", "SmokeCredentialsProtected");
            }

            var first = settings.First;
            var second = settings.Second;
            if (first is null || (needsSecondProfile && second is null))
            {
                WriteStatus("failure", "SmokeCredentialsMissingOrInvalid");
                return 2;
            }

            var featureLocation = locationOverride ?? (useSecondStart == true ? second?.Location : first.Location);
            if (useSecondStart == true && string.IsNullOrWhiteSpace(featureLocation) == true)
            {
                WriteStatus("failure", "SecondStartLocationMissing");
                return 2;
            }

            SmokeClientProfile[] profiles = second is null ? [first] : [first, second];
            if (feature is "gui-peer-chat" or "gui-peer-mention-im" or "gui-peer-bump" or "gui-peer-bump-maps" or "gui-peer-sit-targets" or "gui-peer-sit-targets-cleanup" or "gui-peer-sound" or "gui-peer-voice" or "gui-peer-voice-hear" or "gui-peer-voice-call" or "gui-peer-watch" or "gui-peer-walk" or "gui-peer-away" or "gui-peer-title" or "gui-peer-pointat" or "gui-peer-pointat-send" or "gui-peer-reset" or "gui-peer-effects" or "gui-peer-neighbor" or "gui-peer-teleport-request" or "gui-peer-friend-offer" or "gui-peer-console" or "gui-group-chat")
            {
                // The GUI window owns the first account; this mode is only the peer that talks to it.
                profiles = [second!];
            }
            else if (feature == "gui-script-fixture")
            {
                // The fixture owns the first account; the second account is only the dialog recipient.
                profiles = [first];
            }
            if (second is not null
                && string.Equals(SmokeCredentials.NormalizeAccountName(first.Username), SmokeCredentials.NormalizeAccountName(second.Username), StringComparison.OrdinalIgnoreCase) == true)
            {
                WriteStatus("failure", "LiveTestRequiresDistinctAccounts");
                return 2;
            }

            // Nearby chat is off by default to keep logs quiet; the chat-sensitive features opt back in.
            var receiveChat = feature is "baseline" or "nearby-chat" or "mute-list" or "mute-chat" or "parity-audit" or "gui-peer-chat" or "gui-peer-watch" or "gui-peer-console" or "gesture-trigger" or "rlv";
            var clients = profiles.Select(_ => new SecondLifeClient(
                receiveNearbyChat: receiveChat, enableDisplayNames: false,
                // A simulator treats a client with a stored scene differently on a second visit, so the far route needs one.
                objectCacheOptions: feature is "parcel-after-far-teleport" or "neighbours-after-far-teleport" or "neighbours-reopened"
                    ? new ObjectCacheOptions { Directory = Path.Combine(Path.GetTempPath(), "libfopslop-live-object-cache") }
                    : null)).ToArray();
            if (mutedId is { } muted)
            {
                foreach (var client in clients)
                {
                    client.Chat.Mute(muted);
                }
            }

            using var firstPositions = clients[0].Subscribe<AvatarPositionEvent>();
            using var firstMemberships = clients[0].Subscribe<GroupMembershipEvent>();
            using var firstRegion = clients[0].Subscribe<RegionEnteredEvent>();
            var observers = clients.Select((client, index) => ObserveAsync(client, index + 1)).ToArray();
            var activeBot = 1;
            var passed = false;
            LogoutOutcome[] outcomes;
            var earlyLogouts = new LogoutOutcome?[clients.Length];

            try
            {
                for (var index = 0; index < clients.Length; index++)
                {
                    activeBot = index + 1;
                    var profile = profiles[index];
                    var location = locationOverride ?? (feature == "baseline" ? profile.Location : featureLocation);
                    await clients[index].ConnectAsync(profile.Username, profile.Credential, location ?? "last", token);
                    WriteStatus("ready", "RegionEntered", activeBot);
                }

                // Feature checks act through the first client; cleanup still reports each bot separately.
                activeBot = 1;
                if (feature is "objects" or "object-editing" or "object-linking" or "object-inventory" or "object-scripts"
                    or "object-script-upload" or "object-script-source" or "object-script-control" or "object-inventory-removal" or "object-touch" or "object-seating" or "object-seat-approach"
                    or "script-permissions" or "script-dialogs" or "script-permission-revoke" or "script-controls" or "object-take-copy" or "object-take" or "object-rez-together" or "object-rez-inventory" or "inventory-attach" or "inventory-detach-inv" or "task-inventory-insert" or "task-save-back" or "object-inventory-metadata"
                    or "object-physics" or "object-click-action" or "task-inventory-copy" or "personal-script-upload" or "personal-task-script" or "personal-task-notecard" or "object-sale-info" or "object-buy"
                    or "object-drag" or "object-surface" or "object-shape-parameters" or "object-extra-params" or "object-sculpt-base" or "object-duplicate" or "object-derez-reject" or "render-materials" or "script-metadata" or "attachment-resources" or "interest-list" or "object-detach" or "object-group" or "object-duplicate-ray" or "agent-pause" or "object-ownership" or "object-properties-family" or "sound-observation" or "object-attach-drop" or "object-media" or "pbr-material" or "object-pay-price" or "object-camera" or "object-undo" or "object-create-ray" or "camera-constraint" or "rlv")
                {
                    if (feature is "object-scripts" or "object-script-upload" or "object-script-control" or "object-touch" or "object-seating" or "script-permissions" or "script-dialogs"
                        or "script-permission-revoke" or "script-controls" or "personal-task-script" or "personal-task-notecard" or "sound-observation" or "object-camera" or "rlv")
                    {
                        await using var regionReader = firstRegion.ReadAllAsync(token).GetAsyncEnumerator(token);
                        if (await regionReader.MoveNextAsync() == false)
                        {
                            throw new LiveCheckException("RegionInfoUnavailable");
                        }
                        if (regionReader.Current.ScriptExecutionDisabled == true)
                        {
                            throw new LiveCheckException("RegionScriptsDisabled");
                        }
                    }

                    activeBot = 1;
                    Func<Guid, CancellationToken, Task>? experiment = feature switch
                    {
                        "object-editing" => (id, cancellationToken) => ObjectEditingChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-undo" => (id, cancellationToken) => ObjectUndoChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-create-ray" => (id, cancellationToken) => ObjectCreateRayChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-linking" => (id, cancellationToken) => ObjectLinkingChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-inventory" => (id, cancellationToken) => ObjectInventoryChecks.RunAsync(clients[0], id, cancellationToken),
                        "object-take-copy" => (id, cancellationToken) => ObjectInventoryCopyChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-rez-together" => (id, cancellationToken) => ObjectRezTogetherChecks.RunAsync(clients[0], id, cancellationToken),
                        "object-take" => (id, cancellationToken) => ObjectTakeChecks.RunAsync(clients[0], id, cancellationToken),
                        "object-rez-inventory" => (id, cancellationToken) => InventoryObjectRezChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "inventory-attach" => (id, cancellationToken) => InventoryAttachChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "inventory-detach-inv" => (id, cancellationToken) => DetachInventoryAttachmentChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "task-inventory-insert" => (id, cancellationToken) => TaskInventoryInsertionChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "task-save-back" => (id, cancellationToken) => TaskInventorySaveBackChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-inventory-metadata" => (id, cancellationToken) => ObjectInventoryMetadataChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-sale-info" => (id, cancellationToken) => ObjectSaleInfoChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-buy" => (id, cancellationToken) => ObjectPurchaseChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-drag" => (id, cancellationToken) => ObjectDragChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-surface" => (id, cancellationToken) => ObjectSurfaceChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-shape-parameters" => (id, cancellationToken) => ObjectShapeParameterChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-extra-params" => (id, cancellationToken) => ObjectExtraParamChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-sculpt-base" => (id, cancellationToken) => ObjectSculptBaseChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-duplicate" => (id, cancellationToken) => ObjectDuplicateChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-derez-reject" => (id, cancellationToken) => ObjectDeRezRejectChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "render-materials" => (id, cancellationToken) => RenderMaterialsChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "script-metadata" => (id, cancellationToken) => ScriptMetadataChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "attachment-resources" => (id, cancellationToken) => AttachmentResourcesChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "interest-list" => (id, cancellationToken) => InterestListChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-detach" => (id, cancellationToken) => ObjectDetachChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-group" => (id, cancellationToken) => ObjectGroupChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-duplicate-ray" => (id, cancellationToken) => ObjectDuplicateRayChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "agent-pause" => (id, cancellationToken) => AgentPauseChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-media" => (id, cancellationToken) => ObjectMediaChecks.RunAsync(clients[0], id, cancellationToken),
                        "pbr-material" => (id, cancellationToken) => PbrMaterialChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-pay-price" => (id, cancellationToken) => ObjectPayPriceChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-camera" => (id, cancellationToken) => ObjectCameraChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "camera-constraint" => (id, cancellationToken) => CameraConstraintChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-ownership" => (id, cancellationToken) => ObjectOwnershipChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-properties-family" => (id, cancellationToken) => ObjectPropertiesFamilyChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "sound-observation" => (id, cancellationToken) => SoundObservationChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-attach-drop" => (id, cancellationToken) => ObjectAttachDropChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-physics" => (id, cancellationToken) => ObjectPhysicsChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-click-action" => (id, cancellationToken) => ObjectClickActionChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "task-inventory-copy" => (id, cancellationToken) => TaskInventoryCopyChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "personal-script-upload" => (id, cancellationToken) => PersonalScriptUploadChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "personal-task-script" => (id, cancellationToken) => PersonalTaskScriptInsertionChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "personal-task-notecard" => (id, cancellationToken) => TaskNotecardChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-scripts" => (id, cancellationToken) => ObjectScriptChecks.RunAsync(clients[0], id, cancellationToken),
                        "object-script-upload" => (id, cancellationToken) => ObjectScriptUploadChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-script-source" => (id, cancellationToken) => ObjectScriptSourceChecks.RunAsync(clients[0], id, cancellationToken),
                        "script-permissions" => (id, cancellationToken) => ScriptPermissionChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "script-permission-revoke" => (id, cancellationToken) => ScriptPermissionChecks.RunAsync(clients[0], clients[1], id, cancellationToken, verifyRevocation: true),
                        "script-dialogs" => (id, cancellationToken) => ScriptDialogChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "rlv" => (id, cancellationToken) => RlvChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "script-controls" => (id, cancellationToken) => ScriptControlChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-script-control" => (id, cancellationToken) => ObjectScriptUploadChecks.RunAsync(clients[0], clients[1], id, cancellationToken, verifyControl: true),
                        "object-inventory-removal" => (id, cancellationToken) => ObjectInventoryRemovalChecks.RunAsync(clients[0], id, cancellationToken),
                        "object-touch" => (id, cancellationToken) => ObjectTouchChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-seating" => (id, cancellationToken) => ObjectSeatingChecks.RunAsync(clients[0], clients[1], id, cancellationToken),
                        "object-seat-approach" => (id, cancellationToken) => ObjectSeatingChecks.RunAsync(clients[0], clients[1], id, false, cancellationToken),
                        _ => null,
                    };
                    if (experiment is null && feature != "objects")
                    {
                        // A feature in the object-dependent list without an experiment would run the plain
                        // lifecycle and report Passed without testing anything.
                        throw new LiveCheckException("FeatureExperimentMissing");
                    }

                    await ObjectLifecycleChecks.RunAsync(clients[0], clients[1], firstPositions, token, experiment);
                }
                if (feature == "gui-script-fixture")
                {
                    await GuiScriptFixtureChecks.RunAsync(clients[0], second!.Username, token);
                }
                else if (feature == "gui-debug-chat-fixture")
                {
                    await GuiDebugChatFixtureChecks.RunAsync(clients[0], token);
                }
                else if (feature == "gui-group-notice-fixture")
                {
                    await GuiGroupNoticeFixtureChecks.RunAsync(clients[0], token);
                }
                else if (feature == "simulator-features")
                {
                    await FeaturesChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "parity-audit")
                {
                    await ParityAuditChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "offline-messages")
                {
                    await OfflineMessageChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "voice-session")
                {
                    await VoiceChecks.RunSessionAsync(clients[0], clients[1], token);
                }
                else if (feature == "voice-listen")
                {
                    await VoiceChecks.RunListenAsync(clients[0], clients[1], token);
                }
                else if (feature == "voice-ice")
                {
                    await VoiceChecks.RunIceAsync(clients[0], token);
                }
                else if (feature == "voice-provision")
                {
                    await VoiceChecks.RunAsync(clients[0], token);
                }
                else if (feature == "parcel-info")
                {
                    await ParcelInfoChecks.RunAsync(clients[0], token);
                }
                else if (feature == "parcel-read")
                {
                    await ParcelReadChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "parcel-after-teleport")
                {
                    await ParcelAfterTeleportChecks.RunAsync(clients[0], ParcelAfterTeleportChecks.NeighborRoute, token);
                }
                else if (feature == "neighbours-after-far-teleport")
                {
                    await ParcelAfterTeleportChecks.RunAsync(clients[0], ParcelAfterTeleportChecks.FarAndBackRoute, token);
                }
                else if (feature == "neighbours-reopened")
                {
                    await NeighboursReopenedChecks.RunAsync(clients[0], token);
                }
                else if (feature == "parcel-after-far-teleport")
                {
                    await ParcelAfterTeleportChecks.RunAsync(clients[0], ParcelAfterTeleportChecks.FarRoute, token);
                }
                else if (feature == "land-query")
                {
                    await LandQueryChecks.RunAsync(clients[0], token);
                }
                else if (feature == "capability-extras")
                {
                    await CapabilityExtrasChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "capability-audit")
                {
                    await CapabilityAuditChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "offline-friendship-live")
                {
                    earlyLogouts[1] = await OfflineFriendshipLiveChecks.RunAsync(clients[0], clients[1], profiles[1], token);
                }
                else if (feature == "offline-friendship-decline")
                {
                    earlyLogouts[1] = await OfflineFriendshipDeclineChecks.RunAsync(clients[0], clients[1], profiles[1], token);
                }
                else if (feature == "offline-friendship")
                {
                    await OfflineFriendshipChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "group-invite-offline")
                {
                    await GroupInviteOfflineChecks.RunAsync(clients[0], token);
                }
                else if (feature == "experiences")
                {
                    await ExperiencesChecks.RunAsync(clients[0], token);
                }
                else if (feature == "agent-settings")
                {
                    await AgentSettingsChecks.RunAsync(clients[0], token);
                }
                else if (feature == "agent-preferences")
                {
                    await AgentPreferencesChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "pathfinding-reads")
                {
                    await PathfindingReadChecks.RunAsync(clients[0], token);
                }
                else if (feature == "inventory-thumbnail")
                {
                    await InventoryThumbnailChecks.RunAsync(clients[0], token);
                }
                else if (feature == "library-copy")
                {
                    await LibraryCopyChecks.RunAsync(clients[0], token);
                }
                else if (feature == "environment-legacy")
                {
                    await EnvironmentLegacyChecks.RunAsync(clients[0], token);
                }
                else if (feature == "notecard-copy")
                {
                    await NotecardCopyChecks.RunAsync(clients[0], token);
                }
                else if (feature == "group-reads")
                {
                    await GroupReadsChecks.RunAsync(clients[0], token);
                }
                else if (feature == "group-mutations")
                {
                    await GroupMutationsChecks.RunAsync(clients[0], token);
                }
                else if (feature == "group-role-changes")
                {
                    await GroupRoleChangesChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "gesture-inspect")
                {
                    await GestureInspectChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "gesture-save")
                {
                    await GestureSaveChecks.RunAsync(clients[0], token);
                }
                else if (feature == "task-notecard-save")
                {
                    await TaskNotecardSaveChecks.RunAsync(clients[0], token);
                }
                else if (feature == "model-quote")
                {
                    await ModelQuoteChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "region-reads")
                {
                    await RegionReadChecks.RunAsync(clients[0], token);
                }
                else if (feature == "agent-profile")
                {
                    await AgentProfileChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "viewer-asset")
                {
                    await ViewerAssetChecks.RunAsync(clients[0], token);
                }
                else if (feature == "persistent-chat")
                {
                    await PersistentChatChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "object-metrics")
                {
                    await ObjectMetricsChecks.RunAsync(clients[0], token);
                }
                else if (feature == "friendship")
                {
                    await FriendshipChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "friend-tracking")
                {
                    await FriendTrackingChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "friend-offline")
                {
                    earlyLogouts[1] = await FriendOfflineChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "set-always-run")
                {
                    await SetAlwaysRunChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "agent-hide-title")
                {
                    await AgentHideTitleChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "avatar-render-info")
                {
                    await AvatarRenderInfoChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "teleport-failed")
                {
                    await TeleportFailedChecks.RunAsync(clients[0], token);
                }
                else if (feature == "teleport-cancel")
                {
                    await TeleportCancelChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "viewer-effects")
                {
                    await ViewerEffectChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "teleport-landmark")
                {
                    await TeleportLandmarkChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "teleport-lure")
                {
                    await TeleportLureChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "calling-card")
                {
                    await CallingCardChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "money-gift")
                {
                    await MoneyGiftChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "task-special-save")
                {
                    await TaskSpecialSaveChecks.RunAsync(clients[0], token);
                }
                else if (feature == "settings-save")
                {
                    await SettingsSaveChecks.RunAsync(clients[0], token);
                }
                else if (feature == "material-inspect")
                {
                    await MaterialInspectChecks.RunAsync(clients[0], token);
                }
                else if (feature == "material-save")
                {
                    await MaterialSaveChecks.RunAsync(clients[0], token);
                }
                else if (feature == "name-cache")
                {
                    await NameCacheChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "mute-chat")
                {
                    await MuteChatChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "link-order")
                {
                    await LinkOrderChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "object-hover-text")
                {
                    await ObjectHoverTextChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "self-appearance")
                {
                    await AppearanceChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "nearby-chat")
                {
                    await NearbyChatChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "neighbor-observation")
                {
                    await NeighborObservationChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "cross-region-walk")
                {
                    await CrossRegionWalkChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "gui-peer-watch")
                {
                    using var chats = clients[0].Subscribe<NearbyChatEvent>();
                    Console.WriteLine("{\"kind\":\"gui-peer-watch\",\"code\":\"Watching\"}");
                    var received = false;
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                    try
                    {
                        await foreach (var chat in chats.ReadAllAsync(stop.Token))
                        {
                            if (chat.Text.Contains("GUI outbound smoke", StringComparison.Ordinal))
                            {
                                Console.WriteLine(JsonSerializer.Serialize(new
                                {
                                    kind = "gui-peer-watch",
                                    code = "Received",
                                    text = chat.Text,
                                    sender = chat.SenderName,
                                    kindReceived = chat.Kind.ToString(),
                                }));
                                received = true;
                                break;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (deadline.IsCancellationRequested && token.IsCancellationRequested == false)
                    {
                    }

                    if (received == false)
                    {
                        throw new LiveCheckException("OutboundGUI chat was not received by the peer.");
                    }
                }
                else if (feature == "gui-peer-console")
                {
                    await GuiPeerConsole.RunAsync(clients[0], targetId ?? throw new LiveCheckException("RequestTargetMissing"), token);
                }
                else if (feature == "gui-peer-sit-targets-cleanup")
                {
                    await GuiPeerSitTargetsFixture.CleanupAsync(clients[0], token);
                }
                else if (feature == "gui-peer-sit-targets")
                {
                    await GuiPeerSitTargetsFixture.RunAsync(clients[0], token);
                }
                else if (feature == "gui-peer-bump-maps")
                {
                    await GuiPeerBumpMapsFixture.RunAsync(clients[0], token);
                }
                else if (feature == "gui-peer-bump")
                {
                    // BU1: walk into the GUI session's avatar (--target) a few times so its simulator sends a
                    // MeanCollisionAlert (MEAN_BUMP) to the viewer.
                    if (targetId is not { } bumpTarget)
                    {
                        throw new LiveCheckException("PeerBumpTargetMissing");
                    }

                    var peer = clients[0];
                    // Coarse locations carry whole-metre X/Y for every avatar in the region; the height comes from
                    // the peer itself (both stand on the same ground).
                    Vector3? Locate()
                    {
                        foreach (var row in peer.Map.CoarseLocations.Avatars)
                        {
                            if (row.AgentId == bumpTarget)
                            {
                                return new Vector3(row.X + 0.5f, row.Y + 0.5f, peer.Avatar.Location?.Position.Z ?? row.Z);
                            }
                        }

                        return null;
                    }

                    var findDeadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
                    Vector3? located;
                    while ((located = Locate()) is null && DateTimeOffset.UtcNow < findDeadline)
                    {
                        await Task.Delay(500, token).ConfigureAwait(false);
                    }

                    if (located is not { } targetPosition || peer.Avatar.Location is not { } peerLocation)
                    {
                        throw new LiveCheckException("PeerBumpTargetNotObserved");
                    }

                    var originX = (float)(peerLocation.RegionHandle >> 32);
                    var originY = (float)(peerLocation.RegionHandle & 0xFFFF_FFFF);
                    await peer.Movement.SetRunningAsync(true, token).ConfigureAwait(false);
                    for (var attempt = 0; attempt < 6; attempt++)
                    {
                        var current = Locate() ?? targetPosition;
                        // Back off 6 m on alternating sides, face the target and run into it.
                        var side = attempt % 2 == 0 ? 6f : -6f;
                        using var walkStop = CancellationTokenSource.CreateLinkedTokenSource(token);
                        walkStop.CancelAfter(TimeSpan.FromSeconds(8));
                        try
                        {
                            await peer.Movement.WalkToAsync(new Vector3(originX + current.X + side, originY + current.Y, current.Z), walkStop.Token).ConfigureAwait(false);
                        }
                        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException && token.IsCancellationRequested == false)
                        {
                        }

                        if (peer.Avatar.Location is { } here)
                        {
                            await peer.Movement.TurnTowardAsync(current - here.Position, token).ConfigureAwait(false);
                        }

                        await peer.Movement.PulseAsync(MovementControls.Forward, TimeSpan.FromSeconds(3), token).ConfigureAwait(false);
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "gui-peer-bump",
                            code = "Attempt",
                            attempt,
                            target = FormattableString.Invariant($"{current.X:0.0},{current.Y:0.0},{current.Z:0.0}"),
                            peer = FormattableString.Invariant($"{peer.Avatar.Location?.Position.X:0.0},{peer.Avatar.Location?.Position.Y:0.0}"),
                        }));
                    }
                }
                else if (feature == "gui-peer-voice")
                {
                    // V7: the peer joins spatial voice and talks (noise) for 6 s, twice, 3 s apart, so the GUI session's
                    // VoiceSession hears it and reports it speaking.
                    await VoiceChecks.RunPeerTalkAsync(clients[0], token).ConfigureAwait(false);
                }
                else if (feature == "gui-peer-voice-call")
                {
                    // V12: a p2p call with the GUI session (LIBFOPSLOP_PEER_CALL=answer|call, --target for call).
                    await VoiceChecks.RunPeerCallAsync(clients[0], targetId, token).ConfigureAwait(false);
                }
                else if (feature == "gui-peer-voice-hear")
                {
                    // V9: the peer listens in spatial voice for 40 s and reports the pitch of what the GUI session talks.
                    await VoiceChecks.RunPeerHearAsync(clients[0], token).ConfigureAwait(false);
                }
                else if (feature == "gui-peer-sound")
                {
                    // AU2: the peer plays the official typing sound (UISndTyping) at itself three times, 2 s apart,
                    // so the GUI session receives SoundTrigger and its audio engine plays it.
                    var typingSound = new Guid("5e191c7b-8996-9ced-a177-b2ac32bfea06");
                    for (var attempt = 0; attempt < 3; attempt++)
                    {
                        await clients[0].Sounds.TriggerAsync(typingSound, 1f, token).ConfigureAwait(false);
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "gui-peer-sound",
                            code = "Triggered",
                            attempt,
                            position = clients[0].Avatar.Location is { } here
                                ? FormattableString.Invariant($"{here.Position.X:0.0},{here.Position.Y:0.0},{here.Position.Z:0.0}")
                                : null,
                        }));
                        await Task.Delay(2000, token).ConfigureAwait(false);
                    }

                    // AU5: the peer starts and stops nearby typing twice (CHAT_TYPE_START plus ANIM_AGENT_TYPE), so the
                    // GUI session plays UISndTyping from the animation start.
                    for (var attempt = 0; attempt < 2; attempt++)
                    {
                        await clients[0].Chat.SendTypingAsync(true, token).ConfigureAwait(false);
                        Console.WriteLine(JsonSerializer.Serialize(new { kind = "gui-peer-sound", code = "TypingStarted", attempt }));
                        await Task.Delay(3000, token).ConfigureAwait(false);
                        await clients[0].Chat.SendTypingAsync(false, token).ConfigureAwait(false);
                        await Task.Delay(2000, token).ConfigureAwait(false);
                    }
                }
                else if (feature == "gui-peer-walk")
                {
                    var start = clients[0].Avatar.Location ?? throw new LiveCheckException("PeerWalkPositionMissing");
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "gui-peer-walk",
                        code = "Positioned",
                        position = FormattableString.Invariant($"{start.Position.X:0.0},{start.Position.Y:0.0},{start.Position.Z:0.0}"),
                    }));

                    // Give the GUI session time to move its camera into view before the peer starts moving.
                    using var observationStop = CancellationTokenSource.CreateLinkedTokenSource(token);
                    var observation = targetId is { } observedTarget
                        ? ObserveTargetAsync(clients[0], observedTarget, observationStop.Token)
                        : Task.CompletedTask;
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
                        var helloAnimationId = new Guid("9b29cd61-c45b-5689-ded2-91756b8d76a9");
                        try
                        {
                            await clients[0].Animations.StartAsync(helloAnimationId, token).ConfigureAwait(false);
                            Console.WriteLine("{\"kind\":\"gui-peer-walk\",\"code\":\"Gesture\"}");
                            await Task.Delay(TimeSpan.FromSeconds(8), token).ConfigureAwait(false);
                            await clients[0].Animations.StopAsync(helloAnimationId, token).ConfigureAwait(false);
                        }
                        catch (AnimationException error)
                        {
                            Console.WriteLine(JsonSerializer.Serialize(new
                            {
                                kind = "gui-peer-walk",
                                code = "GestureFailed",
                                error = error.Code,
                            }));
                        }

                        var direction = Vector3.UnitX;
                        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(40);
                        var step = 0;
                        while (DateTimeOffset.UtcNow < deadline && token.IsCancellationRequested == false)
                        {
                            await clients[0].Movement.TurnTowardAsync(direction, token).ConfigureAwait(false);
                            await clients[0].Movement.SetInputAsync(MovementControls.Forward, token).ConfigureAwait(false);
                            await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                            await clients[0].Movement.StopAsync(token).ConfigureAwait(false);
                            await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                            direction = new Vector3(-direction.X, -direction.Y, 0);
                            step++;
                            if (clients[0].Avatar.Location is { } current)
                            {
                                Console.WriteLine(JsonSerializer.Serialize(new
                                {
                                    kind = "gui-peer-walk",
                                    code = "Step",
                                    step,
                                    position = FormattableString.Invariant($"{current.Position.X:0.0},{current.Position.Y:0.0},{current.Position.Z:0.0}"),
                                }));
                            }
                        }

                        Console.WriteLine("{\"kind\":\"gui-peer-walk\",\"code\":\"Walked\"}");
                    }
                    finally
                    {
                        observationStop.Cancel();
                        try
                        {
                            await observation.ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (observationStop.IsCancellationRequested)
                        {
                        }
                    }
                }
                else if (feature == "gui-peer-away")
                {
                    // A player fixture for the name-tag status line: step aside from the GUI session's
                    // spawn, go AFK (ANIM_AGENT_AWAY + AGENT_CONTROL_AWAY), hold the pose while the GUI
                    // captures, then come back.
                    await clients[0].Movement.SetInputAsync(MovementControls.StrafeRight, token).ConfigureAwait(false);
                    await Task.Delay(TimeSpan.FromSeconds(1.2), token).ConfigureAwait(false);
                    await clients[0].Movement.StopAsync(token).ConfigureAwait(false);
                    await clients[0].Movement.SetAwayAsync(true, token).ConfigureAwait(false);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "gui-peer-away",
                        code = "Away",
                        position = clients[0].Avatar.Location is { } location
                            ? FormattableString.Invariant($"{location.Position.X:0.0},{location.Position.Y:0.0},{location.Position.Z:0.0}")
                            : null,
                    }));
                    await Task.Delay(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
                    await clients[0].Movement.SetAwayAsync(false, token).ConfigureAwait(false);
                    Console.WriteLine("{\"kind\":\"gui-peer-away\",\"code\":\"Back\"}");
                }
                else if (feature == "gui-peer-title")
                {
                    // Picks a group with a non-empty role title, selects it and activates the group, then
                    // steps aside and holds so the GUI can capture the group-title name-tag line. The
                    // simulator is expected to publish the Title name-value pair for the avatar.
                    // The login group data arrives through the event queue just after RegionEntered.
                    using var groupDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    groupDeadline.CancelAfter(TimeSpan.FromSeconds(15));
                    try
                    {
                        while (clients[0].Groups.Memberships.Count == 0)
                        {
                            await Task.Delay(TimeSpan.FromMilliseconds(500), groupDeadline.Token).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException) when (groupDeadline.IsCancellationRequested && token.IsCancellationRequested == false)
                    {
                    }

                    using var activeGroups = clients[0].Subscribe<ActiveGroupEvent>();
                    await using var activeReader = activeGroups.ReadAllAsync(token).GetAsyncEnumerator(token);
                    string? chosenGroup = null;
                    string? chosenTitle = null;
                    string? appliedTitle = null;
                    var diagnosticTitles = new List<string>();
                    foreach (var membership in clients[0].Groups.Memberships)
                    {
                        var titles = await clients[0].Groups.GetTitlesAsync(membership.GroupId, token).ConfigureAwait(false);
                        diagnosticTitles.AddRange(titles.Select(title => $"{membership.Name}: '{title.Title}' role={title.RoleId}"));
                        // A title backed by the Everyone role is sent with a null role id; selecting it
                        // (GroupTitleUpdate with a null TitleRoleID) is exactly what the viewer does.
                        var candidate = titles.FirstOrDefault(title => string.IsNullOrWhiteSpace(title.Title) == false);
                        if (candidate is null)
                        {
                            continue;
                        }

                        await clients[0].Groups.SelectTitleAsync(membership.GroupId, candidate.RoleId, token).ConfigureAwait(false);
                        await clients[0].Groups.ActivateAsync(membership.GroupId, token).ConfigureAwait(false);
                        chosenGroup = membership.Name;
                        chosenTitle = candidate.Title;
                        break;
                    }

                    using (var activeDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                    using (var activeStop = CancellationTokenSource.CreateLinkedTokenSource(token, activeDeadline.Token))
                    {
                        try
                        {
                            while (await activeReader.MoveNextAsync() == true)
                            {
                                if (activeReader.Current.GroupId != Guid.Empty)
                                {
                                    appliedTitle = activeReader.Current.GroupTitle;
                                    break;
                                }
                            }
                        }
                        catch (OperationCanceledException) when (activeDeadline.IsCancellationRequested && token.IsCancellationRequested == false)
                        {
                        }
                    }

                    if (chosenGroup is null || chosenTitle is null)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "gui-peer-title",
                            code = "Groups",
                            memberships = clients[0].Groups.Memberships.Count,
                            names = clients[0].Groups.Memberships.Select(membership => membership.Name).ToArray(),
                            titles = diagnosticTitles.ToArray(),
                        }));
                        throw new LiveCheckException("TitlePeerGroupTitleMissing");
                    }

                    await clients[0].Movement.SetInputAsync(MovementControls.StrafeRight, token).ConfigureAwait(false);
                    await Task.Delay(TimeSpan.FromSeconds(1.2), token).ConfigureAwait(false);
                    await clients[0].Movement.StopAsync(token).ConfigureAwait(false);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "gui-peer-title",
                        code = "Titled",
                        group = chosenGroup,
                        title = chosenTitle,
                        appliedTitle,
                        memberships = clients[0].Groups.Memberships.Count,
                        position = clients[0].Avatar.Location is { } titleLocation
                            ? FormattableString.Invariant($"{titleLocation.Position.X:0.0},{titleLocation.Position.Y:0.0},{titleLocation.Position.Z:0.0}")
                            : null,
                    }));
                    await Task.Delay(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
                    Console.WriteLine("{\"kind\":\"gui-peer-title\",\"code\":\"Done\"}");
                }
                else if (feature == "gui-peer-pointat")
                {
                    // Watches the GUI's selection hint: selecting an object broadcasts
                    // LL_HUD_EFFECT_POINTAT (type 15, 57-byte TypeData), and clearing sends the NONE row.
                    // Drive the GUI through its /input pointAt action while this peer waits at spawn.
                    using var effects = clients[0].Subscribe<ViewerEffectReceivedEvent>();
                    await using var effectReader = effects.ReadAllAsync(token).GetAsyncEnumerator(token);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "gui-peer-pointat",
                        code = "Watching",
                        position = clients[0].Avatar.Location is { } watchLocation
                            ? FormattableString.Invariant($"{watchLocation.Position.X:0.0},{watchLocation.Position.Y:0.0},{watchLocation.Position.Z:0.0}")
                            : null,
                    }));
                    using var effectDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    using var effectStop = CancellationTokenSource.CreateLinkedTokenSource(token, effectDeadline.Token);
                    Guid? selectedTarget = null;
                    var sawClear = false;
                    try
                    {
                        while (await effectReader.MoveNextAsync() == true)
                        {
                            var effect = effectReader.Current.Effect;
                            if (effect.Type != SimMessages.ViewerEffectPointAt
                                || SimMessages.TryReadPointAtEffectData(
                                    effect.TypeData,
                                    out var pointAtSource,
                                    out var pointAtTarget,
                                    out var pointAtX,
                                    out var pointAtY,
                                    out var pointAtZ,
                                    out var pointAtType) == false)
                            {
                                continue;
                            }

                            // Other residents broadcast their own hints in a busy region; --target names
                            // the GUI avatar whose rows this fixture should assert.
                            var fromTarget = targetId is null || pointAtSource == targetId.Value;
                            if (fromTarget)
                            {
                                Console.WriteLine(JsonSerializer.Serialize(new
                                {
                                    kind = "gui-peer-pointat",
                                    code = "Effect",
                                    effectId = effect.EffectId,
                                    effectType = effect.Type,
                                    source = pointAtSource,
                                    target = pointAtTarget,
                                    targetType = pointAtType,
                                    offset = new[] { pointAtX, pointAtY, pointAtZ },
                                    duration = effect.Duration,
                                }));
                            }

                            if (fromTarget && pointAtTarget != Guid.Empty)
                            {
                                selectedTarget = pointAtTarget;
                            }
                            else if (fromTarget && selectedTarget is not null)
                            {
                                sawClear = true;
                                break;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (effectDeadline.IsCancellationRequested && token.IsCancellationRequested == false)
                    {
                    }

                    if (selectedTarget is null)
                    {
                        throw new LiveCheckException("PointAtPeerEffectMissing");
                    }

                    if (sawClear == false)
                    {
                        throw new LiveCheckException("PointAtPeerClearMissing");
                    }

                    Console.WriteLine("{\"kind\":\"gui-peer-pointat\",\"code\":\"Done\"}");
                }
                else if (feature == "gui-peer-pointat-send")
                {
                    // Points this peer at an object so the GUI can render the incoming editing pose.
                    // --target is the object UUID; offset selects a point on its surface. Step aside
                    // first so both avatars are visible in the GUI's follow camera.
                    if (targetId is null)
                    {
                        throw new LiveCheckException("PointAtSendTargetMissing");
                    }

                    await clients[0].Movement.SetInputAsync(MovementControls.StrafeRight, token).ConfigureAwait(false);
                    await Task.Delay(TimeSpan.FromSeconds(1.2), token).ConfigureAwait(false);
                    await clients[0].Movement.StopAsync(token).ConfigureAwait(false);
                    var pointAtOffset = new Vector3(0.2f, 0.3f, 0.5f);
                    await clients[0].Effects.PointAtAsync(
                        targetId.Value,
                        pointAtOffset,
                        ViewerEffectPointAtTarget.Select,
                        token).ConfigureAwait(false);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "gui-peer-pointat-send",
                        code = "Pointing",
                        target = targetId,
                        offset = new[] { pointAtOffset.X, pointAtOffset.Y, pointAtOffset.Z },
                        position = clients[0].Avatar.Location is { } pointAtLocation
                            ? FormattableString.Invariant($"{pointAtLocation.Position.X:0.0},{pointAtLocation.Position.Y:0.0},{pointAtLocation.Position.Z:0.0}")
                            : null,
                    }));
                    await Task.Delay(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
                    await clients[0].Effects.ClearPointAtAsync(token).ConfigureAwait(false);
                    Console.WriteLine("{\"kind\":\"gui-peer-pointat-send\",\"code\":\"Cleared\"}");
                    // Stay online briefly so the GUI can observe the clear while the source avatar exists.
                    await Task.Delay(TimeSpan.FromSeconds(3), token).ConfigureAwait(false);
                }
                else if (feature == "gui-peer-effects")
                {
                    // Prints every spiral-family ViewerEffect row (BEAM/POINT/SPHERE/SPIRAL) other agents send for
                    // 150 s, so the GUI's user-action effects (pie sphere, derez points, give/rez beams) are peer-observed.
                    using var effects = clients[0].Subscribe<ViewerEffectReceivedEvent>();
                    using var watchDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(150));
                    using var watchStop = CancellationTokenSource.CreateLinkedTokenSource(token, watchDeadline.Token);
                    await using var effectReader = effects.ReadAllAsync(watchStop.Token).GetAsyncEnumerator(watchStop.Token);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "gui-peer-effects",
                        code = "Watching",
                        position = clients[0].Avatar.Location is { } watchLocation
                            ? FormattableString.Invariant($"{watchLocation.Position.X:0.0},{watchLocation.Position.Y:0.0},{watchLocation.Position.Z:0.0}")
                            : null,
                    }));
                    var spheres = 0;
                    var rows = 0;
                    try
                    {
                        while (await effectReader.MoveNextAsync() == true)
                        {
                            var received = effectReader.Current;
                            var effect = received.Effect;
                            if (effect.Type is not (SimMessages.ViewerEffectBeam or SimMessages.ViewerEffectPoint or SimMessages.ViewerEffectSphere or SimMessages.ViewerEffectSpiral))
                            {
                                continue;
                            }

                            rows++;
                            spheres += effect.Type == SimMessages.ViewerEffectSphere ? 1 : 0;
                            Console.WriteLine(JsonSerializer.Serialize(new
                            {
                                kind = "gui-peer-effects",
                                code = "Effect",
                                type = effect.Type,
                                effectId = effect.EffectId,
                                agentId = effect.AgentId,
                                sourceId = effect.SourceId,
                                targetId = effect.TargetId,
                                duration = effect.Duration,
                                color = new[] { effect.Color.X, effect.Color.Y, effect.Color.Z, effect.Color.W },
                                position = FormattableString.Invariant($"{received.RegionPosition.X:0.00},{received.RegionPosition.Y:0.00},{received.RegionPosition.Z:0.00}"),
                            }));
                        }
                    }
                    catch (OperationCanceledException) when (watchDeadline.IsCancellationRequested && token.IsCancellationRequested == false)
                    {
                    }

                    if (spheres == 0)
                    {
                        throw new LiveCheckException("PeerSphereEffectMissing");
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "gui-peer-effects", code = "Done", rows, spheres }));
                }
                else if (feature == "gui-peer-reset")
                {
                    // Waits for the GUI's LL_HUD_EFFECT_RESET_SKELETON row: the avatar menu's
                    // Reset Skeleton / Reset Skeleton and Animations broadcast.
                    using var effects = clients[0].Subscribe<ViewerEffectReceivedEvent>();
                    await using var effectReader = effects.ReadAllAsync(token).GetAsyncEnumerator(token);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "gui-peer-reset",
                        code = "Watching",
                        position = clients[0].Avatar.Location is { } watchLocation
                            ? FormattableString.Invariant($"{watchLocation.Position.X:0.0},{watchLocation.Position.Y:0.0},{watchLocation.Position.Z:0.0}")
                            : null,
                    }));
                    using var resetDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    using var resetStop = CancellationTokenSource.CreateLinkedTokenSource(token, resetDeadline.Token);
                    var sawReset = false;
                    try
                    {
                        while (await effectReader.MoveNextAsync() == true)
                        {
                            var effect = effectReader.Current.Effect;
                            if (effect.Type != SimMessages.ViewerEffectResetSkeleton
                                || SimMessages.TryReadResetSkeletonEffectData(
                                    effect.TypeData,
                                    out var resetTarget,
                                    out var resetAnimations) == false)
                            {
                                continue;
                            }

                            Console.WriteLine(JsonSerializer.Serialize(new
                            {
                                kind = "gui-peer-reset",
                                code = "Reset",
                                effectId = effect.EffectId,
                                agentId = effect.AgentId,
                                target = resetTarget,
                                resetAnimations,
                                duration = effect.Duration,
                            }));
                            sawReset = true;
                            break;
                        }
                    }
                    catch (OperationCanceledException) when (resetDeadline.IsCancellationRequested && token.IsCancellationRequested == false)
                    {
                    }

                    if (sawReset == false)
                    {
                        throw new LiveCheckException("ResetSkeletonPeerEffectMissing");
                    }

                    Console.WriteLine("{\"kind\":\"gui-peer-reset\",\"code\":\"Done\"}");
                }
                else if (feature == "gui-peer-neighbor")
                {
                    var current = clients[0].Regions.Current;
                    if (current is null)
                    {
                        throw new LiveCheckException("NeighborPeerRegionMissing");
                    }

                    var attempts = new (ulong Handle, Vector3 Position, string Direction)[]
                    {
                        (current.Handle + (256UL << 32), new Vector3(4, 128, 25), "east"),
                        (current.Handle - (256UL << 32), new Vector3(252, 128, 25), "west"),
                        (current.Handle + 256UL, new Vector3(128, 4, 25), "north"),
                        (current.Handle - 256UL, new Vector3(128, 252, 25), "south"),
                    };
                    RegionEnteredEvent? entered = null;
                    var errors = new List<string>();
                    var direction = string.Empty;
                    var position = default(Vector3);
                    foreach (var attempt in attempts)
                    {
                        try
                        {
                            entered = await clients[0].Teleport
                                .ToRegionAsync(attempt.Handle, attempt.Position, Vector3.UnitX, token)
                                .ConfigureAwait(false);
                            direction = attempt.Direction;
                            position = attempt.Position;
                            break;
                        }
                        catch (Exception error) when (error is not OperationCanceledException)
                        {
                            errors.Add(attempt.Direction + "=" + error.Message);
                        }
                    }

                    if (entered is null)
                    {
                        throw new LiveCheckException("NeighborRegionTeleportFailed:" + string.Join("; ", errors));
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "gui-peer-neighbor",
                        code = "Positioned",
                        region = entered.Name,
                        handle = entered.RegionHandle,
                        direction,
                        position = FormattableString.Invariant($"{position.X:0},{position.Y:0},{position.Z:0}"),
                    }));
                    await Task.Delay(TimeSpan.FromSeconds(150), token);
                }
                else if (feature is "gui-peer-teleport-request" or "gui-peer-friend-offer")
                {
                    if (targetId is not { } target)
                    {
                        throw new LiveCheckException("RequestTargetMissing");
                    }

                    if (feature == "gui-peer-teleport-request")
                    {
                        await clients[0].Teleport
                            .RequestFromAsync(target, "GUI teleport request smoke", token)
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        await clients[0].Friends
                            .OfferAsync(target, "GUI friendship offer smoke", token)
                            .ConfigureAwait(false);
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = feature,
                        code = "Sent",
                    }));
                    await Task.Delay(TimeSpan.FromSeconds(120), token);
                }
                else if (feature == "gui-group-chat")
                {
                    using var membershipDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    membershipDeadline.CancelAfter(TimeSpan.FromSeconds(30));
                    while (clients[0].Groups.Memberships.Count == 0)
                    {
                        try
                        {
                            await Task.Delay(TimeSpan.FromMilliseconds(300), membershipDeadline.Token);
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested == false)
                        {
                            throw new LiveCheckException("GroupMembershipsMissing");
                        }
                    }

                    var group = clients[0].Groups.Memberships
                            .FirstOrDefault(membership => membership.Name.Contains("Bad Coders", StringComparison.OrdinalIgnoreCase))
                        ?? clients[0].Groups.Memberships[0];
                    var nonce = "GUI group chat smoke " + Guid.NewGuid().ToString("N")[..8];
                    await clients[0].Groups.StartChatAsync(group.GroupId, token);
                    await clients[0].Groups.SendChatAsync(group.GroupId, nonce, token);
                    var sessionId = clients[0].Groups.GetChatSessionId(group.GroupId);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "gui-group-chat",
                        code = "Sent",
                        groupName = group.Name,
                        groupId = group.GroupId,
                        sessionId,
                        text = nonce,
                    }));
                    await Task.Delay(TimeSpan.FromSeconds(180), token);
                }
                else if (feature == "library-skirt")
                {
                    await LibraryOutfitChecks.RunAsync(clients[0], token);
                }
                else if (feature == "inventory-skeleton")
                {
                    var skeleton = clients[0].Inventory.GetSkeleton();
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "inventory-skeleton",
                        skeletonNull = skeleton is null,
                        folderCount = skeleton?.Folders.Count,
                        rootId = skeleton?.RootId,
                        rootFolderPresent = skeleton?.Folders.Any(folder => folder.Id == skeleton.RootId),
                        directChildren = skeleton?.Folders.Count(folder => folder.ParentId == skeleton.RootId),
                        emptyParentChildren = skeleton?.Folders.Count(folder => folder.ParentId == Guid.Empty),
                        parentGroups = skeleton?.Folders.GroupBy(folder => folder.ParentId)
                            .OrderByDescending(group => group.Count())
                            .Take(8)
                            .Select(group => new { parent = group.Key, count = group.Count() })
                            .ToArray(),
                        loginFolders = skeleton?.Folders.Take(10).Select(folder => folder.Name).ToArray(),
                    }));
                    if (skeleton is not null)
                    {
                        var root = await clients[0].Inventory.FetchFolderAsync(skeleton.RootId, cancellationToken: token);
                        var childFolders = root.Folders;
                        var rootReport = new
                        {
                            kind = "inventory-root",
                            rootFolders = childFolders.Count,
                            rootItems = root.Items.Count,
                            rootLinks = root.Links.Count,
                            folderNames = childFolders.Take(50).Select(folder => folder.Name).ToArray(),
                        };
                        Console.WriteLine(JsonSerializer.Serialize(rootReport));
                    }
                }
                else if (feature == "gui-peer-mention-im")
                {
                    // One IM to the GUI's account that mentions it (secondlife:///app/agent/<id>/mention), for the
                    // mention highlight and sound. No nearby chat.
                    var nonce = Guid.NewGuid().ToString("N")[..8];
                    var people = await clients[0].Directory.FindPeopleAsync(first.Username, cancellationToken: token);
                    var target = people.FirstOrDefault() ?? throw new LiveCheckException("MentionTargetNotFound");
                    var imLine = $"Mention check {nonce} secondlife:///app/agent/{target.AgentId:D}/mention";
                    await clients[0].Chat.SendDirectAsync(target.AgentId, imLine, token);
                    WriteStatus("gui-peer-mention-im", "Sent", 1);
                    Console.WriteLine("{\"kind\":\"gui-peer-mention-im\",\"imText\":\"" + imLine + "\"}");
                    await Task.Delay(TimeSpan.FromSeconds(5), token);
                }
                else if (feature == "gui-peer-chat")
                {
                    var nonce = Guid.NewGuid().ToString("N")[..8];
                    var line = "GUI live smoke shout " + nonce;
                    var position = clients[0].Avatar.Location;
                    await clients[0].Chat.SendNearbyAsync(line, NearbyChatKind.Shout, token);
                    WriteStatus("gui-peer-chat", "Sent", 1);

                    var imLine = "GUI live smoke IM " + nonce;
                    string? targetName = null;
                    try
                    {
                        var people = await clients[0].Directory.FindPeopleAsync(first.Username, cancellationToken: token);
                        var target = people.FirstOrDefault();
                        if (target is not null)
                        {
                            targetName = target.DisplayName;
                            await clients[0].Chat.SendDirectAsync(target.AgentId, imLine, token);
                        }
                    }
                    catch (Exception error)
                    {
                        WriteStatus("gui-peer-chat", "IMFailed:" + error.GetType().Name, 1);
                    }

                    Console.WriteLine("{\"kind\":\"gui-peer-chat\",\"text\":\"" + line
                        + "\",\"imText\":\"" + imLine + "\",\"target\":\"" + (targetName ?? string.Empty)
                        + "\",\"position\":\"" + (position is null ? "unknown" : FormattableString.Invariant($"{position.Position.X:0},{position.Position.Y:0},{position.Position.Z:0}"))
                        + "\"}");
                    await Task.Delay(TimeSpan.FromSeconds(5), token);
                }
                else if (feature == "chat-conference")
                {
                    await ChatConferenceChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "event-info")
                {
                    await EventInfoChecks.RunAsync(clients[0], token);
                }
                else if (feature == "sim-notices")
                {
                    await SimNoticeChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "sim-alerts")
                {
                    await SimAlertChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "directory-search")
                {
                    await DirectorySearchChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "avatar-legacy-profile")
                {
                    await AvatarLegacyProfileChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "region-extras")
                {
                    await RegionExtrasChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "mute-list")
                {
                    await MuteListChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "use-cached-mute-list")
                {
                    earlyLogouts[0] = await UseCachedMuteListChecks.RunAsync(clients[0], first, featureLocation, token);
                }
                else if (feature == "xfer-abort")
                {
                    await XferAbortChecks.RunAsync(clients[0], token);
                }
                else if (feature == "parcel-object-owners")
                {
                    await ParcelObjectOwnersChecks.RunAsync(clients[0], token);
                }
                else if (feature == "region-diagnostics")
                {
                    await RegionDiagnosticsChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "coarse-location")
                {
                    await CoarseLocationChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "profile-image")
                {
                    await ProfileImageChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "group-account")
                {
                    await GroupAccountChecks.RunAsync(clients[0], clients[1], firstMemberships, token);
                }
                else if (feature == "group-notice-detail")
                {
                    await GroupNoticeDetailChecks.RunAsync(clients[1], token);
                }
                else if (feature == "cleanup-gui-fixtures")
                {
                    await CleanupGuiFixturesChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "notecard-recovery")
                {
                    await NotecardRecoveryChecks.RunAsync(clients[0], token);
                }
                else if (feature == "environment-eep")
                {
                    await EnvironmentChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "smoke-simulators")
                {
                    foreach (var simulator in simulators)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new { kind = "smoke-simulators", location = simulator.Location, scriptsEnabled = simulator.ScriptsEnabled, buildEnabled = simulator.BuildEnabled, lowPopulation = simulator.LowPopulation, neighborCount = simulator.Neighbors.Count }));
                    }
                }
                else if (feature == "teleport-remote")
                {
                    await TeleportRemoteChecks.RunAsync(clients[0], clients[1], simulators, token);
                }
                else if (feature == "profile-picks-classifieds")
                {
                    await AvatarPropertiesChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "asset-upload-sound")
                {
                    await AssetUploadChecks.RunAsync(clients[0], clients[1], token, sound: true);
                }
                else if (feature == "asset-upload")
                {
                    await AssetUploadChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "animations")
                {
                    await AnimationChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "map-region")
                {
                    await MapRegionChecks.RunAsync(clients[0], clients[1], firstRegion, token);
                }
                else if (feature == "map-layers")
                {
                    await MapLayerChecks.RunAsync(clients[0], token);
                }
                else if (feature == "flight-movement")
                {
                    await FlightMovementChecks.RunAsync(clients[0], token);
                }
                else if (feature == "walk-to")
                {
                    await WalkToChecks.RunAsync(clients[0], token);
                }
                else if (feature == "outfit-links")
                {
                    await OutfitAttachmentChecks.RunAsync(clients[0], token);
                }
                else if (feature == "inventory-links")
                {
                    await InventoryLinkChecks.RunAsync(clients[0], token);
                }
                else if (feature == "inventory-flags-folders")
                {
                    await InventoryFlagsFolderChecks.RunAsync(clients[0], token);
                }
                else if (feature == "outfit-update")
                {
                    await OutfitUpdateChecks.RunAsync(clients[0], token);
                }
                else if (feature == "gesture-trigger")
                {
                    await GestureTriggerChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "active-group")
                {
                    await ActiveGroupChecks.RunAsync(clients[0], token);
                }
                else if (feature == "group-chat")
                {
                    await GroupChatChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "money-balance")
                {
                    await MoneyBalanceChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "inventory-notecards")
                {
                    await NotecardChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "inventory-scripts")
                {
                    await PersonalScriptCreationChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "inventory-offers")
                {
                    await InventoryOfferChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "inventory-folder-offers")
                {
                    await FolderOfferChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "teleport-local")
                {
                    await LocalTeleportChecks.RunAsync(clients[0], clients[1], firstPositions, token);
                }
                else if (feature == "resident-search")
                {
                    await ResidentSearchChecks.RunAsync(clients[0], clients[1], profiles[0].Username, profiles[1].Username, token);
                }
                else if (feature == "resident-profile")
                {
                    await ResidentProfileChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "resident-profile-edit")
                {
                    await ResidentProfileEditChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "resident-firstlife-edit")
                {
                    await ResidentProfileEditChecks.RunAsync(clients[0], clients[1], true, token);
                }
                else if (feature == "resident-notes")
                {
                    await ResidentNotesChecks.RunAsync(clients[0], clients[1], token);
                }
                else if (feature == "resident-hide-age")
                {
                    await ResidentProfileSettingsChecks.RunAsync(clients[0], clients[1], ResidentProfileField.HideAge, token);
                }
                else if (feature == "resident-search-visibility")
                {
                    await ResidentProfileSettingsChecks.RunAsync(clients[0], clients[1], ResidentProfileField.AllowPublish, token);
                }
                else
                {
                    await RunExperimentAsync(clients[0], clients.Length == 2 ? clients[1] : null, token);
                }
                token.ThrowIfCancellationRequested();
                passed = true;
            }
            catch (ConnectionException error)
            {
                WriteStatus("startup-result", error.Code, activeBot);
            }
            catch (GridException error)
            {
                WriteStatus("failure", error.Code.ToString(), activeBot, error.HttpStatus, error.RequestError?.ToString());
            }
            catch (ObjectException error)
            {
                WriteStatus("failure", error.Code, activeBot);
                if (string.IsNullOrEmpty(error.Detail) == false)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "failure-detail", code = error.Code, detail = error.Detail }));
                }
            }
            catch (ResidentProfileException error)
            {
                WriteStatus("failure", error.Code, activeBot);
            }
            catch (AvatarSeatingException error)
            {
                WriteStatus("failure", error.Code, activeBot);
            }
            catch (AnimationException error)
            {
                WriteStatus("failure", error.Code, activeBot);
            }
            catch (MapException error)
            {
                WriteStatus("failure", error.Code, activeBot);
            }
            catch (ScriptPermissionException error)
            {
                WriteStatus("failure", error.Code, activeBot);
            }
            catch (ScriptDialogException error)
            {
                WriteStatus("failure", error.Code, activeBot);
            }
            catch (MoneyException error)
            {
                WriteStatus("failure", error.Code, activeBot);
            }
            catch (LiveCheckException error)
            {
                WriteStatus("failure", error.Code, activeBot);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == true)
            {
                WriteStatus("failure", "LiveTestCanceledOrTimedOut", activeBot);
            }
            catch (Exception error)
            {
                // Keep an unexpected harness exception bounded: report its safe type, then run the logout path.
                // LIBFOPSLOP_TRACE_EXCEPTIONS=1 adds the full exception on stderr for local debugging.
                WriteStatus("failure", "LiveTest" + error.GetType().Name, activeBot);
                if (Environment.GetEnvironmentVariable("LIBFOPSLOP_TRACE_EXCEPTIONS") == "1")
                {
                    Console.Error.WriteLine(error);
                }
            }
            finally
            {
                outcomes = await Task.WhenAll(clients.Select((client, index) => CloseAsync(client, observers[index], index + 1, earlyLogouts[index])));
            }

            var succeeded = passed && outcomes.All(outcome => outcome == LogoutOutcome.PeerConfirmed);
            WriteStatus("result", succeeded ? "Passed" : "Failed");
            return succeeded ? 0 : 1;
        }

        private static Task RunExperimentAsync(SecondLifeClient first, SecondLifeClient? second, CancellationToken token)
        {
            // Temporary experiments go here; both requested bots have completed region entry.
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        private static async Task ObserveAsync(SecondLifeClient client, int bot)
        {
            await foreach (var update in client.ReadEventsAsync())
            {
                switch (update)
                {
                    case ConnectionEvent connection:
                        WriteStatus("stage", connection.Stage.ToString(), bot);
                        break;
                    case RegionEnteredEvent region:
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "region",
                            bot,
                            name = region.Name,
                            handle = region.RegionHandle,
                            flags = region.Flags,
                            scriptsDisabled = region.ScriptExecutionDisabled
                        }));
                        break;
                    case ConnectionFailureEvent failure:
                        WriteStatus("failure", failure.Code, bot, failure.HttpStatus, failure.HttpRequestError?.ToString(), failure.SocketError?.ToString());
                        break;
                    case LogoutEvent logout:
                        WriteStatus("logout", logout.Outcome.ToString(), bot);
                        break;
                    case ObjectOperationUnconfirmedEvent unconfirmed:
                        WriteStatus("object-unconfirmed", unconfirmed.Code, bot);
                        break;
                    case ObjectInventoryCopyReplyObservedEvent copyReply:
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "object-copy-reply",
                            decoded = copyReply.Decoded,
                            transactionMatched = copyReply.TransactionMatched,
                            items = copyReply.ItemCount,
                            folderMatches = copyReply.FolderMatches,
                            zeroCallbacks = copyReply.ZeroCallbacks
                        }));
                        break;
                    case ObjectInventoryCopyReadbackObservedEvent copyReadback:
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "object-copy-readback",
                            candidates = copyReadback.CandidateCount,
                            matching = copyReadback.MatchingCount,
                            observedItemMatched = copyReadback.ObservedItemMatched
                        }));
                        break;
                    case ObjectInventoryCopyItemObservedEvent copyItem:
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "object-copy-item",
                            ownerMatched = copyItem.OwnerMatched,
                            creatorMatched = copyItem.CreatorMatched,
                            parentMatched = copyItem.ParentMatched,
                            nameMatched = copyItem.NameMatched,
                            typeMatched = copyItem.TypeMatched,
                            assetAssigned = copyItem.AssetAssigned,
                            wireAssetAssigned = copyItem.WireAssetAssigned,
                            assetFieldPresent = copyItem.AssetFieldPresent,
                            shadowFieldPresent = copyItem.ShadowFieldPresent
                        }));
                        break;
                    case SimulatorAlertEvent alert:
                        WriteStatus("simulator-alert", ClassifyAlert(alert), bot);
                        break;
                }
            }
        }

        private static async Task ObserveTargetAsync(SecondLifeClient observer, Guid targetId, CancellationToken token)
        {
            using var updates = observer.Subscribe<AvatarChangedEvent>();
            var lastReport = DateTimeOffset.MinValue;
            try
            {
                await foreach (var changed in updates.ReadAllAsync(token).ConfigureAwait(false))
                {
                    if (changed.Entity.Id != targetId
                        || changed.Change == SceneChange.Removed
                        || changed.Entity.Position is not { } position
                        || (DateTimeOffset.UtcNow - lastReport).TotalMilliseconds < 300)
                    {
                        continue;
                    }

                    lastReport = DateTimeOffset.UtcNow;
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "gui-peer-observe",
                        code = "Target",
                        position = FormattableString.Invariant($"{position.X:0.0},{position.Y:0.0},{position.Z:0.0}"),
                    }));
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        private static string ClassifyAlert(SimulatorAlertEvent alert)
        {
            string[] creationNotifications = ["FailedToPlaceObject", "NoNewObjectRegionFull", "NoOwnNoGardening", "CantRezOnLand", "RezFailTooManyRequests",
                "CantCreateCuzParcelFull", "RezAttemptFailed", "NoCanRezObjects", "CantCreateObjectRegionFull", "CantCreateMultipleObjAtLoc",
                "UnableToCreateObjTimeOut", "UnableToCreateObjUnknown"];
            foreach (var name in creationNotifications)
            {
                if (alert.Information.Any(info => info.Name == name) == true || alert.Message.Contains(name, StringComparison.Ordinal) == true)
                {
                    return name;
                }
            }

            return alert.Message switch
            {
                var message when message.Contains("create", StringComparison.OrdinalIgnoreCase) => "ObjectCreationAlert",
                var message when message.Contains("full", StringComparison.OrdinalIgnoreCase) => "CapacityAlert",
                var message when message.Contains("permission", StringComparison.OrdinalIgnoreCase) => "PermissionAlert",
                var message when message.Contains("parcel", StringComparison.OrdinalIgnoreCase) => "ParcelAlert",
                var message when message.Contains("rez", StringComparison.OrdinalIgnoreCase) => "RezAlert",
                _ => "SimulatorAlertReceived",
            };
        }

        private static async Task<LogoutOutcome> CloseAsync(SecondLifeClient client, Task observer, int bot, LogoutOutcome? early = null)
        {
            LogoutOutcome outcome;
            try
            {
                outcome = early ?? await client.DisconnectAsync();
            }
            finally
            {
                await client.DisposeAsync();
                await observer;
            }

            WriteStatus("logout-result", outcome.ToString(), bot);
            return outcome;
        }

        private static void WriteStatus(string kind, string code, int? bot = null, int? httpStatus = null, string? httpError = null, string? socketError = null)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind,
                code,
                bot,
                httpStatus,
                httpError,
                socketError,
            }));
        }
    }
}
