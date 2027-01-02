using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ECommons;
using QuickGoto.Data;
using QuickGoto.Engine;
using QuickGoto.IPC;
using QuickGoto.Services;
using QuickGoto.UI;

namespace QuickGoto;

public sealed class Plugin : IDalamudPlugin
{
    public const string PluginName = "QuickGoto";
    public const string CommandPrimary = "/quickgoto";
    public const string CommandShort = "/qg";
    public const string CommandBar = "/qgbar";

    public IDalamudPluginInterface PluginInterface { get; }
    public IFramework Framework { get; }
    public IClientState ClientState { get; }
    public IObjectTable ObjectTable { get; }
    public ICondition Condition { get; }
    public ITargetManager TargetManager { get; }
    public IDataManager DataManager { get; }
    public ICommandManager CommandManager { get; }
    public IKeyState KeyState { get; }
    public IPluginLog Log { get; }

    public Configuration Configuration { get; }
    public ZoneResolver ZoneResolver { get; }
    public WorldCatalogService Catalog { get; }
    public VnavmeshIpc Vnavmesh { get; }
    public NavexIpc Navex { get; }
    public NavigationRouter NavRouter { get; }
    public LifestreamIpc Lifestream { get; }
    public InteractionService Interaction { get; }
    public NavigationEngine Engine { get; }

    public WindowSystem WindowSystem { get; }
    public MainWindow MainWindow { get; }
    public QuickBarWindow QuickBarWindow { get; }

