using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Views;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class GestureWindowTests
{
    [Fact]
    public void AStepKeepsAnAssetWhoseIdIsHidden()
    {
        var id = Guid.NewGuid();
        var step = GestureEditorViewModel.FromStep(new GestureSoundStep("Bell", id, 0), static _ => false);
        Assert.Equal(string.Empty, step.AssetIdText);
        Assert.Equal(ShownAssetId.HiddenText, step.AssetIdHint);
        Assert.Equal(id, Assert.IsType<GestureSoundStep>(step.ToStep()).SoundAssetId);

        var typed = Guid.NewGuid();
        step.AssetIdText = typed.ToString();
        Assert.Equal(typed, Assert.IsType<GestureSoundStep>(step.ToStep()).SoundAssetId);

        var shown = GestureEditorViewModel.FromStep(new GestureSoundStep("Bell", id, 0), static _ => true);
        Assert.Equal(id.ToString(), shown.AssetIdText);
        Assert.Null(shown.AssetIdHint);
    }

    [Theory]
    [InlineData(ObjectPermissionBits.Copy | ObjectPermissionBits.Modify | ObjectPermissionBits.Transfer, false, true)]
    [InlineData(ObjectPermissionBits.Copy | ObjectPermissionBits.Modify, false, false)]
    [InlineData(ObjectPermissionBits.Copy, true, true)]
    public void AnAssetIdTakesEveryPermission(ObjectPermissionBits rights, bool isLibrary, bool shown)
    {
        var id = Guid.NewGuid();
        Assert.Equal(shown, ShownAssetId.MayCopy(id, (uint)rights, isLibrary));
        Assert.Equal(shown ? id.ToString() : ShownAssetId.HiddenText, ShownAssetId.Text(id, (uint)rights, isLibrary));
        Assert.Equal("Not reported", ShownAssetId.Text(null, (uint)rights, isLibrary));
        Assert.False(ShownAssetId.MayCopy(id, null, false));
    }

    [Fact]
    public void AnAnimationStepCanStartOrStop()
    {
        var step = new GestureStepViewModel(GestureStepKind.Animation) { Name = "Wave", AssetIdText = Guid.NewGuid().ToString() };
        Assert.Equal("Start animation: Wave", step.Summary);
        step.StopsAnimation = true;
        Assert.Equal("Stop animation: Wave", step.Summary);
        Assert.False(step.StartsAnimation);
        Assert.Equal(GestureClient.AnimFlagStop, step.ToStep().Flags);
    }

    [Fact]
    public void AWaitStepSaysWhatItWaitsFor()
    {
        var step = new GestureStepViewModel(GestureStepKind.Wait, GestureClient.WaitFlagTime) { WaitSecondsText = "2.5" };
        Assert.Equal("Wait: 2.5 seconds", step.Summary);
        step.WaitsForAnimations = true;
        step.WaitsForKey = true;
        Assert.Equal("Wait: until the key is released, 2.5 seconds, until animations are done", step.Summary);
        Assert.Equal(new GestureWaitStep(2.5f, 7), step.ToStep());
    }

    [Fact]
    public void AnUnfinishedStepSaysWhatIsMissing()
    {
        var step = new GestureStepViewModel(GestureStepKind.Animation);
        Assert.Equal("Choose an animation.", Assert.Throws<InvalidOperationException>(step.ToStep).Message);
        step.AssetIdText = "wave";
        Assert.Equal("The asset UUID is not valid.", Assert.Throws<InvalidOperationException>(step.ToStep).Message);
        var id = Guid.NewGuid();
        step.AssetIdText = $" {id} ";
        Assert.Equal(new GestureAnimationStep("Animation", id), step.ToStep());
    }

    [Fact]
    public void ALineBreakInChatBecomesASpace()
    {
        var step = new GestureStepViewModel(GestureStepKind.Chat) { ChatText = "one\r\ntwo\n" };
        Assert.Equal("one two", Assert.IsType<GestureChatStep>(step.ToStep()).ChatText);
    }

    [Fact]
    public void SecondsCountOnlyWithTheTimeBox()
    {
        var step = new GestureStepViewModel(GestureStepKind.Wait, GestureClient.WaitFlagAllAnimations) { WaitSecondsText = "soon" };
        Assert.Equal(new GestureWaitStep(0, GestureClient.WaitFlagAllAnimations), step.ToStep());
        step.WaitsForTime = true;
        Assert.Throws<InvalidOperationException>(step.ToStep);
    }

    [Theory]
    [InlineData(GestureKeyboard.MaskAlt, "Alt")]
    [InlineData(GestureKeyboard.MaskControl | GestureKeyboard.MaskShift, "Ctrl+Shift")]
    [InlineData(0x10u, "0x10")]
    public void UnusualModifiersKeepTheirNames(uint mask, string expected)
    {
        Assert.Equal(expected, GestureEditorViewModel.DescribeModifiers(mask));
    }

    [Fact]
    public void RowsAreFilteredByNameTriggerAndState()
    {
        var row = new GestureRow(Guid.NewGuid()) { Name = "Big wave", Trigger = "/hi", KeyText = "Shift+F3" };
        Assert.True(GesturesWindow.Matches(row, "WAVE", activeOnly: false));
        Assert.True(GesturesWindow.Matches(row, "/h", activeOnly: false));
        Assert.False(GesturesWindow.Matches(row, "bow", activeOnly: false));
        Assert.False(GesturesWindow.Matches(row, string.Empty, activeOnly: true));
        row.IsActive = true;
        row.IsPlaying = true;
        Assert.True(GesturesWindow.Matches(row, string.Empty, activeOnly: true));
        Assert.Equal("Big wave (playing), active, trigger /hi, key Shift+F3", row.AccessibleName);
    }

    [Fact]
    public void FoldersInTrashAreFoundThroughTheirParents()
    {
        var root = new InventoryFolder(Guid.NewGuid(), Guid.Empty, "My Inventory", 8, 1);
        var trash = new InventoryFolder(Guid.NewGuid(), root.Id, "Trash", 14, 1);
        var old = new InventoryFolder(Guid.NewGuid(), trash.Id, "Old", -1, 1);
        var gestures = new InventoryFolder(Guid.NewGuid(), root.Id, "Gestures", 21, 1);
        var folders = new[] { root, trash, old, gestures }.ToDictionary(folder => folder.Id);
        Assert.True(MainViewModel.IsBelow(folders, old.Id, folder => folder.PreferredType == 14));
        Assert.False(MainViewModel.IsBelow(folders, gestures.Id, folder => folder.PreferredType == 14));
        Assert.False(MainViewModel.IsBelow(folders, Guid.NewGuid(), folder => folder.PreferredType == 14));

        // A folder that is its own parent does not hang the search
        var loop = new InventoryFolder(Guid.NewGuid(), Guid.Empty, "Loop", -1, 1);
        folders[loop.Id] = loop with { ParentId = loop.Id };
        Assert.False(MainViewModel.IsBelow(folders, loop.Id, folder => folder.PreferredType == 14));
    }
}
