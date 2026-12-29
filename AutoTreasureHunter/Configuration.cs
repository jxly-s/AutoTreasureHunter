using AutoTreasureHunter.Data;
using Dalamud.Configuration;
using Dalamud.Plugin;

namespace AutoTreasureHunter;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 5;

    public MapTier SelectedMapTier { get; set; } = MapTier.G14;

    public bool AutoSwitchGearset { get; set; } = false;

    public int TargetGearsetId { get; set; } = 0;

    public bool EnableSaddlebagRestock { get; set; } = true;

    public EmptyMapRestockMode EmptyMapRestockMode { get; set; } = EmptyMapRestockMode.MailThenMarket;

    public bool EnableMailRestock { get; set; } = true;

    public TreasureRestockDestination MailRestockDestination { get; set; } = TreasureRestockDestination.LimsaLominsa;

    public uint MailAetheryteId { get; set; } = TreasureMapData.LimsaLominsaAetheryteId;

    public bool EnableMarketBoardRestock { get; set; } = true;

    public TreasureRestockDestination MarketRestockDestination { get; set; } = TreasureRestockDestination.LimsaLominsa;

    public int MaxMarketUnitPrice { get; set; } = 100000;

    public bool EnableCrossWorldMarket { get; set; } = true;

    public bool EnableUniversalisPreCheck { get; set; } = true;

    public CrossWorldFullLoadHistoryPolicy CrossWorldFullLoadPolicy { get; set; } = CrossWorldFullLoadHistoryPolicy.KeepPreferCurrentWorld;

    public CrossWorldStopHistoryPolicy CrossWorldStopPolicy { get; set; } = CrossWorldStopHistoryPolicy.KeepWithExpiry;

    public int VisitedWorldCacheExpireMinutes { get; set; } = 30;

    public CrossWorldPostBuyBehavior CrossWorldPostBuyBehavior { get; set; } = CrossWorldPostBuyBehavior.StayAndHuntAutoReturnWhenNeeded;

    public List<uint> ExcludedCrossWorldIds { get; set; } = [];

    public CombatPluginType CombatPlugin { get; set; } = CombatPluginType.RSR;

    public NavBackendKind NavBackend { get; set; } = NavBackendKind.Auto;

    public bool EnableBossModAi { get; set; } = true;

    public float FieldCombatMaxChestDistance { get; set; } = 12.0f;

    public DoorPreference DoorPreference { get; set; } = DoorPreference.Left;

    public int MinFreeBagSlots { get; set; } = 10;

    public int MinDurabilityPercent { get; set; } = 20;

    public bool EnableSelfRepair { get; set; } = true;

    public FallbackDestination FallbackDestination { get; set; } = FallbackDestination.Aetheryte;

    public uint FallbackAetheryteId { get; set; } = TreasureMapData.LimsaLominsaAetheryteId;

    public int ActionDelayMs { get; set; } = 800;

    public int ActionDelayRandomJitterMs { get; set; } = 300;

    public bool EnableSystemBeep { get; set; } = true;

    public bool EnableTelegramPush { get; set; } = false;

    public string TelegramBotToken { get; set; } = string.Empty;

    public string TelegramChatId { get; set; } = string.Empty;

    public bool EnableDiscordPush { get; set; } = false;

    public string DiscordWebhookUrl { get; set; } = string.Empty;

    public void SyncRestockFlagsFromMode()
    {
        switch (EmptyMapRestockMode)
        {
            case EmptyMapRestockMode.MailThenMarket:
                EnableMailRestock = true;
                EnableMarketBoardRestock = true;
                break;
            case EmptyMapRestockMode.MarketDirect:
                EnableMailRestock = false;
                EnableMarketBoardRestock = true;
                break;
            case EmptyMapRestockMode.MailOnly:
                EnableMailRestock = true;
                EnableMarketBoardRestock = false;
                break;
            case EmptyMapRestockMode.StopWhenEmpty:
                EnableMailRestock = false;
                EnableMarketBoardRestock = false;
                break;
            default:
                EmptyMapRestockMode = EmptyMapRestockMode.MailThenMarket;
                EnableMailRestock = true;
                EnableMarketBoardRestock = true;
                break;
        }
    }

    public static Configuration Load(IDalamudPluginInterface pluginInterface)
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        var config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        var needsSave = false;

        if (config.Version < 2)
        {
            // Migrate legacy Version 1 enum indices (G8=0, G10=1, G12=2, G14=3, G15=4, G17=5)
            // to the full G1..G18 enum values so default G14 (old index 3) is not misread as G3.
            config.SelectedMapTier = (int)config.SelectedMapTier switch
            {
                0 => MapTier.G8,
                1 => MapTier.G10,
                2 => MapTier.G12,
                3 => MapTier.G14,
                4 => MapTier.G15,
                5 => MapTier.G17,
                _ => Enum.IsDefined(config.SelectedMapTier) ? config.SelectedMapTier : MapTier.G14,
            };
            config.Version = 2;
            needsSave = true;
        }

        if (config.Version < 3)
        {
            // Migrate Version 2 boolean flags to EmptyMapRestockMode, defaulting existing mail-enabled
            // configs to MailThenMarket so empty mailboxes automatically fall back to the Market Board.
            if (!config.EnableMailRestock && config.EnableMarketBoardRestock)
            {
                config.EmptyMapRestockMode = EmptyMapRestockMode.MarketDirect;
            }
            else if (!config.EnableMailRestock && !config.EnableMarketBoardRestock)
            {
                config.EmptyMapRestockMode = EmptyMapRestockMode.StopWhenEmpty;
            }
            else
            {
                config.EmptyMapRestockMode = EmptyMapRestockMode.MailThenMarket;
            }

            config.SyncRestockFlagsFromMode();
            config.Version = 3;
            needsSave = true;
        }

        if (!Enum.IsDefined(config.EmptyMapRestockMode))
        {
            config.EmptyMapRestockMode = EmptyMapRestockMode.MailThenMarket;
            config.SyncRestockFlagsFromMode();
            needsSave = true;
        }
        else
        {
            var prevMail = config.EnableMailRestock;
            var prevMarket = config.EnableMarketBoardRestock;
            config.SyncRestockFlagsFromMode();
            if (prevMail != config.EnableMailRestock || prevMarket != config.EnableMarketBoardRestock)
            {
                needsSave = true;
            }
        }

        if (!Enum.IsDefined(config.SelectedMapTier))
        {
            config.SelectedMapTier = MapTier.G14;
            needsSave = true;
        }

        if (!Enum.IsDefined(config.MailRestockDestination))
        {
            config.MailRestockDestination = config.MailAetheryteId switch
            {
                TreasureMapData.GridaniaAetheryteId => TreasureRestockDestination.Gridania,
                TreasureMapData.UldahAetheryteId => TreasureRestockDestination.Uldah,
                _ => TreasureRestockDestination.LimsaLominsa,
            };
            needsSave = true;
        }

        if (!Enum.IsDefined(config.MarketRestockDestination))
        {
            config.MarketRestockDestination = TreasureRestockDestination.LimsaLominsa;
            needsSave = true;
        }

        if (config.Version < 4)
        {
            config.EnableCrossWorldMarket = true;
            config.EnableUniversalisPreCheck = true;
            config.CrossWorldFullLoadPolicy = CrossWorldFullLoadHistoryPolicy.KeepPreferCurrentWorld;
            config.CrossWorldStopPolicy = CrossWorldStopHistoryPolicy.KeepWithExpiry;
            config.VisitedWorldCacheExpireMinutes = 30;
            config.CrossWorldPostBuyBehavior = CrossWorldPostBuyBehavior.StayAndHuntAutoReturnWhenNeeded;
            config.ExcludedCrossWorldIds ??= [];
            config.Version = 4;
            needsSave = true;
        }

        if (config.Version < 5)
        {
            config.FieldCombatMaxChestDistance = 12.0f;
            config.Version = 5;
            needsSave = true;
        }

        if (float.IsNaN(config.FieldCombatMaxChestDistance) ||
            float.IsInfinity(config.FieldCombatMaxChestDistance) ||
            config.FieldCombatMaxChestDistance < 0f)
        {
            config.FieldCombatMaxChestDistance = 12.0f;
            needsSave = true;
        }
        else if (config.FieldCombatMaxChestDistance > 0f &&
                 (config.FieldCombatMaxChestDistance < 6f || config.FieldCombatMaxChestDistance > 25f))
        {
            config.FieldCombatMaxChestDistance = Math.Clamp(config.FieldCombatMaxChestDistance, 6f, 25f);
            needsSave = true;
        }

        if (!Enum.IsDefined(config.CrossWorldFullLoadPolicy))
        {
            config.CrossWorldFullLoadPolicy = CrossWorldFullLoadHistoryPolicy.KeepPreferCurrentWorld;
            needsSave = true;
        }

        if (!Enum.IsDefined(config.CrossWorldStopPolicy))
        {
            config.CrossWorldStopPolicy = CrossWorldStopHistoryPolicy.KeepWithExpiry;
            needsSave = true;
        }

        if (!Enum.IsDefined(config.CrossWorldPostBuyBehavior))
        {
            config.CrossWorldPostBuyBehavior = CrossWorldPostBuyBehavior.StayAndHuntAutoReturnWhenNeeded;
            needsSave = true;
        }

        if (!Enum.IsDefined(config.NavBackend))
        {
            config.NavBackend = NavBackendKind.Auto;
            needsSave = true;
        }

        if (config.ExcludedCrossWorldIds == null)
        {
            config.ExcludedCrossWorldIds = [];
            needsSave = true;
        }

        var clampedExpireMinutes = Math.Clamp(config.VisitedWorldCacheExpireMinutes, 0, 1440);
        if (clampedExpireMinutes != config.VisitedWorldCacheExpireMinutes)
        {
            config.VisitedWorldCacheExpireMinutes = clampedExpireMinutes;
            needsSave = true;
        }

        var clampedMaxPrice = Math.Clamp(config.MaxMarketUnitPrice, 0, 99_999_999);
        if (clampedMaxPrice != config.MaxMarketUnitPrice)
        {
            config.MaxMarketUnitPrice = clampedMaxPrice;
            needsSave = true;
        }

        var clampedDelay = Math.Clamp(config.ActionDelayMs, 0, 5000);
        if (clampedDelay != config.ActionDelayMs)
        {
            config.ActionDelayMs = clampedDelay;
            needsSave = true;
        }

        var clampedJitter = Math.Clamp(config.ActionDelayRandomJitterMs, 0, 2000);
        if (clampedJitter != config.ActionDelayRandomJitterMs)
        {
            config.ActionDelayRandomJitterMs = clampedJitter;
            needsSave = true;
        }

        if (needsSave)
        {
            try
            {
                config.Save(pluginInterface);
            }
            catch
            {
                // Ignore transient IO save error during schema migration.
            }
        }

        return config;
    }

    public void Save(IDalamudPluginInterface pluginInterface)
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        pluginInterface.SavePluginConfig(this);
    }
}
