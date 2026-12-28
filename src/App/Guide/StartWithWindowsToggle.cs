using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using AgentsMonitor.Platform;
using PadinaDesign;

namespace AgentsMonitor.App;

/// <summary>The same startup switch in Welcome and Settings. Windows may change it while the app is in the background.</summary>
internal sealed class StartWithWindowsToggle : ContentControl
{
    private readonly StartWithWindows startup;
    private SignInStart state;
    private PDToggle row;

    public StartWithWindowsToggle(Shell shell)
    {
        startup = shell.StartWithWindows;
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        row = Make(state);
        Content = row;
        BasicSettings.OnActivation(this, Read);
    }

    private PDToggle Make(SignInStart value) => new("Start with Windows", value == SignInStart.On, Change,
        value == SignInStart.SwitchedOffInTaskManager ? "Switched off in Task Manager. Turn it on there." : "");

    private void Read()
    {
        try
        {
            var next = startup.State;
            if ((next == SignInStart.SwitchedOffInTaskManager) != (state == SignInStart.SwitchedOffInTaskManager))
                Content = row = Make(next);
            state = next;
            row.On = state == SignInStart.On;
            row.Problem = "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            row.On = state == SignInStart.On;
            row.Problem = "Couldn't read the startup setting.";
        }
    }

    private void Change(bool on)
    {
        try
        {
            if (on) startup.TurnOn();
            else startup.TurnOff();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            row.On = state == SignInStart.On;
            row.Problem = "Couldn't change the startup setting.";
            return;
        }
        Read();
    }
}
