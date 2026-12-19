using AutoTreasureHunter.Data;
using Dalamud.Configuration;
using Dalamud.Plugin;

namespace AutoTreasureHunter;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public MapTier SelectedMapTier { get; set; } = MapTier.G14;

    public bool AutoSwitchGearset { get; set; } = false;

    public int TargetGearsetId { get; set; } = 0;

    public bool EnableSaddlebagRestock { get; set; } = true;

    public bool EnableMailRestock { get; set; } = true;

    public TreasureRestockDestination MailRestockDestination { get; set; } = TreasureRestockDestination.LimsaLominsa;

    public uint MailAetheryteId { get; set; } = TreasureMapData.LimsaLominsaAetheryteId;

    public CombatPluginType CombatPlugin { get; set; } = CombatPluginType.RSR;

    public bool EnableBossModAi { get; set; } = true;

    public DoorPreference DoorPreference { get; set; } = DoorPreference.Left;

    public int MinFreeBagSlots { get; set; } = 10;

    public int MinDurabilityPercent { get; set; } = 20;

    public bool EnableSelfRepair { get; set; } = true;

    public FallbackDestination FallbackDestination { get; set; } = FallbackDestination.Aetheryte;

    public uint FallbackAetheryteId { get; set; } = TreasureMapData.LimsaLominsaAetheryteId;

    public bool EnableSystemBeep { get; set; } = true;

    public bool EnableTelegramPush { get; set; } = false;

    public string TelegramBotToken { get; set; } = string.Empty;

    public string TelegramChatId { get; set; } = string.Empty;

    public bool EnableDiscordPush { get; set; } = false;

    public string DiscordWebhookUrl { get; set; } = string.Empty;

    public static Configuration Load(IDalamudPluginInterface pluginInterface)
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        var config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        if (!Enum.IsDefined(config.SelectedMapTier))
        {
            config.SelectedMapTier = MapTier.G14;
        }

        if (!Enum.IsDefined(config.MailRestockDestination))
        {
            config.MailRestockDestination = config.MailAetheryteId switch
            {
                TreasureMapData.GridaniaAetheryteId => TreasureRestockDestination.Gridania,
                TreasureMapData.UldahAetheryteId => TreasureRestockDestination.Uldah,
                _ => TreasureRestockDestination.LimsaLominsa,
            };
        }

        return config;
    }

    public void Save(IDalamudPluginInterface pluginInterface)
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        pluginInterface.SavePluginConfig(this);
    }
}
