using JarvisLite.Core.Commands;
using JarvisLite.Core.Models;
using JarvisLite.Core.Security;
using Xunit;

namespace JarvisLite.Core.Tests;

public sealed class CommandParserAndExecutorTests
{
    private readonly CommandParser _parser = new();

    [Theory]
    [InlineData("Open Notepad", CommandId.OpenNotepad)]
    [InlineData("Hey Jarvis, please open notepad!", CommandId.OpenNotepad)]
    [InlineData("Open Calculator", CommandId.OpenCalculator)]
    [InlineData("open calc", CommandId.OpenCalculator)]
    [InlineData("Open Paint", CommandId.OpenPaint)]
    [InlineData("Open Visual Studio Code", CommandId.OpenVsCode)]
    [InlineData("open vscode", CommandId.OpenVsCode)]
    [InlineData("Open Visual Studio", CommandId.OpenVisualStudio)]
    [InlineData("What time is it?", CommandId.GetTime)]
    [InlineData("What's today's date?", CommandId.GetDate)]
    [InlineData("Stop listening", CommandId.StopListening)]
    [InlineData("Goodbye Bipin", CommandId.Goodbye)]
    [InlineData("Hey Bipin, please open notepad!", CommandId.OpenNotepad)]
    [InlineData("हे बिपिन, नोटपैड खोल दो।", CommandId.OpenNotepad)]
    [InlineData("अलविदा बिपिन", CommandId.Goodbye)]
    [InlineData("Goodbye Jarvis", CommandId.Goodbye)]
    [InlineData("नोटपैड खोलो", CommandId.OpenNotepad)]
    [InlineData("हे जार्विस, कृपया नोटपैड खोल दो।", CommandId.OpenNotepad)]
    [InlineData("कैलकुलेटर खोलो", CommandId.OpenCalculator)]
    [InlineData("पेंट खोलो", CommandId.OpenPaint)]
    [InlineData("वीएस कोड खोलो", CommandId.OpenVsCode)]
    [InlineData("विजुअल स्टूडियो खोलो", CommandId.OpenVisualStudio)]
    [InlineData("टाइम क्या हुआ है", CommandId.GetTime)]
    [InlineData("समय बताओ", CommandId.GetTime)]
    [InlineData("आज की तारीख क्या है", CommandId.GetDate)]
    [InlineData("सुनना बंद करो", CommandId.StopListening)]
    [InlineData("अलविदा जार्विस", CommandId.Goodbye)]
    [InlineData("notepad kholo", CommandId.OpenNotepad)]
    [InlineData("time batao", CommandId.GetTime)]
    [InlineData("aaj ki tarikh kya hai", CommandId.GetDate)]
    [InlineData("Close Notepad", CommandId.CloseNotepad)]
    [InlineData("नोटपैड बंद करो", CommandId.CloseNotepad)]
    [InlineData("Close Calculator", CommandId.CloseCalculator)]
    [InlineData("कैलकुलेटर बंद करो", CommandId.CloseCalculator)]
    [InlineData("Close Paint", CommandId.ClosePaint)]
    [InlineData("पेंट बंद करो", CommandId.ClosePaint)]
    [InlineData("Close Visual Studio Code", CommandId.CloseVsCode)]
    [InlineData("वीएस कोड बंद करो", CommandId.CloseVsCode)]
    [InlineData("Close Visual Studio", CommandId.CloseVisualStudio)]
    [InlineData("विजुअल स्टूडियो बंद करो", CommandId.CloseVisualStudio)]
    public void Parse_AllowedCommands_ReturnsExpectedCommandId(string phrase, CommandId expected)
    {
        var result = _parser.Parse(phrase);

        Assert.Equal(expected, result.CommandId);
        Assert.False(result.IsBlockedPattern);
        Assert.Empty(result.Arguments);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("tell me a joke")]
    [InlineData("what is the weather in Tokyo")]
    [InlineData("play some music")]
    public void Parse_UnknownPhrases_ReturnsUnknown(string phrase)
    {
        var result = _parser.Parse(phrase);
        Assert.Equal(CommandId.Unknown, result.CommandId);
    }

    [Fact]
    public async Task Execute_GetTimeAndDate_UseInjectedClock()
    {
        var options = TestOptionsFactory.CreateDefault();
        var clock = new FixedClock { Now = new DateTimeOffset(2026, 12, 19, 20, 30, 0, TimeSpan.FromHours(5.5)) };
        var audit = new RecordingAuditLogger();
        var launcher = new FakeLauncher();
        var executor = new CommandExecutor(
            new PermissionEngine(options, new ExecutablePathValidator()),
            launcher,
            audit,
            clock);

        var timeRes = await executor.ExecuteAsync(_parser.Parse("What time is it?"));
        var dateRes = await executor.ExecuteAsync(_parser.Parse("What's today's date?"));

        Assert.True(timeRes.Succeeded);
        Assert.Contains("8:30", timeRes.SpokenMessage);
        Assert.True(dateRes.Succeeded);
        Assert.Contains("December 19, 2026", dateRes.SpokenMessage);
        Assert.Empty(launcher.LaunchedKeys);
        Assert.Equal(2, audit.Events.Count);
    }

    [Fact]
    public async Task Execute_StopListeningAndGoodbye_SetShouldStopListening()
    {
        var options = TestOptionsFactory.CreateDefault();
        var executor = new CommandExecutor(
            new PermissionEngine(options, new ExecutablePathValidator()),
            new FakeLauncher(),
            new RecordingAuditLogger(),
            new FixedClock());

        var stopRes = await executor.ExecuteAsync(_parser.Parse("Stop listening"));
        var byeRes = await executor.ExecuteAsync(_parser.Parse("Goodbye Jarvis"));

        Assert.True(stopRes.Succeeded);
        Assert.True(stopRes.ShouldStopListening);
        Assert.True(byeRes.Succeeded);
        Assert.True(byeRes.ShouldStopListening);
    }

    [Fact]
    public async Task Execute_ApprovedAppLaunch_InvokesLauncherOnlyWithApprovedKey()
    {
        var options = TestOptionsFactory.CreateDefault();
        var launcher = new FakeLauncher();
        var executor = new CommandExecutor(
            new PermissionEngine(options, new ExecutablePathValidator()),
            launcher,
            new RecordingAuditLogger(),
            new FixedClock());

        var res = await executor.ExecuteAsync(_parser.Parse("Open Notepad"));

        Assert.True(res.Succeeded);
        Assert.Equal(["OpenNotepad"], launcher.LaunchedKeys);
        Assert.Equal("Opening Notepad.", res.SpokenMessage);
    }

    [Fact]
    public async Task Execute_ApprovedAppClose_InvokesCloseOnlyWithApprovedKey()
    {
        var options = TestOptionsFactory.CreateDefault();
        var launcher = new FakeLauncher();
        var executor = new CommandExecutor(
            new PermissionEngine(options, new ExecutablePathValidator()),
            launcher,
            new RecordingAuditLogger(),
            new FixedClock());

        var res = await executor.ExecuteAsync(_parser.Parse("नोटपैड बंद करो"));

        Assert.True(res.Succeeded);
        Assert.Equal(["OpenNotepad"], launcher.ClosedKeys);
        Assert.Empty(launcher.LaunchedKeys);
    }
}
