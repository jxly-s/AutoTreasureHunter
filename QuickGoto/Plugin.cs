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
    public IPluginLog Log { get; }

    public Configuration Configuration { get; }
    public ZoneResolver ZoneResolver { get; }
    public VnavmeshIpc Vnavmesh { get; }
    public LifestreamIpc Lifestream { get; }
    public InteractionService Interaction { get; }
    public NavigationEngine Engine { get; }

    public WindowSystem WindowSystem { get; }
    public MainWindow MainWindow { get; }
    public QuickBarWindow QuickBarWindow { get; }

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        IFramework framework,
        IClientState clientState,
        IObjectTable objectTable,
        ICondition condition,
        ITargetManager targetManager,
        IDataManager dataManager,
        ICommandManager commandManager,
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
        Log = log;

        ECommonsMain.Init(pluginInterface, this, Module.DalamudReflector);

        Configuration = Configuration.Load(pluginInterface);
        ZoneResolver = new ZoneResolver(dataManager, log);
        Vnavmesh = new VnavmeshIpc(pluginInterface, log);
        Lifestream = new LifestreamIpc(pluginInterface, commandManager, log);
        Interaction = new InteractionService(clientState, objectTable, targetManager, condition, log);
        Engine = new NavigationEngine(Configuration, clientState, log, ZoneResolver, Vnavmesh, Lifestream, Interaction);

        WindowSystem = new WindowSystem(PluginName);
        MainWindow = new MainWindow(Configuration, ZoneResolver, Vnavmesh, Lifestream, Interaction, Engine);
        QuickBarWindow = new QuickBarWindow(Configuration, Engine, Interaction, OpenMainUi);
        WindowSystem.AddWindow(MainWindow);
        WindowSystem.AddWindow(QuickBarWindow);

        CommandManager.AddHandler(CommandPrimary, new CommandInfo(OnMainCommand)
        {
            HelpMessage = "打开 QuickGoto 快捷传送导航主界面（/qg 同效；/qgbar 切换悬浮快捷栏）",
        });
        CommandManager.AddHandler(CommandShort, new CommandInfo(OnMainCommand)
        {
            HelpMessage = "打开 QuickGoto 主界面（/qg stop 可停止当前导航）",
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
        Framework.Update -= OnFrameworkUpdate;
        PluginInterface.UiBuilder.Draw -= DrawUi;
        PluginInterface.UiBuilder.OpenMainUi -= OpenMainUi;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenMainUi;

        CommandManager.RemoveHandler(CommandPrimary);
        CommandManager.RemoveHandler(CommandShort);
        CommandManager.RemoveHandler(CommandBar);

        Engine.Stop("插件卸载");
        WindowSystem.RemoveAllWindows();
        ECommonsMain.Dispose();
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        Engine.Update();
    }

    private void DrawUi()
    {
        WindowSystem.Draw();
    }

    private void OpenMainUi()
    {
        MainWindow.IsOpen = true;
    }

    private void OnMainCommand(string command, string args)
    {
        var trimmed = args.Trim();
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

        MainWindow.Toggle();
    }

    private void OnBarCommand(string command, string args)
    {
        ToggleQuickBar();
    }

    private void ToggleQuickBar()
    {
        Configuration.ShowQuickBar = !Configuration.ShowQuickBar;
        Configuration.Save();
    }
}
