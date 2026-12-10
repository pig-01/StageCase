using Avalonia;

namespace StageCase.Gui;

internal static class Program
{
    public static string[] Args { get; private set; } = Array.Empty<string>();

    [STAThread]
    public static int Main(string[] args)
    {
        // CLI 子命令（space/case/script/skill/agent/--help）不開 GUI，直接操作本機 SQLite。
        if (StageCaseCli.IsCliCommand(args))
            return StageCaseCli.Run(args);
        Args = args;
        var dataDir = args.FirstOrDefault(a => a.StartsWith("--data-dir="));
        if (dataDir is not null)
            Environment.SetEnvironmentVariable("PTM_DATA_DIR", dataDir["--data-dir=".Length..]);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
