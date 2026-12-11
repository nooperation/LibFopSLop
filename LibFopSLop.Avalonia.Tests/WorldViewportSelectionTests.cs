using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldViewportSelectionTests
{
    [Fact]
    public void RightPressRaisesTheContextRequestBeforeRelease()
    {
        var viewport = new WorldViewport();
        var requests = new List<WorldViewport.WorldObjectContextRequest>();
        viewport.ObjectContextRequested += (_, request) => requests.Add(request);

        viewport.InjectPointerPressed(10, 10, "right");

        var request = Assert.Single(requests);
        Assert.Equal(Guid.Empty, request.ObjectId);
        Assert.Null(request.FocusPosition);
        Assert.Null(request.Surface);
        Assert.False(request.IsAvatar);
        Assert.False(request.IsAttachment);
        Assert.True(request.IsTransientSelection);

        // Releasing the button must not raise a second request now that the menu opens on press.
        viewport.InjectPointerReleased();
        Assert.Single(requests);
    }

    [Fact]
    public void LeftPressDoesNotRaiseTheContextRequest()
    {
        var viewport = new WorldViewport();
        var requests = new List<WorldViewport.WorldObjectContextRequest>();
        viewport.ObjectContextRequested += (_, request) => requests.Add(request);

        viewport.InjectPointerPressed(10, 10, "left");
        viewport.InjectPointerReleased();

        Assert.Empty(requests);
    }
}
