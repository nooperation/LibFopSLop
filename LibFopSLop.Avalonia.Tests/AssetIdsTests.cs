using Avalonia.Automation;
using Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AssetIdsTests
{
    [Fact]
    public void AnIdThatMayNotBeCopiedIsNotShownButStaysInUse()
    {
        var box = new TextBox();
        var id = Guid.NewGuid();
        AssetIds.Show(box, id, mayCopy: false);

        Assert.Equal(string.Empty, box.Text);
        Assert.Equal(ShownAssetId.HiddenText, box.PlaceholderText);
        Assert.Equal(ShownAssetId.HiddenText, AutomationProperties.GetHelpText(box));
        Assert.True(AssetIds.TryRead(box, out var read));
        Assert.Equal(id, read);
    }

    [Fact]
    public void ATypedIdTakesThePlaceOfTheHiddenOne()
    {
        var box = new TextBox();
        AssetIds.Show(box, Guid.NewGuid(), mayCopy: false);
        var typed = Guid.NewGuid();
        box.Text = typed.ToString();
        Assert.True(AssetIds.TryRead(box, out var read));
        Assert.Equal(typed, read);

        box.Text = "no id";
        Assert.False(AssetIds.TryRead(box, out _));
    }

    [Fact]
    public void TheNextIdForgetsTheHiddenOne()
    {
        var box = new TextBox();
        AssetIds.Show(box, Guid.NewGuid(), mayCopy: false);
        AssetIds.Show(box, Guid.Empty, mayCopy: false);
        Assert.Equal(Guid.Empty.ToString(), box.Text);
        Assert.Null(box.PlaceholderText);

        AssetIds.Show(box, Guid.NewGuid(), mayCopy: false);
        AssetIds.Clear(box);
        Assert.False(AssetIds.TryRead(box, out _));
    }

    [Fact]
    public void AnOptionalPictureStaysWhileItsIdIsHiddenAndCanBeRemoved()
    {
        var field = new AssetIdField("Snapshot");
        var id = Guid.NewGuid();
        field.Show(id, mayShow: false);
        Assert.Equal(string.Empty, field.Text);
        Assert.Equal(ShownAssetId.HiddenText, field.Hint);
        Assert.Equal(id, field.Read());

        field.RemoveCommand.Execute(null);
        Assert.Null(field.Hint);
        Assert.Equal(Guid.Empty, field.Read());

        field.Show(id, mayShow: true);
        Assert.Equal(id.ToString(), field.Text);
        field.Text = "no id";
        Assert.Throws<InvalidOperationException>(() => field.Read());
    }
}
