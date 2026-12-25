using JmxVsro.SroUi.Wpf;
using QuestScriptStudio.Shell;

namespace QuestScriptStudio;

internal static class Program
{
    // QuestScriptStudio.exe [Quest.sct | file.lua | folder]
    [STAThread]
    public static int Main(string[] args) =>
        SroWpf.Run(() => new MainWindow(StudioSettings.Load(), args.FirstOrDefault()));
}
