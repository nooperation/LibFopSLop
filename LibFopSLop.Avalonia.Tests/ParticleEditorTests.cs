using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ParticleEditorTests
{
    private readonly FakeHost _host = new();

    private ParticleEditorViewModel Open() => new(_host, Guid.NewGuid(), "Box");

    [Fact]
    public void WritingBackWhatABoxShowsChangesNothing()
    {
        var editor = Open();
        editor.System = editor.System with
        {
            BurstRate = 25 / 256f,
            BurstRadius = 100,
            Particle = editor.System.Particle with { StartScale = new(1 / 32f, 3 / 32f) },
        };
        var before = editor.System;

        foreach (var number in editor.Emission.Concat(editor.Movement).Concat(editor.Look))
        {
            number.Exact = number.Exact;
            number.Slide = number.Slide;
        }

        Assert.Equal(before, editor.System);
    }

    [Fact]
    public void NumbersStayInTheRangeOfAScript()
    {
        var editor = Open();

        editor.Emission.Single(static number => number.Label.StartsWith("Particles in")).Exact = 900;
        editor.Movement.Single(static number => number.Label.StartsWith("Push up")).Exact = -500;

        Assert.Equal(255, editor.System.BurstPartCount);
        Assert.Equal(-100, editor.System.Acceleration.Z);
    }

    [Fact]
    public void ColoursAreReadFromTheirCode()
    {
        var editor = Open();

        editor.StartColor = "ff8000";
        editor.EndColor = "nothing";

        Assert.Equal("#FF8000", editor.StartColor);
        Assert.Equal("#CCF2FF", editor.EndColor);
    }

    [Fact]
    public void ATextThatIsNoColourOrIdGoesBackToTheOneInUse()
    {
        var editor = Open();
        editor.StartColor = "#FF0000";
        editor.StartColor = "red";
        editor.Texture = "abc";

        Assert.Equal("#FF0000", editor.Settle(nameof(editor.StartColor), "red"));
        Assert.Contains("“red” is not a colour", editor.Status);
        Assert.Equal(string.Empty, editor.Settle(nameof(editor.Texture), "abc"));
        Assert.Contains("“abc” is not the id", editor.Status);
    }

    [Fact]
    public void TheTargetGoesIntoTheScript()
    {
        var editor = Open();

        editor.Target = editor.Targets.Single(static choice => choice.Value == ParticleTarget.Owner);

        Assert.Contains("llGetOwner()", editor.Script);
        Assert.False(editor.HasTargetId);
        Assert.Equal(_host.SelfId, _host.Shown?.TargetId);
    }

    [Fact]
    public void AnObjectWithParticlesKeepsThemUntilSomethingChanges()
    {
        _host.Own = ParticleTemplates.All[2].System with { TargetId = Guid.NewGuid() };
        var editor = Open();

        Assert.Equal(_host.Own, _host.Shown);
        Assert.True(editor.HasTargetId);

        editor.LookSwitches[0].IsOn = false;
        Assert.NotEqual(_host.Own, _host.Shown);

        editor.Close();
        Assert.Null(_host.Shown);
    }

    private sealed class FakeHost : IParticleHost
    {
        public Guid SelfId { get; } = Guid.NewGuid();

        public SimParticleSystem? Own { get; set; }

        public SimParticleSystem? Shown { get; private set; }

        public SimParticleSystem? GetParticles(Guid objectId) => Own;

        public void SetParticlePreview(Guid objectId, SimParticleSystem? system) => Shown = system;

        public Task<string> SaveParticlesAsync(Guid objectId, SimParticleSystem system, ParticleTarget target) => Task.FromResult(string.Empty);

        public Task<string> StopParticlesAsync(Guid objectId) => Task.FromResult(string.Empty);
    }

    [Fact]
    public void EveryTemplateCanBeWritten()
    {
        Assert.All(ParticleTemplates.All, static entry => Assert.Contains("llParticleSystem([", ParticleScript.Write(entry.System, ParticleTarget.None)));
        Assert.All(ParticleTemplates.All, static entry => Assert.True(entry.System.Particle.StartScale.X >= 1 / 32f));
    }
}
