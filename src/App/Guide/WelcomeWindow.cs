namespace AgentsMonitor.App;

/// <summary>`WelcomeWindow.swift`: opens by itself on the first start, and from Settings, About.</summary>
internal static class WelcomeWindow
{
    public static bool IsShowing => false;
    public static void Show(Shell shell) { }
}
