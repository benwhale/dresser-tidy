using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using DresserTidy.Tidy;
using DresserTidy.Windows;

namespace DresserTidy;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private const string CommandName = "/dressertidy";

    public Configuration Configuration { get; }

    /// <summary>The live settings, for code that isn't handed the plugin.</summary>
    internal static Configuration Config { get; private set; } = null!;
    public RestoreQueue Restorer { get; }
    public OutfitQueue Outfitter { get; }

    /// <summary>Either queue is working (only one runs at a time).</summary>
    public bool Busy => Restorer.IsRunning || Outfitter.IsRunning;

    public readonly WindowSystem WindowSystem = new("DresserTidy");
    public MainWindow MainWindow { get; }

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        if (Configuration.Version < 2)
        {
            // 0.1.0 restored too quickly; move old configs to the new, slower default.
            Configuration.RestoreDelayMs = System.Math.Max(Configuration.RestoreDelayMs, 800);
            Configuration.Version = 2;
            Configuration.Save();
        }
        Config = Configuration;
        Restorer = new RestoreQueue();
        Outfitter = new OutfitQueue();
        MainWindow = new MainWindow(this);
        WindowSystem.AddWindow(MainWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo((_, _) => MainWindow.Toggle())
        {
            HelpMessage = "Open Dresser Tidy (use it at the glamour dresser).",
        });

        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi += MainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi += MainWindow.Toggle;
        Framework.Update += Restorer.OnUpdate;
        Framework.Update += Outfitter.OnUpdate;
        // Read the crafting/shop tables in the background so the first scan doesn't hitch.
        System.Threading.Tasks.Task.Run(() =>
        {
            try { ItemSources.Describe(0); }
            catch (System.Exception e) { Log.Warning(e, "Couldn't pre-load item sources"); }
        });
        Log.Information($"Dresser Tidy v{typeof(Plugin).Assembly.GetName().Version} loaded from {PluginInterface.AssemblyLocation.FullName}");
    }

    public void Dispose()
    {
        Framework.Update -= Restorer.OnUpdate;
        Framework.Update -= Outfitter.OnUpdate;
        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= MainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi -= MainWindow.Toggle;
        WindowSystem.RemoveAllWindows();
        CommandManager.RemoveHandler(CommandName);
        Restorer.Abort("plugin unloaded");
        Outfitter.Abort("plugin unloaded");
    }
}
