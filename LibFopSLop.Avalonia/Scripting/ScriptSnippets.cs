namespace LibFopSLop.Avalonia.Scripting
{
    /// <summary>
    /// A code shape typed as a short word and expanded with Tab ("if" → an if block). <see cref="Body"/> uses '\n' and
    /// four-space indents relative to the line it lands on, and "$0" for where the caret goes.
    /// </summary>
    public sealed record ScriptSnippet(string Trigger, string Title, string Body, bool Luau, bool TopLevel = false);

    /// <summary>A whole starter script for File ▸ New from template.</summary>
    public sealed record ScriptTemplate(string Title, string Description, string Body, bool Luau);

    /// <summary>
    /// Snippets and starter scripts. Beyond upstream: the official editor only inserts a bare keyword from its Insert
    /// list (LLScriptEdCore::onBtnInsertFunction, llpreviewscript.cpp:1132-1143) and starts new scripts from one fixed
    /// default (the server's "Hello, Avatar!" script).
    /// </summary>
    public static class ScriptSnippets
    {
        public static IReadOnlyList<ScriptSnippet> All { get; } =
        [
            new("if", "if block", "if ($0)\n{\n    \n}", false),
            new("ifelse", "if / else blocks", "if ($0)\n{\n    \n}\nelse\n{\n    \n}", false),
            new("else", "else block", "else\n{\n    $0\n}", false),
            new("elseif", "else if block", "else if ($0)\n{\n    \n}", false),
            new("for", "counting loop", "integer i;\nfor (i = 0; i < $0; ++i)\n{\n    \n}", false),
            new("forlist", "loop over a list", "integer i;\ninteger count = llGetListLength($0);\nfor (i = 0; i < count; ++i)\n{\n    \n}", false),
            new("while", "while loop", "while ($0)\n{\n    \n}", false),
            new("do", "do / while loop", "do\n{\n    $0\n}\nwhile ();", false),
            new("default", "default state", "default\n{\n    state_entry()\n    {\n        $0\n    }\n}", false, TopLevel: true),
            new("state", "another state", "state $0\n{\n    state_entry()\n    {\n        \n    }\n}", false, TopLevel: true),
            new("listen", "listen on a channel", "llListen($0, \"\", NULL_KEY, \"\");", false),
            new("timer", "repeat every few seconds", "llSetTimerEvent($0);", false),
            new("detected", "who touched", "key toucher = llDetectedKey(0);\nstring name = llDetectedName(0);\n$0", false),

            new("if", "if block", "if $0 then\n    \nend", true),
            new("ifelse", "if / else blocks", "if $0 then\n    \nelse\n    \nend", true),
            new("for", "counting loop", "for i = 1, $0 do\n    \nend", true),
            new("forlist", "loop over a table", "for index, value in $0 do\n    \nend", true),
            new("while", "while loop", "while $0 do\n    \nend", true),
            new("function", "function", "local function $0()\n    \nend", true),
        ];

        /// <summary>The snippet whose trigger is the word that ends at <paramref name="caret"/>, for this language and place.</summary>
        public static ScriptSnippet? Find(string text, int caret, bool luau, ScriptScope scope, ScriptCodeMask mask)
        {
            if (caret <= 0 || caret > text.Length || (caret < text.Length && ScriptCodeAssist.IsWordChar(text[caret])) || mask.IsCode(caret - 1) == false)
            {
                return null;
            }

            var start = ScriptCodeAssist.WordStart(text, caret, false);
            if (start >= caret || (start > 0 && text[start - 1] == '.'))
            {
                return null;
            }

            // Only as the first word of its line, so "x = if" or "else if" mid-line is left alone.
            var lineStart = ScriptCodeAssist.LineStart(text, start);
            if (text.AsSpan(lineStart, start - lineStart).IsWhiteSpace() == false)
            {
                return null;
            }

            var word = text.AsSpan(start, caret - start);
            foreach (var snippet in All)
            {
                if (snippet.Luau == luau && word.SequenceEqual(snippet.Trigger)
                    && (luau || snippet.TopLevel == (scope == ScriptScope.Global)))
                {
                    return snippet;
                }
            }

            return null;
        }

        /// <summary>Replaces [start, end) with the snippet, indented like the line it starts on, caret at "$0".</summary>
        public static ScriptTextEdit Expand(string text, int start, int end, ScriptSnippet snippet) =>
            Insert(text, start, end, snippet.Body);

        /// <summary>Inserts a "$0"-marked body at [start, end), each later line indented like the first.</summary>
        public static ScriptTextEdit Insert(string text, int start, int end, string body)
        {
            var indent = ScriptCodeAssist.LeadingWhitespace(text, ScriptCodeAssist.LineStart(text, start));
            var expanded = body.Replace("\n", "\n" + indent, StringComparison.Ordinal);
            var marker = expanded.IndexOf("$0", StringComparison.Ordinal);
            if (marker >= 0)
            {
                expanded = expanded.Remove(marker, 2);
            }

            return new ScriptTextEdit(start, end, expanded, start + (marker >= 0 ? marker : expanded.Length));
        }

        public static IReadOnlyList<ScriptTemplate> Templates { get; } =
        [
            new("Hello", "Says hello when it starts and when touched.",
                "default\n{\n    state_entry()\n    {\n        llSay(0, \"Hello, Avatar!\");\n    }\n\n    touch_start(integer total_number)\n    {\n        llSay(0, \"Touched by \" + llDetectedName(0) + \".\");\n    }\n}\n", false),
            new("Floating text", "Shows text above the object.",
                "string TEXT = \"Hello!\";\nvector COLOR = <1.0, 1.0, 1.0>;  // red, green, blue from 0 to 1\nfloat ALPHA = 1.0;               // 1 = solid, 0 = invisible\n\ndefault\n{\n    state_entry()\n    {\n        llSetText(TEXT, COLOR, ALPHA);\n    }\n}\n", false),
            new("Touch toggle", "Switches between on and off each time it is touched.",
                "integer on = FALSE;\n\ndefault\n{\n    touch_start(integer total_number)\n    {\n        on = !on;\n        if (on)\n        {\n            llSetColor(<0.0, 1.0, 0.0>, ALL_SIDES);\n            llSay(0, \"On\");\n        }\n        else\n        {\n            llSetColor(<1.0, 0.0, 0.0>, ALL_SIDES);\n            llSay(0, \"Off\");\n        }\n    }\n}\n", false),
            new("Timer", "Does something every few seconds.",
                "float SECONDS = 5.0;\ninteger count = 0;\n\ndefault\n{\n    state_entry()\n    {\n        llSetTimerEvent(SECONDS);\n    }\n\n    timer()\n    {\n        count++;\n        llSetText(\"Ticks: \" + (string)count, <1.0, 1.0, 1.0>, 1.0);\n    }\n}\n", false),
            new("Chat listener", "Answers what is said on a chat channel.",
                "integer CHANNEL = 7;  // say \"/7 hello\" in chat\n\ndefault\n{\n    state_entry()\n    {\n        llListen(CHANNEL, \"\", NULL_KEY, \"\");\n        llOwnerSay(\"Listening on channel \" + (string)CHANNEL);\n    }\n\n    listen(integer channel, string name, key id, string message)\n    {\n        llSay(0, name + \" said: \" + message);\n    }\n}\n", false),
            new("Menu", "Opens a button menu for whoever touches it.",
                "integer CHANNEL = -12345;\nlist BUTTONS = [\"Red\", \"Green\", \"Blue\"];\n\ndefault\n{\n    state_entry()\n    {\n        llListen(CHANNEL, \"\", NULL_KEY, \"\");\n    }\n\n    touch_start(integer total_number)\n    {\n        llDialog(llDetectedKey(0), \"Pick a colour\", BUTTONS, CHANNEL);\n    }\n\n    listen(integer channel, string name, key id, string message)\n    {\n        if (message == \"Red\") llSetColor(<1.0, 0.0, 0.0>, ALL_SIDES);\n        else if (message == \"Green\") llSetColor(<0.0, 1.0, 0.0>, ALL_SIDES);\n        else if (message == \"Blue\") llSetColor(<0.0, 0.0, 1.0>, ALL_SIDES);\n    }\n}\n", false),
            new("Sit target", "Lets avatars sit at a set spot and plays an animation.",
                "vector OFFSET = <0.0, 0.0, 0.5>;\nstring ANIMATION = \"sit\";  // or the name of an animation in the object\n\ndefault\n{\n    state_entry()\n    {\n        llSitTarget(OFFSET, ZERO_ROTATION);\n    }\n\n    changed(integer change)\n    {\n        if (change & CHANGED_LINK)\n        {\n            key sitter = llAvatarOnSitTarget();\n            if (sitter != NULL_KEY)\n            {\n                llRequestPermissions(sitter, PERMISSION_TRIGGER_ANIMATION);\n            }\n        }\n    }\n\n    run_time_permissions(integer permissions)\n    {\n        if (permissions & PERMISSION_TRIGGER_ANIMATION)\n        {\n            llStopAnimation(\"sit\");\n            llStartAnimation(ANIMATION);\n        }\n    }\n}\n", false),
            new("Give item", "Gives the first item in the object to whoever touches it.",
                "default\n{\n    touch_start(integer total_number)\n    {\n        string item = llGetInventoryName(INVENTORY_ALL, 0);\n        if (item == llGetScriptName())\n        {\n            item = llGetInventoryName(INVENTORY_ALL, 1);\n        }\n\n        if (item != \"\")\n        {\n            llGiveInventory(llDetectedKey(0), item);\n        }\n    }\n}\n", false),
            new("Rotate", "Spins the object smoothly.",
                "vector AXIS = <0.0, 0.0, 1.0>;  // spin around up\nfloat SPEED = 1.0;              // radians per second\n\ndefault\n{\n    state_entry()\n    {\n        llTargetOmega(AXIS, SPEED, 1.0);\n    }\n}\n", false),
            new("Two states", "Moves between an idle and an active state.",
                "default\n{\n    state_entry()\n    {\n        llSetText(\"Idle - touch to start\", <1.0, 1.0, 1.0>, 1.0);\n    }\n\n    touch_start(integer total_number)\n    {\n        state active;\n    }\n}\n\nstate active\n{\n    state_entry()\n    {\n        llSetText(\"Active - touch to stop\", <0.0, 1.0, 0.0>, 1.0);\n    }\n\n    touch_start(integer total_number)\n    {\n        state default;\n    }\n}\n", false),

            new("Hello", "Says hello and shows floating text when it starts.",
                "-- SLua runs the top of the script once when it starts.\nll.Say(0, \"Hello, Avatar!\")\nll.SetText(\"Hello!\", vector(1, 1, 1), 1)\n", true),
        ];
    }
}