    private DateTime _lastLotteryScanUtc = DateTime.MinValue;
    private string _autoSyncedPlayerKey = string.Empty;
    private DateTime _playerReadySinceUtc = DateTime.MinValue;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        IFramework framework,
        IClientState clientState,
        IObjectTable objectTable,
        ICondition condition,
        ITargetManager targetManager,
        IDataManager dataManager,
        ICommandManager commandManager,
        IKeyState keyState,
        IPluginLog log)
    {
        PluginInterface = pluginInterface;
        Framework = framework;
        ClientState = clientState;
        ObjectTable = objectTable;
        Condition = condition;
        TargetManager = targetManager;
        DataManager = dataManager;
        CommandManager = commandManager;
        KeyState = keyState;
        Log = log;

        ECommonsMain.Init(pluginInterface, this, Module.DalamudReflector);

        Configuration = Configuration.Load(pluginInterface);
        ZoneResolver = new ZoneResolver(dataManager, log);
        Catalog = new WorldCatalogService(dataManager, ZoneResolver, log);
        Configuration.MigrateCoordinatesIfNeeded(ZoneResolver);
        Vnavmesh = new VnavmeshIpc(pluginInterface, log);
        Navex = new NavexIpc(pluginInterface, log);
        NavRouter = new NavigationRouter(Configuration, Vnavmesh, Navex);
        Lifestream = new LifestreamIpc(pluginInterface, commandManager, log);
        Interaction = new InteractionService(clientState, objectTable, targetManager, condition, keyState, log);
        Engine = new NavigationEngine(Configuration, clientState, log, ZoneResolver, NavRouter, Lifestream, Interaction);

        WindowSystem = new WindowSystem(PluginName);
        MainWindow = new MainWindow(Configuration, ZoneResolver, Catalog, NavRouter, Lifestream, Interaction, Engine);
        QuickBarWindow = new QuickBarWindow(
            Configuration,
            ZoneResolver,
            Engine,
            Interaction,
            OpenMainUi,
            entry =>
            {
                MainWindow.IsOpen = true;
                MainWindow.OpenEditForEntry(entry);
            },
            () =>
            {
                MainWindow.IsOpen = true;
                MainWindow.OpenLotterySetupModal();
            });
        WindowSystem.AddWindow(MainWindow);
        WindowSystem.AddWindow(QuickBarWindow);

        CommandManager.AddHandler(CommandPrimary, new CommandInfo(OnMainCommand)
        {
            HelpMessage = "打开 QuickGoto 主界面（/qg <地点名> 直达；/qg stop 停止；/qgbar 悬浮栏）",
        });
        CommandManager.AddHandler(CommandShort, new CommandInfo(OnMainCommand)
        {
            HelpMessage = "打开 QuickGoto 主界面（/qg <地点名> 直达；/qg stop 停止；/qgbar 悬浮栏）",
        });
        CommandManager.AddHandler(CommandBar, new CommandInfo(OnBarCommand)
        {
            HelpMessage = "显示或隐藏 QuickGoto 悬浮快捷小栏",
        });

        Framework.Update += OnFrameworkUpdate;
        PluginInterface.UiBuilder.Draw += DrawUi;
        PluginInterface.UiBuilder.OpenMainUi += OpenMainUi;
        PluginInterface.UiBuilder.OpenConfigUi += OpenMainUi;

        Log.Info($"{PluginName} initialized successfully.");
    }

    public void Dispose()
    {
        try
        {
            Framework.Update -= OnFrameworkUpdate;
            PluginInterface.UiBuilder.Draw -= DrawUi;
            PluginInterface.UiBuilder.OpenMainUi -= OpenMainUi;
            PluginInterface.UiBuilder.OpenConfigUi -= OpenMainUi;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to unhook UI/Framework events during Dispose.");
        }

        try
        {
            CommandManager.RemoveHandler(CommandPrimary);
            CommandManager.RemoveHandler(CommandShort);
            CommandManager.RemoveHandler(CommandBar);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to remove command handlers during Dispose.");
        }

        try
        {
            Engine.Stop("插件卸载");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to stop NavigationEngine during Dispose.");
        }

        try
        {
            WindowSystem.RemoveAllWindows();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to clear WindowSystem during Dispose.");
        }

        try
        {
            ECommonsMain.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to dispose ECommonsMain.");
        }
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        try
        {
            Engine.Update();

            var now = DateTime.UtcNow;
            if ((now - _lastLotteryScanUtc).TotalSeconds >= 0.6)
            {
                _lastLotteryScanUtc = now;
                if (Interaction.IsPlayerAvailable() &&
                    Interaction.TryRefreshLotteryPlotFromUi(Configuration, ZoneResolver, Lifestream, out var lotteryMsg) &&
                    !string.IsNullOrEmpty(lotteryMsg))
                {
                    MainWindow.ShowExternalFeedback(lotteryMsg);
                    QuickBarWindow.ShowExternalFeedback(lotteryMsg);
                }
            }

            TryAutoSyncLotteryOnLogin(now);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Unhandled exception in QuickGoto OnFrameworkUpdate.");
        }
    }

    private void TryAutoSyncLotteryOnLogin(DateTime now)
    {
        if (!Configuration.AutoSyncLotteryOnLogin ||
            !Interaction.IsPlayerAvailable() ||
            Interaction.IsBetweenAreas() ||
            Interaction.IsOccupied() ||
            Interaction.IsInCombat() ||
            Interaction.IsBoundByDuty() ||
            Engine.IsBusy ||
            Engine.IsLotteryProbeActive ||
            Interaction.IsContentsInfoVisible())
        {
            _playerReadySinceUtc = DateTime.MinValue;
            return;
        }

        var playerKey = Interaction.GetLocalPlayerKey();
        if (string.IsNullOrEmpty(playerKey) || string.Equals(playerKey, _autoSyncedPlayerKey, StringComparison.Ordinal))
        {
            return;
        }

        if (_playerReadySinceUtc == DateTime.MinValue)
        {
            _playerReadySinceUtc = now;
            return;
        }

        if ((now - _playerReadySinceUtc).TotalSeconds < 2.0)
        {
            return;
        }

        _autoSyncedPlayerKey = playerKey;
        _ = Engine.StartAutoLotteryProbe(autoNavigateOnFound: false, (msg, isErr) =>
        {
            if (!isErr)
            {
                MainWindow.ShowExternalFeedback(msg);
                QuickBarWindow.ShowExternalFeedback(msg);
            }
        });
    }

    private void DrawUi()
    {
        try
        {
            WindowSystem.Draw();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Unhandled exception while drawing QuickGoto WindowSystem.");
        }
    }

    private void OpenMainUi()
    {
        MainWindow.IsOpen = true;
    }

    private void OnMainCommand(string command, string args)
    {
        try
        {
            var trimmed = args?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(trimmed))
            {
                MainWindow.Toggle();
                return;
            }

            if (trimmed.Equals("stop", StringComparison.OrdinalIgnoreCase))
            {
                Engine.Stop("已通过命令停止导航");
                return;
            }

            if (trimmed.Equals("bar", StringComparison.OrdinalIgnoreCase))
            {
                ToggleQuickBar();
                return;
            }

            var query = trimmed.StartsWith("goto ", StringComparison.OrdinalIgnoreCase)
                ? trimmed[5..].Trim()
                : trimmed;

            if (string.IsNullOrEmpty(query))
            {
                MainWindow.Toggle();
                return;
            }

            var match = FindWaypointByQuery(query);
            if (match != null)
            {
                Engine.StartNavigation(match);
                return;
            }

            Log.Warning($"[QuickGoto] 未找到匹配地点：{query}");
            MainWindow.IsOpen = true;
            MainWindow.ShowExternalFeedback($"未找到匹配地点：{query}", isError: true);
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Error executing command '{command} {args}'.");
        }
    }

    private WaypointEntry? FindWaypointByQuery(string query)
    {
        var entries = Configuration.Entries;
        return entries.FirstOrDefault(e => string.Equals(e.Name, query, StringComparison.OrdinalIgnoreCase))
               ?? entries.FirstOrDefault(e => e.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
               ?? entries.FirstOrDefault(e => e.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private void OnBarCommand(string command, string args)
    {
        try
        {
            ToggleQuickBar();
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Error executing command '{command} {args}'.");
        }
    }

    private void ToggleQuickBar()
    {
        Configuration.ShowQuickBar = !Configuration.ShowQuickBar;
        Configuration.Save();
    }
}
