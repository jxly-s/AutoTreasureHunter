using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ECommons;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace AutoTreasureHunter;

public sealed class Plugin : IDalamudPlugin
{
    public const string PluginName = "AutoTreasureHunter";

    public IDalamudPluginInterface PluginInterface { get; }
    public IPluginLog Log { get; }

    public Plugin(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        PluginInterface = pluginInterface;
        Log = log;
        ECommonsMain.Init(pluginInterface, this, Module.DalamudReflector);
        Log.Info($"{PluginName} initialized (scaffold).");
    }

    public void Dispose()
    {
        ECommonsMain.Dispose();
    }
}
