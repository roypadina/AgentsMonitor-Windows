using System.IO;
using AgentsMonitor.App;
using PadinaKit;

namespace AgentsMonitor.Tests;

public sealed class SetupTests
{
    [Fact]
    public void SetupUsesTheAppIdentity()
    {
        var script = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "setup.iss"));
        var slug = KitParts.Slug;
        var appId = KitApps.UninstallKeys[slug][..^"_is1".Length];
        var appFolder = typeof(KitParts).Assembly.GetName().Name;
        Assert.Contains($"#define AppId \"{appId}\"", script);
        Assert.Contains($"#define AppSlug \"{slug}\"", script);
        Assert.Contains($"#define AppFolder \"{appFolder}\"", script);
        Assert.Contains($"#define AppExe \"{appFolder}.exe\"", script);
        Assert.Contains($"#define DataDir \"{{localappdata}}\\{Path.GetFileName(AppHome.Real().Data)}\"", script);
        Assert.Contains("#define SettingsFiles \"state.json\"", script);
    }
}
