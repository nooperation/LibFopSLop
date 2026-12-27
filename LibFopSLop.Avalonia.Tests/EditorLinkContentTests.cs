using System.Text.Json.Nodes;
using LibFopSLop.Avalonia.EditorLink;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.Tests;

public sealed class EditorLinkContentTests
{
    private static readonly Guid s_object = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly DateTime s_now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TheIdOfAScriptIsTheHashTheExtensionLooksFor()
    {
        // md5 of "00000000-0000-0000-0000-000000000000_11111111-2222-3333-4444-555555555555"
        var id = EditorLinkScripts.SubscriptionId(Guid.Empty, s_object);
        Assert.Equal("a1f1372b1a3e87f08f78e640f2934b8c", id);
        Assert.NotEqual(id, EditorLinkScripts.SubscriptionId(s_object, s_object));
        Assert.Equal(
            $"vscode://lindenlab.sl-vscode-plugin/connect?port=9020&object={s_object}&script=abc",
            EditorLinkLauncher.AddressFor(9020, s_object, "abc"));
        Assert.Equal("vscode://lindenlab.sl-vscode-plugin/connect?port=9021&script=abc", EditorLinkLauncher.AddressFor(9021, Guid.Empty, "abc"));
    }

    [Theory]
    [InlineData("luau", false, "mono", "lsl-luau")]
    [InlineData("luau", true, null, "luau")]
    [InlineData("mono", true, "luau", null)]
    [InlineData(null, false, "", "mono")]
    [InlineData(null, false, "lsl2", "lsl2")]
    [InlineData(null, false, "luau", "lsl-luau")]
    [InlineData("mono", false, "lsl2", "mono")]
    [InlineData("other", false, "mono", null)]
    public void TheCompileTargetFollowsTheLanguage(string? asked, bool isLua, string? runtime, string? expected)
    {
        Assert.Equal(expected, EditorLinkScripts.TargetFor(asked, isLua, runtime));
    }

    [Fact]
    public void CompilerMessagesCountFromOne()
    {
        var lsl = EditorLinkScripts.Diagnostics([ScriptEditorText.ToErrorRow("(4, 2) : ERROR : Syntax error"), ScriptEditorText.ToErrorRow("Too big")], isLuau: false);
        Assert.Equal((5, 3, "ERROR", "Syntax error"), Read(lsl[0]!));
        Assert.Equal((0, 0, "ERROR", "Too big"), Read(lsl[1]!));
        var luau = EditorLinkScripts.Diagnostics([ScriptEditorText.ToErrorRow("script:12: unexpected symbol")], isLuau: true);
        Assert.Equal((12, 0, "ERROR", "unexpected symbol"), Read(luau[0]!));

        // From an included file: the place in the script comes from the preprocessor
        var moved = EditorLinkScripts.Diagnostics([new ScriptErrorRow("\"lib\" (9, 0) : ERROR : Name not defined", 2, 0)], isLuau: false);
        Assert.Equal(3, (int?)moved[0]!["row"]);

        static (int?, int?, string?, string?) Read(JsonNode node) => ((int?)node["row"], (int?)node["column"], (string?)node["level"], (string?)node["message"]);
    }

    [Fact]
    public void ARunTimeErrorIsPutTogether()
    {
        var runtime = new EditorLinkRuntime();
        Assert.Empty(runtime.Add(s_object, "Door", "Door [script:New Script] Script run-time error", true, s_now));
        Assert.Empty(runtime.Add(s_object, "Door", "Math Error", true, s_now));
        Assert.Null(runtime.TakeDue(s_now));
        var error = runtime.TakeDue(s_now + EditorLinkRuntime.Patience);
        Assert.NotNull(error);
        Assert.True(error.IsError);
        Assert.Equal(("New Script", "Math Error", 0), (error.ScriptName, error.Error, error.Line));
        Assert.False(runtime.IsWaiting);

        runtime.Add(s_object, "Door", "Door [script:b.luau] Script run-time error\nb:7: attempt to index nil\nb:9 function f", true, s_now);
        var other = runtime.Add(Guid.NewGuid(), "Lamp", "hello", false, s_now);
        Assert.Equal(2, other.Count);
        Assert.Equal(("attempt to index nil", 7, 2), (other[0].Error, other[0].Line, other[0].Stack.Count));
        Assert.Equal((false, "hello", false), (other[1].IsError, other[1].Text, other[1].IsDebug));
    }

    [Fact]
    public void AnObjectShowsItsScriptsAndNotecards()
    {
        var link = Guid.NewGuid();
        var described = EditorLinkObject.Describe(
            [
                new EditorLinkPart(s_object, null, [Item("Main", 10, 1, "luau", true), Item("Photo", 0, 0, null, null), Item("Read me", 7, 0, null, null)]),
                new EditorLinkPart(link, null, []),
            ],
            "Sandbox",
            canSaveBack: false);
        var items = described["inventory"]!.AsArray();
        Assert.Equal(["Main", "Read me"], items.Select(static item => (string?)item!["name"]));
        Assert.Equal(("script", 1, "luau", true), ((string?)items[0]!["type"], (int?)items[0]!["subtype"], (string?)items[0]!["vm"], (bool?)items[0]!["running"]));
        Assert.Equal("notecard", (string?)items[1]!["type"]);
        Assert.Null(items[1]!["vm"]);
        Assert.Equal(0x0000E000u, (uint?)items[0]!["permissions"]!["next_owner"]);
        var part = Assert.Single(described["linked_objects"]!.AsArray())!;
        Assert.Equal((link.ToString(), 2, "Link #2"), ((string?)part["link_id"], (int?)part["link_number"], (string?)part["link_name"]));
    }

    [Fact]
    public void LlsdBecomesJson()
    {
        var value = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
        {
            ["list"] = new LlsdXml.Array([new LlsdXml.Scalar<int>(3), new LlsdXml.Undefined(), new LlsdXml.Scalar<bool>(true)]),
            ["real"] = new LlsdXml.Scalar<double>(double.NaN),
            ["id"] = new LlsdXml.Scalar<Guid>(s_object),
        });
        Assert.Equal($$"""{"list":[3,null,true],"real":0,"id":"{{s_object}}"}""", EditorLinkJson.FromLlsd(value)!.ToJsonString());
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Microsoft VS Code\\bin\\code.cmd\" \"%s\"", true)]
    [InlineData("code %s", true)]
    [InlineData("notepad++.exe %s", false)]
    [InlineData("", false)]
    public void VisualStudioCodeIsKnownByItsProgram(string command, bool expected)
    {
        Assert.Equal(expected, EditorLinkLauncher.IsVisualStudioCode(command));
    }

    private static ObjectInventoryItem Item(string name, int type, int flags, string? runtime, bool? running)
    {
        var item = new InventoryItem(Guid.NewGuid(), s_object, name, string.Empty, type, type, flags);
        var details = new InventoryItemDetails(item, null, null, null, null, null, 0x7FFFFFFF, 0x7FFFFFFF, 0, 0, 0xE000, null, null, null, null, null, null, null);
        return new ObjectInventoryItem(details, running, null, runtime);
    }
}
