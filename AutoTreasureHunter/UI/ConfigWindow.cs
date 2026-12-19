using System.Numerics;
using AutoTreasureHunter.Data;
using AutoTreasureHunter.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace AutoTreasureHunter.UI;

public sealed class ConfigWindow : Window
{
    private sealed record AetheryteOption(uint Id, string DisplayLabel);

    private static readonly MapTier[] AllMapTiers =
    [
        MapTier.G8,
        MapTier.G10,
        MapTier.G12,
        MapTier.G14,
        MapTier.G15,
        MapTier.G17,
    ];

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly Configuration _config;
    private readonly IDataManager _dataManager;
    private readonly GearsetService _gearsetService;
    private readonly NotificationService _notificationService;

    private IReadOnlyList<GearsetInfo> _cachedGearsets = [];
    private bool _gearsetsInitialized;
    private IReadOnlyList<AetheryteOption>? _aetheryteOptions;

    private string _telegramTestStatus = string.Empty;
    private bool _telegramTesting;
    private string _discordTestStatus = string.Empty;
    private bool _discordTesting;

    public ConfigWindow(
        IDalamudPluginInterface pluginInterface,
        Configuration config,
        IDataManager dataManager,
        GearsetService gearsetService,
        NotificationService notificationService)
        : base("AutoTreasureHunter - 详细配置###ATH_ConfigWindow")
    {
        ArgumentNullException.ThrowIfNull(pluginInterface);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(dataManager);
        ArgumentNullException.ThrowIfNull(gearsetService);
        ArgumentNullException.ThrowIfNull(notificationService);

        _pluginInterface = pluginInterface;
        _config = config;
        _dataManager = dataManager;
        _gearsetService = gearsetService;
        _notificationService = notificationService;

        Size = new Vector2(560, 650);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(480, 480),
            MaximumSize = new Vector2(1200, 1200),
        };
    }

    public override void OnOpen()
    {
        RefreshGearsets();
    }

    public override void Draw()
    {
        if (!_gearsetsInitialized)
        {
            RefreshGearsets();
        }

        DrawMapTierSection();
        ImGui.Spacing();
        DrawGearsetSection();
        ImGui.Spacing();
        DrawRestockSection();
        ImGui.Spacing();
        DrawCombatSection();
        ImGui.Spacing();
        DrawDungeonStrategySection();
        ImGui.Spacing();
        DrawSafetyAndFallbackSection();
        ImGui.Spacing();
        DrawNotificationSection();
    }

    private void DrawMapTierSection()
    {
        if (!ImGui.CollapsingHeader("1. 宝图档位选择", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        var currentInfo = TreasureMapData.GetTierInfo(_config.SelectedMapTier);
        var currentDungeonDesc = currentInfo.PortalDungeonType == PortalDungeonType.Roulette ? "转盘型" : "选门型";

        ImGui.SetNextItemWidth(340f);
        if (ImGui.BeginCombo("目标宝图档位", $"{currentInfo.DisplayName} ({currentDungeonDesc} | ID:{currentInfo.ItemId})"))
        {
            foreach (var tier in AllMapTiers)
            {
                var info = TreasureMapData.GetTierInfo(tier);
                var typeDesc = info.PortalDungeonType == PortalDungeonType.Roulette ? "转盘型" : "选门型";
                var label = $"{info.DisplayName} ({typeDesc} | ID:{info.ItemId})";
                var selected = _config.SelectedMapTier == tier;

                if (ImGui.Selectable(label, selected))
                {
                    _config.SelectedMapTier = tier;
                    SaveConfig();
                }
            }

            ImGui.EndCombo();
        }
    }

    private void DrawGearsetSection()
    {
        if (!ImGui.CollapsingHeader("2. 启动自动切换职业套装", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        var autoSwitch = _config.AutoSwitchGearset;
        if (ImGui.Checkbox("启动挖宝时自动切换至指定套装", ref autoSwitch))
        {
            _config.AutoSwitchGearset = autoSwitch;
            SaveConfig();
        }

        ImGui.BeginDisabled(!_config.AutoSwitchGearset);

        var selectedGearset = _cachedGearsets.FirstOrDefault(g => g.Id == _config.TargetGearsetId);
        var previewText = selectedGearset != null
            ? $"#{selectedGearset.Id + 1} {selectedGearset.Name} (iLv {selectedGearset.ItemLevel})"
            : $"套装 #{_config.TargetGearsetId + 1} (点击右侧刷新)";

        ImGui.SetNextItemWidth(280f);
        if (ImGui.BeginCombo("目标装备套装", previewText))
        {
            foreach (var gs in _cachedGearsets)
            {
                var label = $"#{gs.Id + 1} {gs.Name} (iLv {gs.ItemLevel})";
                if (ImGui.Selectable(label, gs.Id == _config.TargetGearsetId))
                {
                    _config.TargetGearsetId = gs.Id;
                    SaveConfig();
                }
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine();
        if (ImGui.Button("刷新套装"))
        {
            RefreshGearsets();
        }

        ImGui.SameLine();
        if (ImGui.Button("设为当前"))
        {
            RefreshGearsets();
            var currentId = _gearsetService.GetCurrentGearsetId();
            if (currentId >= 0)
            {
                _config.TargetGearsetId = currentId;
                SaveConfig();
            }
        }

        ImGui.EndDisabled();
    }

    private void DrawRestockSection()
    {
        if (!ImGui.CollapsingHeader("3. 三级自动补货设置", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        var saddlebag = _config.EnableSaddlebagRestock;
        if (ImGui.Checkbox("启用陆行鸟鞍囊自动补货", ref saddlebag))
        {
            _config.EnableSaddlebagRestock = saddlebag;
            SaveConfig();
        }

        var mailRestock = _config.EnableMailRestock;
        if (ImGui.Checkbox("启用莫古力邮箱自动取信满载打包（鞍囊1 + 原地解读1 + 主背包1）", ref mailRestock))
        {
            _config.EnableMailRestock = mailRestock;
            SaveConfig();
        }

        ImGui.BeginDisabled(!_config.EnableMailRestock);
        if (DrawAetheryteCombo("回城取信目标大水晶", _config.MailAetheryteId, out var newMailAetheryte))
        {
            _config.MailAetheryteId = newMailAetheryte;
            SaveConfig();
        }

        ImGui.EndDisabled();
    }

    private void DrawCombatSection()
    {
        if (!ImGui.CollapsingHeader("4. 战斗循环与 AI 走位设置", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        ImGui.SetNextItemWidth(280f);
        if (ImGui.BeginCombo("自动循环战斗插件", GetCombatPluginLabel(_config.CombatPlugin)))
        {
            foreach (var type in Enum.GetValues<CombatPluginType>())
            {
                if (ImGui.Selectable(GetCombatPluginLabel(type), _config.CombatPlugin == type))
                {
                    _config.CombatPlugin = type;
                    SaveConfig();
                }
            }

            ImGui.EndCombo();
        }

        var enableBmAi = _config.EnableBossModAi;
        if (ImGui.Checkbox("独立启用 BossModReborn / BossMod AI 自动走位躲避机制", ref enableBmAi))
        {
            _config.EnableBossModAi = enableBmAi;
            SaveConfig();
        }
    }

    private void DrawDungeonStrategySection()
    {
        if (!ImGui.CollapsingHeader("5. 宝物库副本选门策略", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        ImGui.SetNextItemWidth(280f);
        if (ImGui.BeginCombo("选门型宝物库偏好", GetDoorPreferenceLabel(_config.DoorPreference)))
        {
            foreach (var pref in Enum.GetValues<DoorPreference>())
            {
                if (ImGui.Selectable(GetDoorPreferenceLabel(pref), _config.DoorPreference == pref))
                {
                    _config.DoorPreference = pref;
                    SaveConfig();
                }
            }

            ImGui.EndCombo();
        }
    }

    private void DrawSafetyAndFallbackSection()
    {
        if (!ImGui.CollapsingHeader("6. 防呆保护与阵亡回城设置", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        var minSlots = _config.MinFreeBagSlots;
        ImGui.SetNextItemWidth(240f);
        if (ImGui.SliderInt("战前最低主背包空格数", ref minSlots, 1, 60))
        {
            _config.MinFreeBagSlots = Math.Clamp(minSlots, 1, 140);
            SaveConfig();
        }

        var selfRepair = _config.EnableSelfRepair;
        if (ImGui.Checkbox("启用低耐久原地暗物质自我修理", ref selfRepair))
        {
            _config.EnableSelfRepair = selfRepair;
            SaveConfig();
        }

        ImGui.BeginDisabled(!_config.EnableSelfRepair);
        var minDurability = _config.MinDurabilityPercent;
        ImGui.SetNextItemWidth(240f);
        if (ImGui.SliderInt("触发自我修理耐久阈值 (%)", ref minDurability, 5, 90))
        {
            _config.MinDurabilityPercent = Math.Clamp(minDurability, 1, 99);
            SaveConfig();
        }

        ImGui.EndDisabled();

        ImGui.SetNextItemWidth(280f);
        if (ImGui.BeginCombo("阵亡/翻车安全回城目的地", GetFallbackDestinationLabel(_config.FallbackDestination)))
        {
            foreach (var dest in Enum.GetValues<FallbackDestination>())
            {
                if (ImGui.Selectable(GetFallbackDestinationLabel(dest), _config.FallbackDestination == dest))
                {
                    _config.FallbackDestination = dest;
                    SaveConfig();
                }
            }

            ImGui.EndCombo();
        }

        ImGui.BeginDisabled(_config.FallbackDestination != FallbackDestination.Aetheryte);
        if (DrawAetheryteCombo("安全回城目标大水晶", _config.FallbackAetheryteId, out var newFallbackAetheryte))
        {
            _config.FallbackAetheryteId = newFallbackAetheryte;
            SaveConfig();
        }

        ImGui.EndDisabled();
    }

    private void DrawNotificationSection()
    {
        if (!ImGui.CollapsingHeader("7. 系统提示音与远程告警推送", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        var enableBeep = _config.EnableSystemBeep;
        if (ImGui.Checkbox("启用 Windows 系统提示音（无视游戏后台静音）", ref enableBeep))
        {
            _config.EnableSystemBeep = enableBeep;
            SaveConfig();
        }

        ImGui.SameLine();
        if (ImGui.SmallButton("测试提示音"))
        {
            _notificationService.TestBeep();
        }

        ImGui.Separator();

        var enableTg = _config.EnableTelegramPush;
        if (ImGui.Checkbox("启用 Telegram Bot 远程推送", ref enableTg))
        {
            _config.EnableTelegramPush = enableTg;
            SaveConfig();
        }

        ImGui.BeginDisabled(!_config.EnableTelegramPush);

        var tgToken = _config.TelegramBotToken;
        ImGui.SetNextItemWidth(340f);
        if (ImGui.InputText("Telegram Bot Token", ref tgToken, 512, ImGuiInputTextFlags.Password))
        {
            _config.TelegramBotToken = tgToken.Trim();
            SaveConfig();
        }

        var tgChatId = _config.TelegramChatId;
        ImGui.SetNextItemWidth(240f);
        if (ImGui.InputText("Telegram Chat ID", ref tgChatId, 128))
        {
            _config.TelegramChatId = tgChatId.Trim();
            SaveConfig();
        }

        ImGui.SameLine();
        ImGui.BeginDisabled(_telegramTesting);
        if (ImGui.Button("测试 Telegram"))
        {
            _ = TriggerTelegramTestAsync();
        }

        ImGui.EndDisabled();

        if (!string.IsNullOrEmpty(_telegramTestStatus))
        {
            ImGui.TextUnformatted(_telegramTestStatus);
        }

        ImGui.EndDisabled();

        ImGui.Separator();

        var enableDiscord = _config.EnableDiscordPush;
        if (ImGui.Checkbox("启用 Discord Webhook 远程推送", ref enableDiscord))
        {
            _config.EnableDiscordPush = enableDiscord;
            SaveConfig();
        }

        ImGui.BeginDisabled(!_config.EnableDiscordPush);

        var webhookUrl = _config.DiscordWebhookUrl;
        ImGui.SetNextItemWidth(360f);
        if (ImGui.InputText("Discord Webhook URL", ref webhookUrl, 1024, ImGuiInputTextFlags.Password))
        {
            _config.DiscordWebhookUrl = webhookUrl.Trim();
            SaveConfig();
        }

        ImGui.SameLine();
        ImGui.BeginDisabled(_discordTesting);
        if (ImGui.Button("测试 Discord"))
        {
            _ = TriggerDiscordTestAsync();
        }

        ImGui.EndDisabled();

        if (!string.IsNullOrEmpty(_discordTestStatus))
        {
            ImGui.TextUnformatted(_discordTestStatus);
        }

        ImGui.EndDisabled();
    }

    private bool DrawAetheryteCombo(string label, uint selectedId, out uint updatedId)
    {
        updatedId = selectedId;
        var options = GetOrBuildAetheryteOptions();

        var current = options.FirstOrDefault(o => o.Id == selectedId);
        var preview = current?.DisplayLabel ?? $"以太之光 #{selectedId}";

        var changed = false;
        ImGui.SetNextItemWidth(320f);
        if (ImGui.BeginCombo(label, preview))
        {
            foreach (var opt in options)
            {
                if (ImGui.Selectable(opt.DisplayLabel, opt.Id == selectedId))
                {
                    updatedId = opt.Id;
                    changed = true;
                }
            }

            ImGui.EndCombo();
        }

        return changed;
    }

    private IReadOnlyList<AetheryteOption> GetOrBuildAetheryteOptions()
    {
        if (_aetheryteOptions != null)
        {
            return _aetheryteOptions;
        }

        var list = new List<AetheryteOption>();
        try
        {
            var sheet = _dataManager.GetExcelSheet<Aetheryte>();
            if (sheet != null)
            {
                foreach (var row in sheet)
                {
                    if (row.RowId == 0 || !row.IsAetheryte || row.Invisible)
                    {
                        continue;
                    }

                    var name = string.Empty;
                    if (row.PlaceName.RowId != 0 && row.PlaceName.IsValid)
                    {
                        name = row.PlaceName.Value.Name.ToString();
                    }

                    if (string.IsNullOrWhiteSpace(name) &&
                        row.Territory.RowId != 0 &&
                        row.Territory.IsValid &&
                        row.Territory.Value.PlaceName.RowId != 0 &&
                        row.Territory.Value.PlaceName.IsValid)
                    {
                        name = row.Territory.Value.PlaceName.Value.Name.ToString();
                    }

                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    list.Add(new AetheryteOption(row.RowId, $"{name} (#{row.RowId})"));
                }
            }
        }
        catch
        {
            // Fallback to built-in major city hubs below if Lumina sheet access fails.
        }

        if (list.Count == 0)
        {
            list.Add(new AetheryteOption(8, "利姆萨·罗敏萨下层甲板 (#8)"));
            list.Add(new AetheryteOption(2, "格里达尼亚新街 (#2)"));
            list.Add(new AetheryteOption(9, "乌尔达哈现世回廊 (#9)"));
            list.Add(new AetheryteOption(70, "伊修加德基础层 (#70)"));
            list.Add(new AetheryteOption(111, "黄金港 (#111)"));
            list.Add(new AetheryteOption(133, "水晶都 (#133)"));
            list.Add(new AetheryteOption(182, "旧萨雷安 (#182)"));
            list.Add(new AetheryteOption(216, "图莱尤拉 (#216)"));
        }

        _aetheryteOptions = list;
        return _aetheryteOptions;
    }

    private void RefreshGearsets()
    {
        _cachedGearsets = _gearsetService.GetValidGearsets();
        _gearsetsInitialized = true;
    }

    private void SaveConfig()
    {
        try
        {
            _config.Save(_pluginInterface);
        }
        catch
        {
            // Ignore transient IO save error.
        }
    }

    private async Task TriggerTelegramTestAsync()
    {
        _telegramTesting = true;
        _telegramTestStatus = "Telegram 测试消息发送中...";
        try
        {
            var ok = await _notificationService.TestTelegramAsync().ConfigureAwait(false);
            _telegramTestStatus = ok ? "Telegram 测试推送成功！" : "Telegram 测试失败，请检查 Token/ChatId 或网络。";
        }
        catch (Exception ex)
        {
            _telegramTestStatus = $"Telegram 测试异常：{ex.Message}";
        }
        finally
        {
            _telegramTesting = false;
        }
    }

    private async Task TriggerDiscordTestAsync()
    {
        _discordTesting = true;
        _discordTestStatus = "Discord 测试消息发送中...";
        try
        {
            var ok = await _notificationService.TestDiscordAsync().ConfigureAwait(false);
            _discordTestStatus = ok ? "Discord Webhook 测试推送成功！" : "Discord 测试失败，请检查 Webhook URL 或网络。";
        }
        catch (Exception ex)
        {
            _discordTestStatus = $"Discord 测试异常：{ex.Message}";
        }
        finally
        {
            _discordTesting = false;
        }
    }

    private static string GetCombatPluginLabel(CombatPluginType type) => type switch
    {
        CombatPluginType.RSR => "Rotation Solver Reborn (RSR)",
        CombatPluginType.AEAssist => "AEAssist",
        CombatPluginType.WrathCombo => "Wrath Combo",
        _ => type.ToString(),
    };

    private static string GetDoorPreferenceLabel(DoorPreference pref) => pref switch
    {
        DoorPreference.Left => "固定选择左门",
        DoorPreference.Right => "固定选择右门",
        DoorPreference.Random => "每次随机选择左/右门",
        _ => pref.ToString(),
    };

    private static string GetFallbackDestinationLabel(FallbackDestination dest) => dest switch
    {
        FallbackDestination.PersonalHouse => "个人房屋 (/li home)",
        FallbackDestination.FreeCompanyHouse => "部队房屋 (/li fc)",
        FallbackDestination.Apartment => "公寓 (/li apartment)",
        FallbackDestination.Aetheryte => "指定以太之光大水晶",
        _ => dest.ToString(),
    };
}
