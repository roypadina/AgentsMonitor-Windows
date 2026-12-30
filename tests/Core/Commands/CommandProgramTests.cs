using System.Text;

namespace AgentsMonitor.Tests;

public sealed class CommandProgramTests
{
    private readonly CommandProgram program = new(new CommandEngine("1.2.3"));

    [Fact]
    public async Task HelpVersionUsageAndClosedAnswersDoNotReadInputOrCreateData()
    {
        using var dirs = new TestDirs();
        var folder = dirs.New();
        var home = AppHome.Test(folder);
        var help = await Run(program, [], folder, Stream.Null);
        Assert.Equal(help, await Run(program, ["--help"], folder, Stream.Null));
        Assert.StartsWith("Usage: agents-monitor", help.Out);
        Assert.Equal(new CommandAnswer("agents-monitor 1.2.3\n"), await Run(program, ["--version"], folder, Stream.Null));
        Assert.Equal(2, (await Run(program, ["mistyped"], folder, Stream.Null)).Exit);
        Assert.Equal(2, (await Run(program, ["status", "--json", "--json"], folder, Stream.Null)).Exit);
        Assert.Equal(2, (await Run(program, ["status", "--", "unexpected"], folder, Stream.Null)).Exit);
        Assert.Equal(2, (await Run(program, ["settings", "export", "--force", "example.json"], folder, Stream.Null)).Exit);
        var closed = await Run(program, ["status", "--json"], folder, Stream.Null);
        Assert.Equal(3, closed.Exit);
        Assert.Contains("Open Agents Monitor once and try again.", closed.Err);
        Assert.Equal(3, (await Run(program, ["refresh"], folder, Stream.Null)).Exit);
        Assert.False(Directory.Exists(home.Data));
        Assert.Equal(2, (await Run(program, ["--help"], "", Stream.Null)).Exit);
    }

    [Fact]
    public async Task ImportAndExportFilesStayOnTheCommandSide()
    {
        using var dirs = new TestDirs();
        var folder = dirs.New();
        var home = AppHome.Test(folder);
        string export = Path.Combine(folder, "example export.json");
        const string content = "{\"example\": \"fïxture\"}\n";
        var imported = new TaskCompletionSource<CommandCall>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var held = InstanceLock.TryTake(home);
        await using var server = new CommandServer(home, call =>
        {
            if (call.Args[1] == "import") imported.SetResult(call);
            return Task.FromResult(new CommandAnswer(call.Args[1] == "export" ? content : ""));
        });

        Assert.Equal(new CommandAnswer(), await Run(program, ["settings", "export", Path.GetFileName(export)], folder, Stream.Null));
        Assert.Equal(Encoding.UTF8.GetBytes(content), await File.ReadAllBytesAsync(export));
        const string exportError = "Couldn't create the output file. Choose a new file outside the app's folders.";
        foreach (var target in new[] { export, home.File("target.json"), Path.Combine(folder, "missing", "target.json") })
        {
            var args = new[] { "settings", "export", target, "--json" };
            Assert.Equal(CommandAnswer.Error(new(args, null, folder), 1, "failed", exportError),
                await Run(program, args, folder, Stream.Null));
        }
        const string importError = "Couldn't read the input as UTF-8 (2 MB at most).";
        var large = Path.Combine(folder, "large.json");
        var invalid = Path.Combine(folder, "invalid.json");
        await File.WriteAllBytesAsync(large, new byte[CommandProgram.MaxInputBytes + 1]);
        await File.WriteAllBytesAsync(invalid, [0xff]);
        var paths = new List<string> { Path.Combine(folder, "absent.json"), large, invalid, home.UserHome };
        Directory.CreateDirectory(home.UserHome);
        if (!OperatingSystem.IsWindows())
        {
            var link = Path.Combine(folder, "link.json");
            File.CreateSymbolicLink(link, export);
            paths.Add(link);
        }
        foreach (var path in paths)
        {
            var args = new[] { "settings", "import", path, "--yes", "--json" };
            Assert.Equal(CommandAnswer.Error(new(args, null, folder), 2, "usage", importError),
                await Run(program, args, folder, Stream.Null));
        }
        using var tooMuch = new MemoryStream(new byte[CommandProgram.MaxInputBytes + 1]);
        string[] stdin = ["settings", "import", "-", "--yes", "--json"];
        Assert.Equal(CommandAnswer.Error(new(stdin, null, folder), 2, "usage", importError),
            await Run(program, stdin, folder, tooMuch));
        Assert.Equal(new CommandAnswer(), await Run(program, ["settings", "import", "--yes", Path.GetFileName(export)], folder, Stream.Null));
        var request = await imported.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(content, request.Input);
        Assert.Equal(["settings", "import", "--yes", "-"], request.Args);
        Assert.Equal(folder, request.Folder);
    }

    [Fact]
    public async Task ClientWithHeldLockAndNoChannelIsBusy()
    {
        using var dirs = new TestDirs();
        var folder = dirs.New();
        var home = AppHome.Test(folder);
        using var held = InstanceLock.TryTake(home);
        await File.WriteAllTextAsync(home.File(CommandPlace.StateFileName), "fixture");
        var answer = await CommandClient.Send(home, new(["status", "--json"], null, folder), TimeSpan.FromMilliseconds(100));
        Assert.Equal(CommandAnswer.Busy(new(["status", "--json"], null, folder)), answer);
    }

    private static async Task<CommandAnswer> Run(CommandProgram commandProgram, string[] args, string folder, Stream input)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        int exit = await commandProgram.Run(args, input, output, errors, folder, folder, debugBuild: true);
        return new(output.ToString(), errors.ToString(), exit);
    }
}
