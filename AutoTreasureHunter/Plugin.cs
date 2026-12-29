using AutoTreasureHunter.Data;
using AutoTreasureHunter.Engine;
using AutoTreasureHunter.IPC;
using AutoTreasureHunter.Services;
using AutoTreasureHunter.UI;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ECommons;
using ECommons.DalamudServices;

namespace AutoTreasureHunter;

public sealed class Plugin : IDalamudPlugin
{
    public const string PluginName = "AutoTreasureHunter";
    public const string CommandName = "/ath";

    public IDalamudPluginInterface PluginInterface { get; }
    public IFramework Framework { get; }
    public IClientState ClientState { get; }
    public IPlayerState PlayerState { get; }
    public IObjectTable ObjectTable { get; }
    public ICondition Condition { get; }
    public ITargetManager TargetManager { get; }
    public IDataManager DataManager { get; }
    public ICommandManager CommandManager { get; }
    public IGameGui GameGui { get; }
    public IChatGui ChatGui { get; }
    public IPluginLog Log { get; }

    public Configuration Configuration { get; }
    public TreasureMapResolver MapResolver { get; }
    public VnavmeshIpc Vnavmesh { get; }
    public NavexIpc Navex { get; }
    public NavigationRouter Navigation { get; }
    public LifestreamIpc Lifestream { get; }
    public CombatOrchestrator Combat { get; }
    public PluginDependencyChecker DependencyChecker { get; }
    public InventoryService Inventory { get; }
    public GearsetService Gearset { get; }
    public GameInteractionService Interaction { get; }
    public NotificationService Notification { get; }
    public CrossWorldMarketService CrossWorldMarket { get; }
    public StatsService Stats { get; }
    public WatchdogService Watchdog { get; }
    public HuntStateMachine StateMachine { get; }

    public WindowSystem WindowSystem { get; }
    public MainWindow MainWindow { get; }

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        IFramework framework,
        IClientState clientState,
        IPlayerState playerState,
        IObjectTable objectTable,
        ICondition condition,
        ITargetManager targetManager,
        IDataManager dataManager,
        ICommandManager commandManager,
        IGameGui gameGui,
        IChatGui chatGui,
        IPluginLog log)
    {
        PluginInterface = pluginInterface;
        Framework = framework;
        ClientState = clientState;
        PlayerState = playerState;
        ObjectTable = objectTable;
        Condition = condition;
        TargetManager = targetManager;
        DataManager = dataManager;
        CommandManager = commandManager;
        GameGui = gameGui;
        ChatGui = chatGui;
        Log = log;

        ECommonsMain.Init(pluginInterface, this, Module.DalamudReflector);
        TreasureMapData.InitializeFromLumina(dataManager);

        Configuration = Configuration.Load(pluginInterface);

        MapResolver = new TreasureMapResolver(dataManager, log);
        Vnavmesh = new VnavmeshIpc(pluginInterface, log);
        Navex = new NavexIpc(pluginInterface, log);
        Navigation = new NavigationRouter(Configuration, Vnavmesh, Navex);
        Lifestream = new LifestreamIpc(pluginInterface, commandManager, log);
        Combat = new CombatOrchestrator(Configuration, pluginInterface, commandManager, log);
        DependencyChecker = new PluginDependencyChecker(pluginInterface, log);

        Inventory = new InventoryService(condition, log);
        Gearset = new GearsetService(condition, log);
        Interaction = new GameInteractionService(objectTable, targetManager, condition, log);
        Notification = new NotificationService(Configuration, log);
        CrossWorldMarket = new CrossWorldMarketService(Configuration, objectTable, dataManager, log);
        Stats = new StatsService(log);
        Watchdog = new WatchdogService(log);

        StateMachine = new HuntStateMachine(
            Configuration,
            clientState,
            objectTable,
            condition,
            dataManager,
            targetManager,
            log,
            MapResolver,
            Navigation,
            Lifestream,
            Combat,
            DependencyChecker,
            Inventory,
            Gearset,
            Interaction,
            Notification,
            Stats,
            Watchdog,
            Svc.DutyState,
            CrossWorldMarket);

        WindowSystem = new WindowSystem(PluginName);
        MainWindow = new MainWindow(
            pluginInterface,
            Configuration,
            dataManager,
            StateMachine,
            DependencyChecker,
            Gearset,
            Notification,
            Stats,
            CrossWorldMarket,
            Navigation);
        WindowSystem.AddWindow(MainWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "打开 AutoTreasureHunter 主界面（/ath config 打开配置；/ath start|pause|resume|stop 控制流程）",
        });

        Framework.Update += OnFrameworkUpdate;
        PluginInterface.UiBuilder.Draw += DrawUi;
        PluginInterface.UiBuilder.OpenConfigUi += OpenConfigUi;
        PluginInterface.UiBuilder.OpenMainUi += OpenMainUi;

        Log.Info($"{PluginName} initialized successfully.");
    }

    public void Dispose()
    {
        try
        {
            Framework.Update -= OnFrameworkUpdate;
            PluginInterface.UiBuilder.Draw -= DrawUi;
            PluginInterface.UiBuilder.OpenConfigUi -= OpenConfigUi;
            PluginInterface.UiBuilder.OpenMainUi -= OpenMainUi;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to unhook UI/Framework events during Dispose.");
        }

        try
        {
            CommandManager.RemoveHandler(CommandName);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to remove command handler during Dispose.");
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
            StateMachine.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to dispose HuntStateMachine.");
        }

        try
        {
            CrossWorldMarket.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to dispose CrossWorldMarketService.");
        }

        try
        {
            Combat.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to dispose CombatOrchestrator.");
        }

        try
        {
            Notification.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to dispose NotificationService.");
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
            StateMachine.Tick();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Unhandled exception in OnFrameworkUpdate.");
        }
    }

    private void DrawUi()
    {
        try
        {
            WindowSystem.Draw();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Unhandled exception while drawing WindowSystem.");
        }
    }

    private void OpenConfigUi()
    {
        MainWindow.IsOpen = true;
        MainWindow.SelectConfigTab();
    }

    private void OpenMainUi()
    {
        MainWindow.IsOpen = true;
    }

    private void OnCommand(string command, string args)
    {
        try
        {
            var subCommand = args?.Trim().ToLowerInvariant() ?? string.Empty;
            switch (subCommand)
            {
                case "config":
                case "cfg":
                case "settings":
                    OpenConfigUi();
                    break;
                case "start":
                    MainWindow.IsOpen = true;
                    StateMachine.Start();
                    ChatGui.Print($"[{PluginName}] 已尝试启动自动挖宝流程。");
                    break;
                case "pause":
                    StateMachine.Pause("通过 /ath pause 指令暂停");
                    ChatGui.Print($"[{PluginName}] 已暂停自动挖宝流程。");
                    break;
                case "resume":
                    StateMachine.Resume();
                    ChatGui.Print($"[{PluginName}] 已继续自动挖宝流程。");
                    break;
                case "stop":
                    StateMachine.Stop("通过 /ath stop 指令停止");
                    ChatGui.Print($"[{PluginName}] 已停止自动挖宝流程。");
                    break;
                default:
                    MainWindow.Toggle();
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Error executing command '{command} {args}'.");
        }
    }
}

