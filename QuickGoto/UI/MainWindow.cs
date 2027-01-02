using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using QuickGoto.Data;
using QuickGoto.Engine;
using QuickGoto.IPC;
using QuickGoto.Services;

namespace QuickGoto.UI;

public sealed class MainWindow : Window
{
    private const string AllGroupsLabel = "全部";
    private static readonly string[] TabLabels = ["快捷列表", "NPC与道具搜索", "分组管理", "设置与备份"];
    private static readonly string[] ManualControlModeLabels = ["直接停止寻路", "暂停并记住进度，松手后自动继续"];
    private static readonly string[] NavBackendLabels = ["自动选择（优先 vnavmesh）", "vnavmesh", "Navex"];
    private static readonly string VersionTag = BuildVersionTag();

    private readonly Configuration _config;
    private readonly ZoneResolver _resolver;
    private readonly WorldCatalogService _catalog;
    private readonly NavigationRouter _nav;
    private readonly LifestreamIpc _lifestream;
    private readonly InteractionService _interaction;
    private readonly NavigationEngine _engine;

    private int _activeTab;
    private string _selectedGroupFilter = AllGroupsLabel;
    private string _searchQuery = string.Empty;
    private string _feedbackMessage = string.Empty;
    private Vector4 _feedbackColor = QgTheme.Emerald;
    private DateTime _feedbackUntilUtc = DateTime.MinValue;
    private bool _cachedVnavOk;
    private bool _cachedNavexOk;
    private bool _cachedLifeOk;
    private DateTime _lastDepCheckUtc = DateTime.MinValue;

    // Manual add form
    private string _manualZoneSearch = string.Empty;
    private uint _manualTerritoryId;
    private string _manualName = string.Empty;
    private float _manualMapX = 21.0f;
    private float _manualMapY = 21.0f;
    private string _manualGroup = Configuration.DefaultGroupName;
    private bool _manualAutoInteract;
    private bool _manualShowInQuickBar = true;
    private bool _manualPreferFly = true;
    private string _manualNotes = string.Empty;
    private int _manualHousingWard;
    private bool _manualHousingSubdivision;
    private uint _lastManualResidentialTerritoryId;
    private bool _manualExpanded;

    // Group management inputs & expansion state
    private string _newGroupName = string.Empty;
    private string _renameGroupInput = string.Empty;
    private readonly HashSet<string> _expandedGroups = new(StringComparer.Ordinal);

    // Edit modal, drag-drop, collapse & splitter state
    private WaypointEntry? _editingEntry;
    private bool _openEditPopupPending;
    private bool _openLotteryPopupPending;
    private uint _lotTerritoryId = 339;
    private int _lotWard = 1;
    private int _lotPlot = 1;
    private bool _lotSubdivision;
    private bool _lotAutoInteract = true;
    private string _lotSizeLabel = string.Empty;
    private string _lotTicketNumber = string.Empty;
    private string _lotUsageLabel = string.Empty;
    private bool _splitterDragging;
    private string? _draggingEntryId;
    private bool _isCollapsed;
    private float _expandedWindowHeight = 660f;
    private float _lastWindowWidth = 780f;
    private float _collapsedWindowHeight = 76f;
    private bool _pendingCollapseResize;

    // World NPC & item vendor catalog search state
    private int _catalogSearchMode;
    private string _catalogQuery = string.Empty;
    private string _catalogTargetGroup = Configuration.DefaultGroupName;
    private string _lastCachedNpcQuery = "\0";
    private int _lastCachedNpcVersion = -1;
    private IReadOnlyList<NpcCatalogEntry> _cachedNpcResults = [];
    private string _lastCachedItemQuery = "\0";
    private int _lastCachedItemVersion = -1;
    private IReadOnlyList<ItemVendorCatalogEntry> _cachedItemResults = [];

    public MainWindow(
        Configuration config,
        ZoneResolver resolver,
        WorldCatalogService catalog,
        NavigationRouter nav,
        LifestreamIpc lifestream,
        InteractionService interaction,
        NavigationEngine engine)
        : base("QuickGoto###QuickGotoMain")
    {
        _config = config;
        _resolver = resolver;
        _catalog = catalog;
        _nav = nav;
        _lifestream = lifestream;
        _interaction = interaction;
        _engine = engine;

        Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(520, 380),
            MaximumSize = new Vector2(8192, 8192),
        };
        Size = new Vector2(780, 660);
        SizeCondition = ImGuiCond.FirstUseEver;

        var defaultGroup = _config.Groups.FirstOrDefault() ?? Configuration.DefaultGroupName;
        _manualGroup = defaultGroup;
        _catalogTargetGroup = defaultGroup;
    }

    public override void PreDraw()
    {
        QgTheme.ApplyConfig(_config);
        QgTheme.Push(0.96f);

        var baseFlags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        if (_isCollapsed)
        {
            Flags = baseFlags | ImGuiWindowFlags.NoResize;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(520, 56),
                MaximumSize = new Vector2(8192, MathF.Max(64f, _collapsedWindowHeight)),
            };
        }
        else
        {
            Flags = baseFlags;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(520, 380),
                MaximumSize = new Vector2(8192, 8192),
            };
        }
    }

    public override void PostDraw()
    {
        QgTheme.Pop();
    }

    public override void Draw()
    {
        ImGui.SetWindowFontScale(_config.UiFontScale);

        if (_pendingCollapseResize)
        {
            ImGui.SetWindowSize(
                new Vector2(
                    MathF.Max(520f, _lastWindowWidth),
                    _isCollapsed ? MathF.Max(64f, _collapsedWindowHeight) : MathF.Max(380f, _expandedWindowHeight)),
                ImGuiCond.Always);
            _pendingCollapseResize = false;
        }
        else
        {
            var winSize = ImGui.GetWindowSize();
            if (winSize.X >= 520f)
            {
                _lastWindowWidth = winSize.X;
            }

            if (!_isCollapsed && winSize.Y >= 380f)
            {
                _expandedWindowHeight = winSize.Y;
            }
        }

        QgTheme.DrawTopAccentStrip();

        var requestThemePopup = false;
        QgTheme.DrawCustomHeader(
            "QuickGoto",
            VersionTag,
            "自由收藏 NPC 与坐标 · 一键传送寻路 · 可选自动交互",
            () => IsOpen = false,
            () =>
            {
                if (DrawHeaderThemeButton())
                {
                    requestThemePopup = true;
                }
            },
            isCollapsed: _isCollapsed,
            onToggleCollapse: () =>
            {
                _isCollapsed = !_isCollapsed;
                _pendingCollapseResize = true;
            });

        _collapsedWindowHeight = MathF.Max(64f, ImGui.GetCursorPosY() + ImGui.GetStyle().WindowPadding.Y);
        if (_isCollapsed && MathF.Abs(ImGui.GetWindowSize().Y - _collapsedWindowHeight) > 2f)
        {
            ImGui.SetWindowSize(new Vector2(ImGui.GetWindowSize().X, _collapsedWindowHeight), ImGuiCond.Always);
        }

        if (requestThemePopup)
        {
            ImGui.OpenPopup("##QG_ThemePopup");
        }

        DrawThemePopup();

        if (_isCollapsed)
        {
            DrawFeedbackBanner();
            return;
        }

        ImGui.Spacing();
        DrawStatusStripCard();
        ImGui.Spacing();

        _activeTab = QgTheme.DrawSegmentedTabs("##QG_SegTabs", TabLabels, _activeTab);
        ImGui.Spacing();

        if (_activeTab == 0)
        {
            DrawQuickAddCard();
            ImGui.Spacing();
            DrawManualAddCard();
            ImGui.Spacing();
        }

        var splitAvailY = ImGui.GetContentRegionAvail().Y;
        var itemSpacingY = ImGui.GetStyle().ItemSpacing.Y;
        var splitterOverhead = 8f + itemSpacingY * 2f;
        var minUpperArea = 110f;
        var maxLogH = MathF.Max(120f, MathF.Min(1200f, splitAvailY - minUpperArea - splitterOverhead));
        var effectiveLogH = Math.Clamp(_config.LogPanelHeight, 85f, MathF.Max(85f, splitAvailY - minUpperArea - splitterOverhead));
        var upperCardH = MathF.Max(minUpperArea, splitAvailY - effectiveLogH - splitterOverhead);

        switch (_activeTab)
        {
            case 0:
                DrawGroupAndEntryListCard(upperCardH);
                break;
            case 1:
                DrawCatalogSearchTab(upperCardH);
                break;
            case 2:
                DrawGroupManagerTab(upperCardH);
                break;
            case 3:
                DrawSettingsTab(upperCardH);
                break;
        }

        DrawLogSplitter(maxLogH);
        DrawLogsCard(effectiveLogH);
        DrawEditModal();
        DrawLotterySetupModal();
        DrawFeedbackBanner();
    }

    public void OpenEditForEntry(WaypointEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _editingEntry = entry.Clone();
        _openEditPopupPending = true;
    }

    public void ShowExternalFeedback(string message, bool isError = false)
    {
        SetFeedback(message, isError);
    }

    public void OpenLotterySetupModal()
    {
        var lot = _config.ActiveLotteryPlot;
        if (lot is { IsConfigured: true })
        {
            _lotTerritoryId = lot.TerritoryTypeId;
            _lotWard = lot.Ward;
            _lotPlot = lot.Plot;
            _lotSubdivision = lot.Plot > 0 ? lot.Plot > 30 : lot.Subdivision;
            _lotAutoInteract = lot.AutoInteractPlacard;
            _lotSizeLabel = lot.SizeLabel;
            _lotTicketNumber = lot.TicketNumber;
            _lotUsageLabel = lot.UsageLabel;
        }
        else if (_interaction.TryReadActiveLotteryFromOpenAddons(out var parsed) && parsed != null)
        {
            _lotTerritoryId = parsed.TerritoryTypeId;
            _lotWard = parsed.Ward;
            _lotPlot = parsed.Plot;
            _lotSubdivision = parsed.Plot > 0 ? parsed.Plot > 30 : parsed.Subdivision;
            _lotAutoInteract = true;
            _lotSizeLabel = parsed.SizeLabel;
            _lotTicketNumber = parsed.TicketNumber;
            _lotUsageLabel = parsed.UsageLabel;
        }
        else
        {
            var currTerr = _interaction.GetCurrentTerritoryId();
            _lotTerritoryId = ZoneResolver.IsResidentialTerritory(currTerr) ? currTerr : 339;
            var currWard = ZoneResolver.IsResidentialTerritory(currTerr) ? _interaction.GetCurrentHousingWard() : 0;
            _lotWard = currWard > 0 ? currWard : 1;
            _lotSubdivision = currWard > 0 && _interaction.IsInHousingSubdivision();
            _lotPlot = _lotSubdivision ? 31 : 1;
            _lotAutoInteract = true;
            _lotSizeLabel = string.Empty;
            _lotTicketNumber = string.Empty;
            _lotUsageLabel = string.Empty;
        }

        _openLotteryPopupPending = true;
    }

    private static bool DrawHeaderThemeButton()
    {
        var label = "主题色";
        var textSize = ImGui.CalcTextSize(label);
        var btnW = textSize.X + 32f;
        var btnH = 28f;
        var curY = ImGui.GetCursorScreenPos().Y;
        var winPos = ImGui.GetWindowPos();
        var rightMax = winPos.X + ImGui.GetWindowContentRegionMax().X;
        ImGui.SetCursorScreenPos(new Vector2(rightMax - 70f - btnW, curY));

        ImGui.PushStyleColor(ImGuiCol.Button, QgTheme.BgCardAlt);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, QgTheme.CyanSoft);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, QgTheme.CyanBg);
        ImGui.PushStyleColor(ImGuiCol.Border, QgTheme.CyanBorder);
        var clicked = ImGui.Button("##QG_ThemeBtn", new Vector2(btnW, btnH));
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        ImGui.PopStyleColor(4);

        var draw = ImGui.GetWindowDrawList();
        var centerY = (min.Y + max.Y) * 0.5f;
        var dotPos = new Vector2(min.X + 12f, centerY);
        draw.AddCircleFilled(dotPos, 4.5f, ImGui.ColorConvertFloat4ToU32(QgTheme.Cyan));
        draw.AddCircle(dotPos, 4.5f, ImGui.ColorConvertFloat4ToU32(QgTheme.CyanBright), 16, 1.0f);
        draw.AddText(
            new Vector2(min.X + 21f, min.Y + (btnH - textSize.Y) * 0.5f),
            ImGui.ColorConvertFloat4ToU32(QgTheme.TextPrimary),
            label);
        return clicked;
    }

    private void DrawThemePopup()
    {
        if (!ImGui.BeginPopup("##QG_ThemePopup"))
        {
            return;
        }

        ImGui.SetWindowFontScale(_config.UiFontScale);
        QgTheme.DrawCardTitle("界面主题与配色", QgTheme.Cyan);
        ImGui.Spacing();

        var presetBtnW = MathF.Max(98f, ImGui.CalcTextSize("极光青").X + 46f);
        var presetBtnH = MathF.Max(28f, ImGui.GetFrameHeight());
        var draw = ImGui.GetWindowDrawList();

        for (var i = 0; i < QgTheme.Presets.Length; i++)
        {
            if (i % 3 != 0)
            {
                ImGui.SameLine(0, 6f);
            }

            var preset = QgTheme.Presets[i];
            var isSelected = _config.ThemePresetIndex == i;
            ImGui.PushStyleColor(ImGuiCol.Button, isSelected ? new Vector4(preset.Accent, 0.24f) : QgTheme.BgCardAlt);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(preset.Accent, 0.32f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(preset.Accent, 0.40f));
            ImGui.PushStyleColor(ImGuiCol.Border, isSelected ? new Vector4(preset.Accent, 0.95f) : QgTheme.BorderCard);
            var clicked = ImGui.Button($"##qg_preset_{i}", new Vector2(presetBtnW, presetBtnH));
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            ImGui.PopStyleColor(4);

            var swatchCenter = new Vector2(min.X + 13.5f, (min.Y + max.Y) * 0.5f);
            var bgLum = (preset.Bg.X * 0.299f) + (preset.Bg.Y * 0.587f) + (preset.Bg.Z * 0.114f);
            var ringBorder = bgLum > 0.55f
                ? new Vector4(0.15f, 0.20f, 0.28f, 0.55f)
                : new Vector4(1f, 1f, 1f, 0.50f);
            draw.AddCircleFilled(swatchCenter, 6.4f, ImGui.ColorConvertFloat4ToU32(new Vector4(preset.Bg, 1f)), 20);
            draw.AddCircle(swatchCenter, 6.4f, ImGui.ColorConvertFloat4ToU32(ringBorder), 20, 1.0f);
            draw.AddCircleFilled(swatchCenter, 3.6f, ImGui.ColorConvertFloat4ToU32(new Vector4(preset.Accent, 1f)), 16);
            var labelSize = ImGui.CalcTextSize(preset.Name);
            draw.AddText(
                new Vector2(min.X + 25f, min.Y + (presetBtnH - labelSize.Y) * 0.5f),
                ImGui.ColorConvertFloat4ToU32(isSelected ? QgTheme.TextPrimary : QgTheme.TextMuted),
                preset.Name);

            if (clicked)
            {
                _config.ThemePresetIndex = i;
                _config.CustomAccentR = preset.Accent.X;
                _config.CustomAccentG = preset.Accent.Y;
                _config.CustomAccentB = preset.Accent.Z;
                _config.CustomBgR = preset.Bg.X;
                _config.CustomBgG = preset.Bg.Y;
                _config.CustomBgB = preset.Bg.Z;
                _config.Save();
                QgTheme.ApplyConfig(_config);
            }
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        var accent = _config.ThemePresetIndex >= 0 && _config.ThemePresetIndex < QgTheme.Presets.Length
            ? QgTheme.Presets[_config.ThemePresetIndex].Accent
            : new Vector3(_config.CustomAccentR, _config.CustomAccentG, _config.CustomAccentB);
        var bg = _config.ThemePresetIndex >= 0 && _config.ThemePresetIndex < QgTheme.Presets.Length
            ? QgTheme.Presets[_config.ThemePresetIndex].Bg
            : new Vector3(_config.CustomBgR, _config.CustomBgG, _config.CustomBgB);

        ImGui.SetNextItemWidth(210f);
        if (ImGui.ColorEdit3("强调色", ref accent))
        {
            _config.ThemePresetIndex = QgTheme.Presets.Length;
            _config.CustomAccentR = accent.X;
            _config.CustomAccentG = accent.Y;
            _config.CustomAccentB = accent.Z;
            _config.CustomBgR = bg.X;
            _config.CustomBgG = bg.Y;
            _config.CustomBgB = bg.Z;
            _config.Save();
            QgTheme.ApplyConfig(_config);
        }

        ImGui.SetNextItemWidth(210f);
        if (ImGui.ColorEdit3("窗口底色", ref bg))
        {
            _config.ThemePresetIndex = QgTheme.Presets.Length;
            _config.CustomAccentR = accent.X;
            _config.CustomAccentG = accent.Y;
            _config.CustomAccentB = accent.Z;
            _config.CustomBgR = bg.X;
            _config.CustomBgG = bg.Y;
            _config.CustomBgB = bg.Z;
            _config.Save();
            QgTheme.ApplyConfig(_config);
        }

        var fontScale = _config.UiFontScale;
        ImGui.SetNextItemWidth(210f);
        if (ImGui.SliderFloat("UI 文字大小", ref fontScale, 0.75f, 1.80f, "%.2fx"))
        {
            _config.UiFontScale = Math.Clamp(fontScale, 0.75f, 1.80f);
            _config.Save();
        }

        ImGui.Spacing();
        if (ImGui.Button("恢复默认", new Vector2(MathF.Max(96f, ImGui.CalcTextSize("恢复默认").X + 24f), 0f)))
        {
            var def = QgTheme.Presets[0];
            _config.ThemePresetIndex = 0;
            _config.CustomAccentR = def.Accent.X;
            _config.CustomAccentG = def.Accent.Y;
            _config.CustomAccentB = def.Accent.Z;
            _config.CustomBgR = def.Bg.X;
            _config.CustomBgG = def.Bg.Y;
            _config.CustomBgB = def.Bg.Z;
            _config.UiFontScale = 1.00f;
            _config.Save();
            QgTheme.ApplyConfig(_config);
        }

        ImGui.EndPopup();
    }

    private void DrawStatusStripCard()
    {
        var framePadX = ImGui.GetStyle().FramePadding.X;
        var personalBtnW = ImGui.CalcTextSize("个人房屋").X + framePadX * 2f + 4f;
        var fcBtnW = ImGui.CalcTextSize("部队房屋").X + framePadX * 2f + 4f;
        var lotteryBtnW = ImGui.CalcTextSize("抽选房屋").X + framePadX * 2f + 4f;
        var barBtnLabel = _config.ShowQuickBar ? "隐藏悬浮栏" : "显示悬浮栏";
        var barBtnW = ImGui.CalcTextSize(barBtnLabel).X + framePadX * 2f + 2f;
        var stopBtnW = MathF.Max(82f, ImGui.CalcTextSize("停止导航").X + framePadX * 2f + 6f);
        var rightTotalW = personalBtnW + 6f + fcBtnW + 6f + lotteryBtnW + 6f + barBtnW + 6f + stopBtnW;
        var wrapButtons = ImGui.GetContentRegionAvail().X < rightTotalW + 205f;
        var statusCardH = ImGui.GetFrameHeight() + ImGui.GetTextLineHeightWithSpacing() + 26f +
                          (wrapButtons ? ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y : 0f);
        if (QgTheme.BeginCard("##QG_StatusCard", height: statusCardH))
        {
            ImGui.SetWindowFontScale(_config.UiFontScale);
            var now = DateTime.UtcNow;
            if ((now - _lastDepCheckUtc).TotalSeconds >= 1.0)
            {
                _cachedVnavOk = _nav.Vnavmesh.IsAvailable();
                _cachedNavexOk = _nav.Navex.IsAvailable();
                _cachedLifeOk = _lifestream.IsAvailable();
                _lastDepCheckUtc = now;
            }

            var useNavex = _nav.UseNavex;
            var activeNavName = useNavex ? "Navex" : "vnavmesh";
            var activeNavOk = useNavex ? _cachedNavexOk : _cachedVnavOk;
            var lifeOk = _cachedLifeOk;
            var frameH = ImGui.GetFrameHeight();

            QgTheme.DrawPillBadge(
                activeNavOk ? activeNavName : $"{activeNavName} 缺失",
                activeNavOk ? QgTheme.Emerald : QgTheme.Rose,
                activeNavOk ? new Vector4(0.20f, 0.83f, 0.60f, 0.14f) : new Vector4(0.98f, 0.44f, 0.52f, 0.14f),
                withDot: true,
                alignHeight: frameH);
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.SetWindowFontScale(_config.UiFontScale);
                ImGui.TextUnformatted($"当前使用寻路引擎：{activeNavName}");
                QgTheme.DrawColoredText(
                    _cachedVnavOk ? QgTheme.Emerald : QgTheme.TextDim,
                    $"vnavmesh：{(_cachedVnavOk ? "已加载" : "未加载")}");
                QgTheme.DrawColoredText(
                    _cachedNavexOk ? QgTheme.Emerald : QgTheme.TextDim,
                    $"Navex：{(_cachedNavexOk ? "已加载" : "未加载")}");
                ImGui.EndTooltip();
            }

            ImGui.SameLine(0, 6f);
            QgTheme.DrawPillBadge(
                lifeOk ? "Lifestream" : "Lifestream 缺失",
                lifeOk ? QgTheme.Emerald : QgTheme.Rose,
                lifeOk ? new Vector4(0.20f, 0.83f, 0.60f, 0.14f) : new Vector4(0.98f, 0.44f, 0.52f, 0.14f),
                withDot: true,
                alignHeight: frameH);

            if (wrapButtons)
            {
                ImGui.SetCursorPosX(ImGui.GetWindowContentRegionMax().X - rightTotalW > ImGui.GetCursorPosX()
                    ? ImGui.GetWindowContentRegionMax().X - rightTotalW
                    : ImGui.GetCursorPosX());
            }
            else
            {
                ImGui.SameLine(MathF.Max(ImGui.GetCursorPosX() + 8f, ImGui.GetWindowContentRegionMax().X - rightTotalW));
            }

            if (QgTheme.DrawSemanticButton(
                    "个人房屋##QG_TopPersonal",
                    QgTheme.BgCardAlt,
                    QgTheme.CyanHover,
                    QgTheme.CyanBorder,
                    new Vector2(personalBtnW, frameH)))
            {
                var ok = _engine.TryNativeTeleportToEstate(EstateKind.Personal, out var msg);
                SetFeedback(msg, isError: !ok);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("直接调用游戏自带传送前往个人房屋");
            }

            ImGui.SameLine(0, 6f);
            if (QgTheme.DrawSemanticButton(
                    "部队房屋##QG_TopFC",
                    QgTheme.BgCardAlt,
                    QgTheme.CyanHover,
                    QgTheme.CyanBorder,
                    new Vector2(fcBtnW, frameH)))
            {
                var ok = _engine.TryNativeTeleportToEstate(EstateKind.FreeCompany, out var msg);
                SetFeedback(msg, isError: !ok);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("直接调用游戏自带传送前往部队房屋");
            }

            ImGui.SameLine(0, 6f);
            DrawTopLotteryButton(lotteryBtnW, frameH);

            ImGui.SameLine(0, 6f);
            if (ImGui.Button(barBtnLabel, new Vector2(barBtnW, frameH)))
            {
                _config.ShowQuickBar = !_config.ShowQuickBar;
                _config.Save();
            }

            ImGui.SameLine(0, 6f);
            if (QgTheme.DrawSemanticButton(
                    "停止导航",
                    QgTheme.RoseBg,
                    QgTheme.RoseHover,
                    new Vector4(0.98f, 0.44f, 0.52f, 0.55f),
                    new Vector2(stopBtnW, frameH),
                    disabled: !_engine.IsBusy))
            {
                _engine.Stop("已手动停止导航");
            }

            var isManualPaused = _engine.State == NavState.ManualPaused;
            var statusCol = isManualPaused
                ? QgTheme.Amber
                : _engine.IsBusy
                    ? QgTheme.CyanBright
                    : QgTheme.TextMuted;
            var statusLabel = isManualPaused ? "手动控制中（松手后自动继续）" : _engine.StatusText;
            var distSuffix = !isManualPaused && _engine.IsBusy && _engine.RemainingDistance > 0.1f
                ? $"  ·  剩余 {_engine.RemainingDistance:F1}m"
                : string.Empty;
            var draw = ImGui.GetWindowDrawList();
            var dotPos = ImGui.GetCursorScreenPos();
            var dotCenter = new Vector2(dotPos.X + 5f, dotPos.Y + ImGui.GetTextLineHeight() * 0.5f);
            draw.AddCircleFilled(dotCenter, 3.6f, ImGui.ColorConvertFloat4ToU32(statusCol));
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 14f);
            QgTheme.DrawColoredText(statusCol, $"状态：{statusLabel}{distSuffix}");
        }

        QgTheme.EndCard();
    }

    private void DrawFeedbackBanner()
    {
        if (!string.IsNullOrEmpty(_feedbackMessage) && DateTime.UtcNow < _feedbackUntilUtc)
        {
            QgTheme.DrawFloatingToast(_feedbackMessage, _feedbackColor);
        }
    }

    private void DrawTopLotteryButton(float btnW, float btnH)
    {
        var lot = _config.ActiveLotteryPlot;
        var hasLot = lot is { IsConfigured: true };
        var borderCol = hasLot
            ? new Vector4(QgTheme.Amber.X, QgTheme.Amber.Y, QgTheme.Amber.Z, 0.80f)
            : QgTheme.CyanBorder;
        var bgCol = hasLot ? QgTheme.CyanSoft : QgTheme.BgCardAlt;

        if (QgTheme.DrawSemanticButton(
                "抽选房屋##QG_TopLottery",
                bgCol,
                QgTheme.CyanHover,
                borderCol,
                new Vector2(btnW, btnH)))
        {
            if (hasLot)
            {
                var ok = _engine.TryNavigateToLotteryPlot(out var msg);
                SetFeedback(msg, isError: !ok);
            }
            else
            {
                SetFeedback("正在自动读取抽选房屋...");
                _ = _engine.StartAutoLotteryProbe(autoNavigateOnFound: true, (msg, isErr) => SetFeedback(msg, isErr));
            }
        }

        if (ImGui.BeginPopupContextItem("##QG_TopLotteryCtx"))
        {
            ImGui.SetWindowFontScale(_config.UiFontScale);
            if (hasLot && ImGui.MenuItem("立刻前往"))
            {
                var ok = _engine.TryNavigateToLotteryPlot(out var msg);
                SetFeedback(msg, isError: !ok);
            }

            if (ImGui.MenuItem("设置 / 编辑抽选房屋"))
            {
                OpenLotterySetupModal();
            }

            if (ImGui.MenuItem("自动读取抽选房屋"))
            {
                SetFeedback("正在自动读取抽选房屋...");
                _ = _engine.StartAutoLotteryProbe(autoNavigateOnFound: false, (msg, isErr) => SetFeedback(msg, isErr));
            }

            if (hasLot)
            {
                ImGui.Separator();
                ImGui.PushStyleColor(ImGuiCol.Text, QgTheme.Rose);
                var clearClicked = ImGui.MenuItem("清除记录");
                ImGui.PopStyleColor();
                if (clearClicked)
                {
                    _config.ActiveLotteryPlot = null;
                    _config.Save();
                    SetFeedback("已清除抽选房屋记录。");
                }
            }

            ImGui.EndPopup();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.SetWindowFontScale(_config.UiFontScale);
            if (hasLot && lot != null)
            {
                var divText = (lot.Plot > 0 ? lot.Plot > 30 : lot.Subdivision) ? "扩建区 (31-60号)" : "主区 (1-30号)";
                ImGui.TextUnformatted(_resolver.FormatLotteryPlotLabel(lot));
                QgTheme.DrawColoredText(QgTheme.Amber, divText);
                if (!string.IsNullOrWhiteSpace(lot.TicketNumber))
                {
                    QgTheme.DrawColoredText(QgTheme.TextMuted, $"号码凭证：{lot.TicketNumber}");
                }

                if (!string.IsNullOrWhiteSpace(lot.UsageLabel))
                {
                    QgTheme.DrawColoredText(QgTheme.TextMuted, $"土地用途：{lot.UsageLabel}");
                }
            }
            else
            {
                ImGui.TextUnformatted("未设置抽选房屋");
                QgTheme.DrawColoredText(QgTheme.TextMuted, "打开游戏内「土地抽选状况确认」可自动读取");
            }

            QgTheme.DrawColoredText(QgTheme.TextDim, hasLot ? "左键前往 · 右键设置/编辑" : "左键自动读取并前往 · 右键手动设置");
            ImGui.EndTooltip();
        }
    }

    private void SetFeedback(string message, bool isError = false)
    {
        _feedbackMessage = message;
        _feedbackColor = isError ? QgTheme.Rose : QgTheme.Emerald;
        _feedbackUntilUtc = DateTime.UtcNow.AddSeconds(5);
    }

    private void DrawQuickAddCard()
    {
        var targetGroup = _selectedGroupFilter != AllGroupsLabel && _config.Groups.Contains(_selectedGroupFilter)
            ? _selectedGroupFilter
            : _config.Groups[0];

        var btnH = MathF.Max(30f, ImGui.GetFrameHeight() + 2f);
        var quickCardH = ImGui.GetTextLineHeight() + btnH + 32f;
        if (QgTheme.BeginCard("##QG_QuickAdd", height: quickCardH))
        {
            ImGui.SetWindowFontScale(_config.UiFontScale);
            QgTheme.DrawCardTitle("一键收藏", QgTheme.Cyan);
            var avail = ImGui.GetContentRegionAvail().X;
            var w = MathF.Max(100f, (avail - 16f) / 3f);

            if (QgTheme.DrawSemanticButton(
                    "收藏选中 NPC / 物体",
                    QgTheme.CapturePrimaryBg,
                    QgTheme.CapturePrimaryHover,
                    QgTheme.CapturePrimaryBorder,
                    new Vector2(w, btnH)))
            {
                if (_interaction.TryCaptureCurrentTarget(_resolver, out var captured, out var err) && captured != null)
                {
                    AddCapturedEntry(captured, targetGroup, autoInteract: captured.TargetType == WaypointTargetType.NpcOrObject);
                }
                else
                {
                    SetFeedback(err, isError: true);
                }
            }

            ImGui.SameLine(0, 8f);
            if (QgTheme.DrawSemanticButton(
                    "收藏当前站立位置",
                    QgTheme.CaptureSecondaryBg,
                    QgTheme.CaptureSecondaryHover,
                    QgTheme.CaptureSecondaryBorder,
                    new Vector2(w, btnH)))
            {
                if (_interaction.TryCapturePlayerPosition(_resolver, out var captured, out var err) && captured != null)
                {
                    AddCapturedEntry(captured, targetGroup, autoInteract: false);
                }
                else
                {
                    SetFeedback(err, isError: true);
                }
            }

            ImGui.SameLine(0, 8f);
            if (QgTheme.DrawSemanticButton(
                    "收藏地图插旗点",
                    QgTheme.CaptureTertiaryBg,
                    QgTheme.CaptureTertiaryHover,
                    QgTheme.CaptureTertiaryBorder,
                    new Vector2(w, btnH)))
            {
                if (_resolver.TryGetFlagMarker(out var flag) && flag != null)
                {
                    var ward = ZoneResolver.IsResidentialTerritory(flag.TerritoryTypeId) &&
                               flag.TerritoryTypeId == _interaction.GetCurrentTerritoryId()
                        ? _interaction.GetCurrentHousingWard()
                        : 0;
                    var sub = ward > 0 && _interaction.IsInHousingSubdivision();
                    var flagZoneLabel = ZoneResolver.FormatZoneWithWard(flag.ZoneName, flag.TerritoryTypeId, ward, sub);

                    var entry = new WaypointEntry
                    {
                        Name = $"{flagZoneLabel} 插旗 ({flag.MapX:F1}, {flag.MapY:F1})",
                        Group = targetGroup,
                        TargetType = WaypointTargetType.Coordinate,
                        TerritoryTypeId = flag.TerritoryTypeId,
                        MapId = flag.MapId,
                        ZoneName = flag.ZoneName,
                        WorldX = flag.WorldX,
                        WorldY = 0f,
                        WorldZ = flag.WorldZ,
                        MapX = flag.MapX,
                        MapY = flag.MapY,
                        HasExactWorldY = false,
                        AutoInteract = false,
                        ShowInQuickBar = true,
                        PreferFly = true,
                        HousingWard = ward,
                        HousingSubdivision = sub,
                    };
                    _config.Entries.Add(entry);
                    _config.Save();
                    SetFeedback($"已收藏插旗点：{entry.Name}");
                }
                else
                {
                    SetFeedback("当前地图未设置插旗点（可在大地图 Ctrl+左键插旗）。", isError: true);
                }
            }
        }

        QgTheme.EndCard();
    }

    private void AddCapturedEntry(CapturedWaypointData data, string group, bool autoInteract)
    {
        var entry = new WaypointEntry
        {
            Name = data.Name,
            Group = group,
            TargetType = data.TargetType,
            TerritoryTypeId = data.TerritoryTypeId,
            MapId = data.MapId,
            ZoneName = data.ZoneName,
            WorldX = data.WorldPosition.X,
            WorldY = data.WorldPosition.Y,
            WorldZ = data.WorldPosition.Z,
            MapX = data.MapX,
            MapY = data.MapY,
            HasExactWorldY = true,
            TargetObjectName = data.TargetObjectName,
            TargetDataId = data.TargetDataId,
            AutoInteract = autoInteract,
            ShowInQuickBar = true,
            PreferFly = true,
            HousingWard = data.HousingWard,
            HousingSubdivision = data.HousingSubdivision,
        };

        if (data.HousingWard > 0 && ZoneResolver.IsResidentialTerritory(data.TerritoryTypeId))
        {
            _manualTerritoryId = data.TerritoryTypeId;
            _manualHousingWard = data.HousingWard;
            _manualHousingSubdivision = data.HousingSubdivision;
            _lastManualResidentialTerritoryId = data.TerritoryTypeId;
        }

        _config.Entries.Add(entry);
        _config.Save();
        SetFeedback($"已收藏 [{entry.Name}] 至分组 [{group}]。");
    }

    private void DrawManualAddCard()
    {
        var isResidentialManual = ZoneResolver.IsResidentialTerritory(_manualTerritoryId);
        var expandedRows = isResidentialManual ? 6f : 5f;
        var manualCardH = _manualExpanded
            ? ImGui.GetFrameHeightWithSpacing() * expandedRows + 38f
            : ImGui.GetFrameHeight() + 24f;
        if (QgTheme.BeginCard("##QG_ManualCard", height: manualCardH))
        {
            ImGui.SetWindowFontScale(_config.UiFontScale);
            _manualExpanded = ImGui.CollapsingHeader("手动添加（搜索地图 + 输入 X/Y 坐标）");
            if (_manualExpanded)
            {
                if (!_config.Groups.Contains(_manualGroup))
                {
                    _manualGroup = _config.Groups[0];
                }

                if (_manualTerritoryId == 0)
                {
                    var currentTerritory = _interaction.GetCurrentTerritoryId();
                    if (currentTerritory != 0 && _resolver.GetZoneByTerritory(currentTerritory) != null)
                    {
                        _manualTerritoryId = currentTerritory;
                    }
                }

                if (ZoneResolver.IsResidentialTerritory(_manualTerritoryId) &&
                    _lastManualResidentialTerritoryId != _manualTerritoryId)
                {
                    _lastManualResidentialTerritoryId = _manualTerritoryId;
                    if (_interaction.GetCurrentTerritoryId() == _manualTerritoryId)
                    {
                        var currentWard = _interaction.GetCurrentHousingWard();
                        if (currentWard > 0)
                        {
                            _manualHousingWard = currentWard;
                            _manualHousingSubdivision = _interaction.IsInHousingSubdivision();
                        }
                    }
                }

                var selectedZone = _manualTerritoryId != 0 ? _resolver.GetZoneByTerritory(_manualTerritoryId) : null;
                var preview = selectedZone != null ? $"{selectedZone.ZoneName} (#{selectedZone.TerritoryTypeId})" : "点击选择地图...";

                var rowAvail = ImGui.GetContentRegionAvail().X;
                var mapLabelW = ImGui.CalcTextSize("目标地图").X + 12f;
                var grpLabelW = ImGui.CalcTextSize("分组").X + 12f;
                var grpComboW = Math.Clamp(rowAvail * 0.24f, 100f, 165f);
                var mapComboW = Math.Clamp(rowAvail - grpComboW - mapLabelW - grpLabelW - 14f, 140f, 340f);

                ImGui.SetNextItemWidth(mapComboW);
                if (ImGui.BeginCombo("目标地图", preview))
                {
                    ImGui.SetWindowFontScale(_config.UiFontScale);
                    _ = QgTheme.InputTextWithClear("##ZoneSearch", "输入中文地图名或 ID 搜索...", ref _manualZoneSearch, 64, -1f);
                    foreach (var zone in _resolver.SearchZones(_manualZoneSearch, 60))
                    {
                        var isSelected = zone.TerritoryTypeId == _manualTerritoryId;
                        if (ImGui.Selectable($"{zone.ZoneName} (#{zone.TerritoryTypeId})##z_{zone.TerritoryTypeId}", isSelected))
                        {
                            _manualTerritoryId = zone.TerritoryTypeId;
                        }

                        if (isSelected)
                        {
                            ImGui.SetItemDefaultFocus();
                        }
                    }

                    ImGui.EndCombo();
                }

                ImGui.SameLine();
                ImGui.SetNextItemWidth(grpComboW);
                if (ImGui.BeginCombo("分组##ManualGroup", _manualGroup))
                {
                    ImGui.SetWindowFontScale(_config.UiFontScale);
                    foreach (var g in _config.Groups)
                    {
                        if (ImGui.Selectable(g, g == _manualGroup))
                        {
                            _manualGroup = g;
                        }
                    }

                    ImGui.EndCombo();
                }

                if (ZoneResolver.IsResidentialTerritory(_manualTerritoryId))
                {
                    ImGui.SetNextItemWidth(115f);
                    if (ImGui.InputInt("小区 (0=不限)", ref _manualHousingWard))
                    {
                        _manualHousingWard = Math.Clamp(_manualHousingWard, 0, 30);
                        if (_manualHousingWard == 0)
                        {
                            _manualHousingSubdivision = false;
                        }
                    }

                    ImGui.SameLine();
                    ImGui.BeginDisabled(_manualHousingWard <= 0);
                    ImGui.Checkbox("扩展区##ManualSubdiv", ref _manualHousingSubdivision);
                    ImGui.EndDisabled();
                }

                var coordW = Math.Clamp(rowAvail * 0.14f, 68f, 100f);
                var nameLabelW = ImGui.CalcTextSize("显示名称").X + 12f;
                var xyLabelsW = ImGui.CalcTextSize("X").X + ImGui.CalcTextSize("Y").X + 36f;
                var nameInputW = Math.Clamp(rowAvail - coordW * 2f - nameLabelW - xyLabelsW, 110f, 280f);

                ImGui.SetNextItemWidth(nameInputW);
                ImGui.InputTextWithHint("显示名称", "留空自动使用地图与坐标", ref _manualName, 64);
                ImGui.SameLine();
                ImGui.SetNextItemWidth(coordW);
                ImGui.InputFloat("X", ref _manualMapX, 0f, 0f, "%.1f");
                ImGui.SameLine();
                ImGui.SetNextItemWidth(coordW);
                ImGui.InputFloat("Y", ref _manualMapY, 0f, 0f, "%.1f");

                var noteLabelW = ImGui.CalcTextSize("备注（可选）").X + 14f;
                ImGui.SetNextItemWidth(MathF.Min(460f, MathF.Max(140f, rowAvail - noteLabelW)));
                ImGui.InputTextWithHint("备注（可选）", "悬浮提示时显示", ref _manualNotes, 128);

                ImGui.Checkbox("自动交互##ManualInteract", ref _manualAutoInteract);
                ImGui.SameLine();
                ImGui.Checkbox("加入悬浮栏##ManualQuickBar", ref _manualShowInQuickBar);
                ImGui.SameLine();
                ImGui.Checkbox("优先飞行##ManualFly", ref _manualPreferFly);
                ImGui.SameLine();

                var addBtnW = MathF.Max(100f, ImGui.CalcTextSize("添加到列表").X + ImGui.GetStyle().FramePadding.X * 2f + 6f);
                if (QgTheme.DrawSemanticButton("添加到列表", QgTheme.CyanBg, QgTheme.CyanHover, QgTheme.CyanBorder, new Vector2(addBtnW, 0)))
                {
                    if (selectedZone == null)
                    {
                        SetFeedback("请先选择一个目标地图。", isError: true);
                    }
                    else
                    {
                        var isResZone = ZoneResolver.IsResidentialTerritory(selectedZone.TerritoryTypeId);
                        var ward = isResZone ? Math.Clamp(_manualHousingWard, 0, 30) : 0;
                        var subdiv = ward > 0 && _manualHousingSubdivision;
                        var zoneDisplay = ZoneResolver.FormatZoneWithWard(selectedZone.ZoneName, selectedZone.TerritoryTypeId, ward, subdiv);
                        var (wx, wz) = ZoneResolver.MapToWorldCoords(_manualMapX, _manualMapY, selectedZone.SizeFactor, selectedZone.OffsetX, selectedZone.OffsetY);
                        var displayName = string.IsNullOrWhiteSpace(_manualName)
                            ? $"{zoneDisplay} ({_manualMapX:F1}, {_manualMapY:F1})"
                            : _manualName.Trim();

                        var entry = new WaypointEntry
                        {
                            Name = displayName,
                            Group = _manualGroup,
                            TargetType = _manualAutoInteract ? WaypointTargetType.NpcOrObject : WaypointTargetType.Coordinate,
                            TerritoryTypeId = selectedZone.TerritoryTypeId,
                            MapId = selectedZone.MapId,
                            ZoneName = selectedZone.ZoneName,
                            WorldX = wx,
                            WorldY = 0f,
                            WorldZ = wz,
                            MapX = _manualMapX,
                            MapY = _manualMapY,
                            HasExactWorldY = false,
                            AutoInteract = _manualAutoInteract,
                            ShowInQuickBar = _manualShowInQuickBar,
                            PreferFly = _manualPreferFly,
                            Notes = _manualNotes.Trim(),
                            HousingWard = ward,
                            HousingSubdivision = subdiv,
                        };

                        _config.Entries.Add(entry);
                        _config.Save();
                        _manualName = string.Empty;
                        _manualNotes = string.Empty;
                        SetFeedback($"已手动添加：{entry.Name}");
                    }
                }
            }
        }

        QgTheme.EndCard();
    }

    private void DrawGroupAndEntryListCard(float listCardHeight)
    {
        if (QgTheme.BeginCard("##QG_ListCard", height: listCardHeight))
        {
            ImGui.SetWindowFontScale(_config.UiFontScale);
            var filterOptions = new List<string>(_config.Groups.Count + 1) { AllGroupsLabel };
            filterOptions.AddRange(_config.Groups);
            if (!filterOptions.Contains(_selectedGroupFilter))
            {
                _selectedGroupFilter = AllGroupsLabel;
            }

            var availMaxX = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
            var filterBtnH = MathF.Max(26f, ImGui.GetFrameHeight());
            var filterPadX2 = ImGui.GetStyle().FramePadding.X * 2f;
            for (var i = 0; i < filterOptions.Count; i++)
            {
                var g = filterOptions[i];
                var chipW = ImGui.CalcTextSize(g).X + filterPadX2 + 4f;
                if (i > 0 && ImGui.GetItemRectMax().X + 5f + chipW < availMaxX)
                {
                    ImGui.SameLine(0, 5f);
                }

                var active = _selectedGroupFilter == g;
                if (active)
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, QgTheme.CyanSoft);
                    ImGui.PushStyleColor(ImGuiCol.Border, QgTheme.CyanBorder);
                    ImGui.PushStyleColor(ImGuiCol.Text, QgTheme.CyanBright);
                }

                if (ImGui.Button($"{g}##gf_{i}", new Vector2(0f, filterBtnH)))
                {
                    _selectedGroupFilter = g;
                }

                if (active)
                {
                    ImGui.PopStyleColor(3);
                }
            }

            var filtered = new List<int>();
            var q = _searchQuery.Trim();
            for (var i = 0; i < _config.Entries.Count; i++)
            {
                var e = _config.Entries[i];
                if (_selectedGroupFilter != AllGroupsLabel && e.Group != _selectedGroupFilter)
                {
                    continue;
                }

                var formattedZone = ZoneResolver.FormatZoneWithWard(e.ZoneName, e.TerritoryTypeId, e.HousingWard, e.HousingSubdivision);
                if (!string.IsNullOrEmpty(q) &&
                    !e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                    !formattedZone.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                    !e.TargetObjectName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                    !e.Notes.Contains(q, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                filtered.Add(i);
            }

            var entrySearchW = MathF.Min(260f, MathF.Max(140f, ImGui.GetContentRegionAvail().X - 120f));
            _ = QgTheme.InputTextWithClear("##EntrySearch", "搜索名称 / 地图 / 备注...", ref _searchQuery, 64, entrySearchW);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            var countLabel = filtered.Count == _config.Entries.Count
                ? $"共 {_config.Entries.Count} 条"
                : $"显示 {filtered.Count} / 共 {_config.Entries.Count} 条";
            QgTheme.DrawColoredText(QgTheme.TextDim, countLabel);

            var innerH = MathF.Max(60f, ImGui.GetContentRegionAvail().Y);
            ImGui.PushStyleColor(ImGuiCol.ChildBg, QgTheme.BgTerminal);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8f);
            if (ImGui.BeginChild("##EntryListChild", new Vector2(0, innerH), true))
            {
                ImGui.SetWindowFontScale(_config.UiFontScale);
                if (filtered.Count == 0)
                {
                    QgTheme.DrawColoredText(QgTheme.TextDim, "暂无符合条件的快捷地点，请使用上方按钮收藏或手动添加。");
                }

                var frameH = ImGui.GetFrameHeight();
                var rowH = frameH + 16f;
                var goBtnW = MathF.Max(62f, ImGui.CalcTextSize("前往中").X + 20f);
                var padX2 = ImGui.GetStyle().FramePadding.X * 2f;
                var upBtnW = MathF.Max(28f, ImGui.CalcTextSize("↑").X + padX2 + 2f);
                var downBtnW = MathF.Max(28f, ImGui.CalcTextSize("↓").X + padX2 + 2f);
                var editBtnW = MathF.Max(46f, ImGui.CalcTextSize("编辑").X + padX2 + 4f);
                var delBtnW = MathF.Max(34f, ImGui.CalcTextSize("删").X + padX2 + 4f);
                var actionsColW = upBtnW + downBtnW + editBtnW + delBtnW + 12f + 6f;
                var activeRowBg = Vector4.Lerp(QgTheme.BgCard, new Vector4(QgTheme.Cyan.X, QgTheme.Cyan.Y, QgTheme.Cyan.Z, 1f), 0.18f);

                for (var fi = 0; fi < filtered.Count; fi++)
                {
                    var idx = filtered[fi];
                    var entry = _config.Entries[idx];
                    var isCurrent = _engine.ActiveEntry?.Id == entry.Id;

                    ImGui.PushID(entry.Id);
                    ImGui.PushStyleColor(ImGuiCol.ChildBg, isCurrent ? activeRowBg : QgTheme.BgCard);
                    ImGui.PushStyleColor(ImGuiCol.Border, isCurrent ? QgTheme.CyanBorder : QgTheme.BorderSubtle);
                    ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8f);
                    ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8f, 7f));

                    if (ImGui.BeginChild("##row", new Vector2(0, rowH), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
                    {
                        ImGui.SetWindowFontScale(_config.UiFontScale);
                        var rowMin = ImGui.GetWindowPos();
                        var rowMax = rowMin + ImGui.GetWindowSize();
                        var showRowDropHighlight = false;
                        var zoneDisplay = ZoneResolver.FormatZoneWithWard(
                            entry.ZoneName,
                            entry.TerritoryTypeId,
                            entry.HousingWard,
                            entry.HousingSubdivision);
                        var removedOrMoved = false;
                        if (ImGui.BeginTable("##row_tbl", 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX))
                        {
                            ImGui.TableSetupColumn("info", ImGuiTableColumnFlags.WidthStretch);
                            ImGui.TableSetupColumn("actions", ImGuiTableColumnFlags.WidthFixed, actionsColW);
                            ImGui.TableNextRow();

                            ImGui.TableNextColumn();
                            if (QgTheme.DrawSemanticButton(
                                    isCurrent ? "前往中" : "前往",
                                    isCurrent ? QgTheme.CyanBg : QgTheme.BgCardAlt,
                                    QgTheme.CyanHover,
                                    isCurrent ? QgTheme.CyanBright : QgTheme.CyanBorder,
                                    new Vector2(goBtnW, frameH)))
                            {
                                _engine.StartNavigation(entry);
                            }

                            AttachEntryDragDrop(entry, ref removedOrMoved, ref showRowDropHighlight);

                            if (ImGui.BeginPopupContextItem($"##ml_ctx_{entry.Id}"))
                            {
                                ImGui.SetWindowFontScale(_config.UiFontScale);
                                DrawEntryRowContextMenu(entry, idx, ref removedOrMoved);
                                ImGui.EndPopup();
                            }

                            ImGui.SameLine(0, 8f);
                            ImGui.AlignTextToFramePadding();
                            var nameSize = ImGui.CalcTextSize(entry.Name);
                            ImGui.PushStyleColor(ImGuiCol.HeaderHovered, QgTheme.CyanSoft);
                            ImGui.PushStyleColor(ImGuiCol.HeaderActive, QgTheme.CyanBg);
                            _ = ImGui.Selectable(
                                $"{entry.Name}##row_lbl_{entry.Id}",
                                false,
                                ImGuiSelectableFlags.None,
                                new Vector2(MathF.Max(12f, nameSize.X), nameSize.Y));
                            ImGui.PopStyleColor(2);
                            AttachEntryDragDrop(entry, ref removedOrMoved, ref showRowDropHighlight);
                            if (ImGui.IsItemHovered())
                            {
                                ImGui.BeginTooltip();
                                ImGui.SetWindowFontScale(_config.UiFontScale);
                                ImGui.TextUnformatted(entry.Name);
                                QgTheme.DrawColoredText(QgTheme.TextMuted, $"{zoneDisplay} ({entry.MapX:F1}, {entry.MapY:F1})  ·  分组：{entry.Group}");
                                if (!string.IsNullOrWhiteSpace(entry.TargetObjectName) &&
                                    !string.Equals(entry.TargetObjectName, entry.Name, StringComparison.OrdinalIgnoreCase))
                                {
                                    QgTheme.DrawColoredText(QgTheme.Amber, $"目标物体：{entry.TargetObjectName}");
                                }

                                if (!string.IsNullOrWhiteSpace(entry.Notes))
                                {
                                    ImGui.TextUnformatted(entry.Notes);
                                }

                                QgTheme.DrawColoredText(QgTheme.TextDim, "左键拖动可排序 · 右键打开快捷操作菜单");
                                ImGui.EndTooltip();
                            }

                            ImGui.SameLine(0, 6f);
                            ImGui.AlignTextToFramePadding();
                            QgTheme.DrawColoredText(QgTheme.TextDim, $"{zoneDisplay} ({entry.MapX:F1}, {entry.MapY:F1})");

                            if (entry.TargetType == WaypointTargetType.NpcOrObject)
                            {
                                ImGui.SameLine(0, 5f);
                                QgTheme.DrawPillBadge("NPC", QgTheme.Amber, new Vector4(0.98f, 0.75f, 0.14f, 0.14f), alignHeight: frameH);
                            }

                            if (entry.AutoInteract)
                            {
                                ImGui.SameLine(0, 4f);
                                QgTheme.DrawPillBadge("交互", QgTheme.Emerald, new Vector4(0.20f, 0.83f, 0.60f, 0.14f), alignHeight: frameH);
                            }

                            if (entry.ShowInQuickBar)
                            {
                                ImGui.SameLine(0, 4f);
                                QgTheme.DrawPillBadge("栏", QgTheme.CyanBright, QgTheme.CyanSoft, alignHeight: frameH);
                            }

                            ImGui.TableNextColumn();

                            ImGui.BeginDisabled(fi <= 0);
                            if (!removedOrMoved && ImGui.Button("↑", new Vector2(upBtnW, frameH)) && fi > 0)
                            {
                                var prevIdx = filtered[fi - 1];
                                (_config.Entries[prevIdx], _config.Entries[idx]) = (_config.Entries[idx], _config.Entries[prevIdx]);
                                _config.Save();
                                removedOrMoved = true;
                            }

                            ImGui.EndDisabled();

                            ImGui.SameLine(0, 4f);
                            ImGui.BeginDisabled(fi >= filtered.Count - 1);
                            if (!removedOrMoved && ImGui.Button("↓", new Vector2(downBtnW, frameH)) && fi < filtered.Count - 1)
                            {
                                var nextIdx = filtered[fi + 1];
                                (_config.Entries[nextIdx], _config.Entries[idx]) = (_config.Entries[idx], _config.Entries[nextIdx]);
                                _config.Save();
                                removedOrMoved = true;
                            }

                            ImGui.EndDisabled();

                            ImGui.SameLine(0, 4f);
                            if (!removedOrMoved && ImGui.Button("编辑", new Vector2(editBtnW, frameH)))
                            {
                                OpenEditForEntry(entry);
                            }

                            ImGui.SameLine(0, 4f);
                            if (!removedOrMoved && ImGui.Button("删", new Vector2(delBtnW, frameH)))
                            {
                                if (_engine.ActiveEntry?.Id == entry.Id)
                                {
                                    _engine.Stop("目标条目已删除");
                                }

                                _config.Entries.RemoveAt(idx);
                                _config.Save();
                                removedOrMoved = true;
                            }

                            ImGui.EndTable();
                        }

                        if (!removedOrMoved &&
                            ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) &&
                            ImGui.IsMouseReleased(ImGuiMouseButton.Right))
                        {
                            ImGui.OpenPopup($"##ml_ctx_row_{entry.Id}");
                        }

                        if (ImGui.BeginPopup($"##ml_ctx_row_{entry.Id}"))
                        {
                            ImGui.SetWindowFontScale(_config.UiFontScale);
                            DrawEntryRowContextMenu(entry, idx, ref removedOrMoved);
                            ImGui.EndPopup();
                        }

                        if (!removedOrMoved && showRowDropHighlight)
                        {
                            QgTheme.DrawCustomDropHighlight(rowMin, rowMax, 8f);
                        }

                        if (removedOrMoved)
                        {
                            ImGui.EndChild();
                            ImGui.PopStyleVar(2);
                            ImGui.PopStyleColor(2);
                            ImGui.PopID();
                            break;
                        }
                    }

                    ImGui.EndChild();
                    ImGui.PopStyleVar(2);
                    ImGui.PopStyleColor(2);
                    ImGui.PopID();
                }
            }

            ImGui.EndChild();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor();
        }

        QgTheme.EndCard();
    }

    private void DrawEntryRowContextMenu(WaypointEntry entry, int entryIndex, ref bool removedOrMoved)
    {
        if (ImGui.MenuItem("立刻前往"))
        {
            _engine.StartNavigation(entry);
        }

        if (ImGui.MenuItem("编辑条目"))
        {
            OpenEditForEntry(entry);
        }

        if (ImGui.MenuItem("复制坐标信息"))
        {
            var zoneDisplay = ZoneResolver.FormatZoneWithWard(
                entry.ZoneName,
                entry.TerritoryTypeId,
                entry.HousingWard,
                entry.HousingSubdivision);
            ImGui.SetClipboardText($"{entry.Name} - {zoneDisplay} ({entry.MapX:F1}, {entry.MapY:F1})");
            SetFeedback($"已复制坐标信息：{entry.Name}");
        }

        if (ImGui.MenuItem(entry.ShowInQuickBar ? "移出悬浮栏" : "加入悬浮栏"))
        {
            entry.ShowInQuickBar = !entry.ShowInQuickBar;
            _config.Save();
        }

        if (ImGui.MenuItem(entry.AutoInteract ? "关闭自动交互" : "开启自动交互"))
        {
            entry.AutoInteract = !entry.AutoInteract;
            _config.Save();
        }

        if (ImGui.BeginMenu("移动分组"))
        {
            ImGui.SetWindowFontScale(_config.UiFontScale);
            foreach (var g in _config.Groups)
            {
                if (ImGui.Selectable(g, entry.Group == g) && entry.Group != g)
                {
                    entry.Group = g;
                    _config.Save();
                    SetFeedback($"已将 [{entry.Name}] 移至 [{g}]。");
                    if (_selectedGroupFilter != AllGroupsLabel)
                    {
                        removedOrMoved = true;
                    }
                }
            }

            ImGui.EndMenu();
        }

        ImGui.Separator();
        ImGui.PushStyleColor(ImGuiCol.Text, QgTheme.Rose);
        var deleteClicked = ImGui.MenuItem("删除条目");
        ImGui.PopStyleColor();
        if (deleteClicked)
        {
            if (_engine.ActiveEntry?.Id == entry.Id)
            {
                _engine.Stop("目标条目已删除");
            }

            if (entryIndex >= 0 && entryIndex < _config.Entries.Count && _config.Entries[entryIndex].Id == entry.Id)
            {
                _config.Entries.RemoveAt(entryIndex);
            }
            else
            {
                _config.Entries.Remove(entry);
            }

            _config.Save();
            SetFeedback($"已删除条目：{entry.Name}");
            removedOrMoved = true;
        }
    }

    private void AttachEntryDragDrop(WaypointEntry entry, ref bool removedOrMoved, ref bool showDropHighlight)
    {
        if (ImGui.BeginDragDropSource())
        {
            ImGui.SetWindowFontScale(_config.UiFontScale);
            _draggingEntryId = entry.Id;
            ImGui.SetDragDropPayload("QG_ENTRY", [1], ImGuiCond.None);
            ImGui.TextUnformatted($"拖动排序：{entry.Name}");
            ImGui.EndDragDropSource();
        }

        if (ImGui.BeginDragDropTarget())
        {
            if (!string.IsNullOrEmpty(_draggingEntryId) &&
                !string.Equals(_draggingEntryId, entry.Id, StringComparison.Ordinal))
            {
                showDropHighlight = true;
            }

            var payload = ImGui.AcceptDragDropPayload("QG_ENTRY");
            if (!payload.IsNull && !string.IsNullOrEmpty(_draggingEntryId))
            {
                if (MoveEntryToTarget(_draggingEntryId, entry.Id))
                {
                    removedOrMoved = true;
                }

                _draggingEntryId = null;
            }

            ImGui.EndDragDropTarget();
        }
    }

    private bool MoveEntryToTarget(string sourceId, string targetId)
    {
        if (string.IsNullOrEmpty(sourceId) ||
            string.IsNullOrEmpty(targetId) ||
            string.Equals(sourceId, targetId, StringComparison.Ordinal))
        {
            return false;
        }

        var srcIdx = _config.Entries.FindIndex(e => string.Equals(e.Id, sourceId, StringComparison.Ordinal));
        var dstIdx = _config.Entries.FindIndex(e => string.Equals(e.Id, targetId, StringComparison.Ordinal));
        if (srcIdx < 0 || dstIdx < 0 || srcIdx == dstIdx)
        {
            return false;
        }

        var item = _config.Entries[srcIdx];
        _config.Entries.RemoveAt(srcIdx);
        _config.Entries.Insert(dstIdx, item);
        _config.Save();
        return true;
    }

    private void DrawCatalogSearchTab(float cardHeight)
    {
        _catalog.EnsureIndexStarted();

        if (!_config.Groups.Contains(_catalogTargetGroup))
        {
            _catalogTargetGroup = _config.Groups.FirstOrDefault() ?? Configuration.DefaultGroupName;
        }

        if (QgTheme.BeginCard("##QG_CatalogCard", height: cardHeight))
        {
            ImGui.SetWindowFontScale(_config.UiFontScale);

            var modeBtnH = MathF.Max(28f, ImGui.GetFrameHeight());
            var padX2 = ImGui.GetStyle().FramePadding.X * 2f;
            var npcModeW = ImGui.CalcTextSize("搜 NPC").X + padX2 + 12f;
            var itemModeW = ImGui.CalcTextSize("搜售卖道具").X + padX2 + 12f;

            if (QgTheme.DrawSemanticButton(
                    "搜 NPC##cat_mode_npc",
                    _catalogSearchMode == 0 ? QgTheme.CyanBg : QgTheme.BgCardAlt,
                    QgTheme.CyanHover,
                    _catalogSearchMode == 0 ? QgTheme.CyanBright : QgTheme.BorderCard,
                    new Vector2(npcModeW, modeBtnH)))
            {
                _catalogSearchMode = 0;
            }

            ImGui.SameLine(0, 6f);
            if (QgTheme.DrawSemanticButton(
                    "搜售卖道具##cat_mode_item",
                    _catalogSearchMode == 1 ? QgTheme.CyanBg : QgTheme.BgCardAlt,
                    QgTheme.CyanHover,
                    _catalogSearchMode == 1 ? QgTheme.CyanBright : QgTheme.BorderCard,
                    new Vector2(itemModeW, modeBtnH)))
            {
                _catalogSearchMode = 1;
            }

            ImGui.SameLine(0, 10f);
            var groupComboW = MathF.Max(118f, ImGui.CalcTextSize(_catalogTargetGroup).X + padX2 + 28f);
            var groupLabelW = ImGui.CalcTextSize("加入分组").X + 10f;
            var searchW = MathF.Max(120f, ImGui.GetContentRegionAvail().X - groupComboW - groupLabelW - 12f);
            var hint = _catalogSearchMode == 0
                ? "搜索 NPC 名称 / 称号 / 地图 / ID（支持空格多词）..."
                : "搜索道具名称 / ItemId（查所有售卖该道具的商人）...";
            _ = QgTheme.InputTextWithClear("##CatalogQuery", hint, ref _catalogQuery, 96, searchW);

            ImGui.SameLine(0, 8f);
            ImGui.SetNextItemWidth(groupComboW);
            if (ImGui.BeginCombo("加入分组", _catalogTargetGroup))
            {
                ImGui.SetWindowFontScale(_config.UiFontScale);
                foreach (var g in _config.Groups)
                {
                    var selected = g == _catalogTargetGroup;
                    if (ImGui.Selectable(g, selected))
                    {
                        _catalogTargetGroup = g;
                    }

                    if (selected)
                    {
                        ImGui.SetItemDefaultFocus();
                    }
                }

                ImGui.EndCombo();
            }

            var isQueryBlank = string.IsNullOrWhiteSpace(_catalogQuery);
            var catalogVer = _catalog.Version;
            if (_catalog.IsReady)
            {
                if (isQueryBlank)
                {
                    QgTheme.DrawColoredText(
                        QgTheme.TextDim,
                        $"离线国服数据库：已就绪 {_catalog.NpcCount:N0} 个去重 NPC 点位 · {_catalog.ItemCount:N0} 种商店可购道具");
                }
                else if (_catalogSearchMode == 0)
                {
                    if (_catalogQuery != _lastCachedNpcQuery || catalogVer != _lastCachedNpcVersion)
                    {
                        _cachedNpcResults = _catalog.SearchNpcs(_catalogQuery, 80);
                        _lastCachedNpcQuery = _catalogQuery;
                        _lastCachedNpcVersion = catalogVer;
                    }

                    QgTheme.DrawColoredText(
                        QgTheme.TextDim,
                        $"离线国服数据库：{_catalog.NpcCount:N0} 个 NPC · {_catalog.ItemCount:N0} 种道具  |  当前匹配 {_cachedNpcResults.Count} 条（上限 80 条）");
                }
                else
                {
                    if (_catalogQuery != _lastCachedItemQuery || catalogVer != _lastCachedItemVersion)
                    {
                        _cachedItemResults = _catalog.SearchItems(_catalogQuery, 60);
                        _lastCachedItemQuery = _catalogQuery;
                        _lastCachedItemVersion = catalogVer;
                    }

                    QgTheme.DrawColoredText(
                        QgTheme.TextDim,
                        $"离线国服数据库：{_catalog.NpcCount:N0} 个 NPC · {_catalog.ItemCount:N0} 种道具  |  当前匹配 {_cachedItemResults.Count} 种道具（上限 60 种）");
                }
            }
            else
            {
                QgTheme.DrawColoredText(
                    _catalog.IsBuilding ? QgTheme.Amber : QgTheme.TextDim,
                    _catalog.StatusText);
            }

            var listAvailH = MathF.Max(60f, ImGui.GetContentRegionAvail().Y);
            ImGui.PushStyleColor(ImGuiCol.ChildBg, QgTheme.BgTerminal);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8f);
            if (ImGui.BeginChild("##CatalogResultsChild", new Vector2(0, listAvailH), true))
            {
                ImGui.SetWindowFontScale(_config.UiFontScale);

                if (!_catalog.IsReady)
                {
                    QgTheme.DrawColoredText(
                        QgTheme.Amber,
                        _catalog.IsBuilding
                            ? $"正在后台构建离线游戏数据库索引：{_catalog.StatusText}"
                            : _catalog.StatusText);
                }
                else if (isQueryBlank)
                {
                    ImGui.Spacing();
                    QgTheme.DrawCardTitle(
                        _catalogSearchMode == 0 ? "搜索全游戏 NPC 精确坐标" : "按道具反查全部售卖 / 兑换商人",
                        QgTheme.Cyan);
                    ImGui.Spacing();
                    QgTheme.DrawColoredText(
                        QgTheme.TextMuted,
                        _catalogSearchMode == 0
                            ? "请在上方输入框输入 NPC 名称、头衔或地图名称（支持空格分隔多关键词，如：“田园郡 库洛” 或 “补给官”）。"
                            : "请在上方输入框输入想购买或兑换的道具名称（如：“萨维奈圆葱”、“暗物质”、“探险币”），即可列出所有售卖商人及价格。");
                    ImGui.Spacing();
                    QgTheme.DrawColoredText(
                        QgTheme.TextDim,
                        $"当前离线索引已过滤无效占位数据并智能合并重复分身：共 {_catalog.NpcCount:N0} 个有效 NPC 点位，{_catalog.ItemCount:N0} 种可购/可兑换道具。");
                }
                else if (_catalogSearchMode == 0)
                {
                    DrawCatalogNpcResults();
                }
                else
                {
                    DrawCatalogItemResults();
                }
            }

            ImGui.EndChild();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor();
        }

        QgTheme.EndCard();
    }

    private void DrawCatalogNpcResults()
    {
        if (_cachedNpcResults.Count == 0)
        {
            QgTheme.DrawColoredText(QgTheme.TextDim, "未找到匹配的 NPC，请尝试输入部分名称、称号或地图名。");
            return;
        }

        var frameH = ImGui.GetFrameHeight();
        var padX2 = ImGui.GetStyle().FramePadding.X * 2f;
        var goW = MathF.Max(56f, ImGui.CalcTextSize("前往").X + padX2 + 6f);
        var addW = MathF.Max(68f, ImGui.CalcTextSize("+ 快捷").X + padX2 + 6f);
        var actionsW = goW + addW + 10f;

        if (ImGui.BeginTable("##QG_CatNpcTable", 2, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("npc_info", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("npc_actions", ImGuiTableColumnFlags.WidthFixed, actionsW);

            for (var i = 0; i < _cachedNpcResults.Count; i++)
            {
                var npc = _cachedNpcResults[i];
                ImGui.PushID($"cat_npc_{npc.NpcId}_{npc.TerritoryTypeId}_{i}");
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(npc.Name);

                if (!string.IsNullOrWhiteSpace(npc.Title))
                {
                    ImGui.SameLine(0, 6f);
                    QgTheme.DrawPillBadge(npc.Title, QgTheme.Amber, new Vector4(0.98f, 0.75f, 0.14f, 0.14f), alignHeight: frameH);
                }

                ImGui.SameLine(0, 8f);
                ImGui.AlignTextToFramePadding();
                QgTheme.DrawColoredText(QgTheme.TextMuted, $"{npc.ZoneName} ({npc.MapX:F1}, {npc.MapY:F1})");

                ImGui.TableNextColumn();
                if (QgTheme.DrawSemanticButton(
                        "前往",
                        QgTheme.CyanBg,
                        QgTheme.CyanHover,
                        QgTheme.CyanBorder,
                        new Vector2(goW, frameH)))
                {
                    _engine.StartNavigation(CreateCatalogNpcWaypoint(npc, _catalogTargetGroup, string.Empty));
                }

                ImGui.SameLine(0, 6f);
                var exists = IsNpcAlreadySaved(npc);
                if (QgTheme.DrawSemanticButton(
                        exists ? "已存在" : "+ 快捷",
                        exists ? QgTheme.BgCardAlt : QgTheme.EmeraldBg,
                        exists ? QgTheme.BgCardAlt : QgTheme.EmeraldHover,
                        exists ? QgTheme.BorderSubtle : new Vector4(0.20f, 0.83f, 0.60f, 0.55f),
                        new Vector2(addW, frameH),
                        disabled: exists))
                {
                    AddCatalogNpcToQuickList(npc, string.Empty);
                }

                ImGui.PopID();
            }

            ImGui.EndTable();
        }
    }

    private void DrawCatalogItemResults()
    {
        if (_cachedItemResults.Count == 0)
        {
            QgTheme.DrawColoredText(QgTheme.TextDim, "未找到匹配的商店可购道具，请尝试输入道具名关键字（仅展示 NPC 商店可购或可兑换的道具）。");
            return;
        }

        var frameH = ImGui.GetFrameHeight();
        var padX2 = ImGui.GetStyle().FramePadding.X * 2f;
        var goW = MathF.Max(56f, ImGui.CalcTextSize("前往").X + padX2 + 6f);
        var addW = MathF.Max(68f, ImGui.CalcTextSize("+ 快捷").X + padX2 + 6f);
        var actionsW = goW + addW + 10f;

        for (var idx = 0; idx < _cachedItemResults.Count; idx++)
        {
            var item = _cachedItemResults[idx];
            ImGui.PushID((int)item.ItemId);

            var headerFlags = (_cachedItemResults.Count <= 3 && idx == 0)
                ? ImGuiTreeNodeFlags.DefaultOpen
                : ImGuiTreeNodeFlags.None;
            var open = ImGui.CollapsingHeader($"{item.ItemName}  （共 {item.Vendors.Count} 位商人）###cat_item_{item.ItemId}", headerFlags);
            if (open)
            {
                var allSaved = item.Vendors.All(v => IsNpcAlreadySaved(v.Npc));
                if (QgTheme.DrawSemanticButton(
                        allSaved ? "全部商人已添加" : $"全部加入 [{_catalogTargetGroup}]",
                        allSaved ? QgTheme.BgCardAlt : QgTheme.EmeraldBg,
                        allSaved ? QgTheme.BgCardAlt : QgTheme.EmeraldHover,
                        allSaved ? QgTheme.BorderSubtle : new Vector4(0.20f, 0.83f, 0.60f, 0.55f),
                        new Vector2(0f, frameH),
                        disabled: allSaved))
                {
                    var addedCount = 0;
                    foreach (var offer in item.Vendors)
                    {
                        if (IsNpcAlreadySaved(offer.Npc))
                        {
                            continue;
                        }

                        var note = $"售卖：{item.ItemName} ({offer.PriceText})";
                        _config.Entries.Add(CreateCatalogNpcWaypoint(offer.Npc, _catalogTargetGroup, note));
                        addedCount++;
                    }

                    if (addedCount > 0)
                    {
                        _config.Save();
                        SetFeedback($"已将 [{item.ItemName}] 的 {addedCount} 位商人加入 [{_catalogTargetGroup}]。");
                    }
                }

                if (ImGui.BeginTable($"##QG_ItemVendors_{item.ItemId}", 2, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
                {
                    ImGui.TableSetupColumn("vendor_info", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("vendor_actions", ImGuiTableColumnFlags.WidthFixed, actionsW);

                    for (var vi = 0; vi < item.Vendors.Count; vi++)
                    {
                        var offer = item.Vendors[vi];
                        var npc = offer.Npc;
                        var note = $"售卖：{item.ItemName} ({offer.PriceText})";
                        ImGui.PushID($"v_{npc.NpcId}_{npc.TerritoryTypeId}_{vi}");
                        ImGui.TableNextRow();

                        ImGui.TableNextColumn();
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextUnformatted(npc.Name);

                        if (!string.IsNullOrWhiteSpace(npc.Title))
                        {
                            ImGui.SameLine(0, 6f);
                            QgTheme.DrawPillBadge(npc.Title, QgTheme.Amber, new Vector4(0.98f, 0.75f, 0.14f, 0.14f), alignHeight: frameH);
                        }

                        ImGui.SameLine(0, 8f);
                        ImGui.AlignTextToFramePadding();
                        QgTheme.DrawColoredText(QgTheme.TextMuted, $"{npc.ZoneName} ({npc.MapX:F1}, {npc.MapY:F1})");

                        ImGui.SameLine(0, 8f);
                        QgTheme.DrawPillBadge(offer.PriceText, QgTheme.CyanBright, QgTheme.CyanSoft, alignHeight: frameH);

                        ImGui.TableNextColumn();
                        if (QgTheme.DrawSemanticButton(
                                "前往",
                                QgTheme.CyanBg,
                                QgTheme.CyanHover,
                                QgTheme.CyanBorder,
                                new Vector2(goW, frameH)))
                        {
                            _engine.StartNavigation(CreateCatalogNpcWaypoint(npc, _catalogTargetGroup, note));
                        }

                        ImGui.SameLine(0, 6f);
                        var exists = IsNpcAlreadySaved(npc);
                        if (QgTheme.DrawSemanticButton(
                                exists ? "已存在" : "+ 快捷",
                                exists ? QgTheme.BgCardAlt : QgTheme.EmeraldBg,
                                exists ? QgTheme.BgCardAlt : QgTheme.EmeraldHover,
                                exists ? QgTheme.BorderSubtle : new Vector4(0.20f, 0.83f, 0.60f, 0.55f),
                                new Vector2(addW, frameH),
                                disabled: exists))
                        {
                            AddCatalogNpcToQuickList(npc, note);
                        }

                        ImGui.PopID();
                    }

                    ImGui.EndTable();
                }

                ImGui.Spacing();
            }

            ImGui.PopID();
        }
    }

    private bool IsNpcAlreadySaved(NpcCatalogEntry npc)
    {
        var pos = new Vector3(npc.WorldX, npc.WorldY, npc.WorldZ);
        foreach (var e in _config.Entries)
        {
            if (e.TargetDataId == npc.NpcId &&
                e.TerritoryTypeId == npc.TerritoryTypeId &&
                Vector3.DistanceSquared(new Vector3(e.WorldX, e.WorldY, e.WorldZ), pos) <= 25f)
            {
                return true;
            }
        }

        return false;
    }

    private static WaypointEntry CreateCatalogNpcWaypoint(NpcCatalogEntry npc, string group, string notes) => new()
    {
        Name = npc.Name,
        Group = group,
        TargetType = WaypointTargetType.NpcOrObject,
        TerritoryTypeId = npc.TerritoryTypeId,
        MapId = npc.MapId,
        ZoneName = npc.ZoneName,
        WorldX = npc.WorldX,
        WorldY = npc.WorldY,
        WorldZ = npc.WorldZ,
        MapX = npc.MapX,
        MapY = npc.MapY,
        HasExactWorldY = true,
        TargetDataId = npc.NpcId,
        TargetObjectName = npc.Name,
        AutoInteract = true,
        ShowInQuickBar = true,
        PreferFly = true,
        Notes = notes,
    };

    private void AddCatalogNpcToQuickList(NpcCatalogEntry npc, string notes)
    {
        var entry = CreateCatalogNpcWaypoint(npc, _catalogTargetGroup, notes);
        _config.Entries.Add(entry);
        _config.Save();
        SetFeedback($"已将 [{npc.Name}] ({npc.ZoneName}) 加入分组 [{_catalogTargetGroup}]。");
    }

    private void DrawGroupManagerTab(float cardHeight)
    {
        if (QgTheme.BeginCard("##QG_GroupMgrCard", height: cardHeight))
        {
            ImGui.SetWindowFontScale(_config.UiFontScale);
            QgTheme.DrawCardTitle("自定义分组管理（点击分组卡片展开查看与调度组内坐标）", QgTheme.Indigo);

            var frameH = ImGui.GetFrameHeight();
            var padX2 = ImGui.GetStyle().FramePadding.X * 2f;
            var createBtnW = MathF.Max(92f, ImGui.CalcTextSize("新建分组").X + padX2 + 12f);
            ImGui.SetNextItemWidth(MathF.Min(260f, MathF.Max(140f, ImGui.GetContentRegionAvail().X - createBtnW - 140f)));
            ImGui.InputTextWithHint("##NewGroup", "输入新分组名称...", ref _newGroupName, 32);
            ImGui.SameLine(0, 8f);
            if (QgTheme.DrawSemanticButton("新建分组", QgTheme.CyanBg, QgTheme.CyanHover, QgTheme.CyanBorder, new Vector2(createBtnW, frameH)))
            {
                var g = _newGroupName.Trim();
                if (string.IsNullOrEmpty(g))
                {
                    SetFeedback("分组名不能为空。", isError: true);
                }
                else if (_config.Groups.Contains(g))
                {
                    SetFeedback("该分组已存在。", isError: true);
                }
                else
                {
                    _config.Groups.Add(g);
                    _expandedGroups.Add(g);
                    _config.Save();
                    _newGroupName = string.Empty;
                    SetFeedback($"已新建分组：{g}");
                }
            }

            ImGui.SameLine(0, 10f);
            ImGui.AlignTextToFramePadding();
            QgTheme.DrawColoredText(QgTheme.TextDim, $"共 {_config.Groups.Count} 个分组 · {_config.Entries.Count} 条地点");

            var listAvailH = MathF.Max(60f, ImGui.GetContentRegionAvail().Y);
            ImGui.PushStyleColor(ImGuiCol.ChildBg, QgTheme.BgTerminal);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8f);
            if (ImGui.BeginChild("##QG_GroupListChild", new Vector2(0, listAvailH), true))
            {
                ImGui.SetWindowFontScale(_config.UiFontScale);
                var cardDraw = ImGui.GetWindowDrawList();
                var renameBtnW = MathF.Max(68f, ImGui.CalcTextSize("重命名").X + padX2 + 6f);
                var deleteBtnW = MathF.Max(60f, ImGui.CalcTextSize("删除").X + padX2 + 6f);
                var goBtnW = MathF.Max(56f, ImGui.CalcTextSize("前往").X + padX2 + 4f);
                var editBtnW = MathF.Max(56f, ImGui.CalcTextSize("编辑").X + padX2 + 4f);
                var moveBtnW = MathF.Max(56f, ImGui.CalcTextSize("改组").X + padX2 + 4f);

                int? deleteGroupIdx = null;
                (int Index, string OldName, string NewName)? renameGroupAction = null;

                for (var i = 0; i < _config.Groups.Count; i++)
                {
                    var g = _config.Groups[i];
                    var isExpanded = _expandedGroups.Contains(g);
                    var groupEntries = _config.Entries.Where(e => e.Group == g).ToList();

                    ImGui.PushID($"grp_card_{i}_{g}");
                    var cardStart = ImGui.GetCursorScreenPos();
                    var cardWidth = MathF.Max(160f, ImGui.GetContentRegionAvail().X);
                    const float cardPadX = 10f;
                    const float cardPadY = 8f;

                    cardDraw.ChannelsSplit(2);
                    cardDraw.ChannelsSetCurrent(1);

                    ImGui.SetCursorScreenPos(new Vector2(cardStart.X + cardPadX, cardStart.Y + cardPadY));
                    var headerRowY = cardStart.Y + cardPadY;
                    var rightButtonsW = renameBtnW + deleteBtnW + 6f;
                    var toggleZoneW = MathF.Max(80f, cardWidth - (cardPadX * 2f) - rightButtonsW - 10f);

                    if (ImGui.InvisibleButton("##grp_toggle", new Vector2(toggleZoneW, frameH)))
                    {
                        if (!isExpanded)
                        {
                            _expandedGroups.Add(g);
                            isExpanded = true;
                        }
                        else
                        {
                            _expandedGroups.Remove(g);
                            isExpanded = false;
                        }
                    }

                    var toggleHovered = ImGui.IsItemHovered();
                    var arrowCol = ImGui.ColorConvertFloat4ToU32(isExpanded || toggleHovered ? QgTheme.CyanBright : QgTheme.TextMuted);
                    var arrowCenter = new Vector2(cardStart.X + cardPadX + 6f, headerRowY + (frameH * 0.5f));
                    if (isExpanded)
                    {
                        cardDraw.AddTriangleFilled(
                            new Vector2(arrowCenter.X - 4.5f, arrowCenter.Y - 2.2f),
                            new Vector2(arrowCenter.X + 4.5f, arrowCenter.Y - 2.2f),
                            new Vector2(arrowCenter.X, arrowCenter.Y + 3.4f),
                            arrowCol);
                    }
                    else
                    {
                        cardDraw.AddTriangleFilled(
                            new Vector2(arrowCenter.X - 2.2f, arrowCenter.Y - 4.5f),
                            new Vector2(arrowCenter.X + 3.6f, arrowCenter.Y),
                            new Vector2(arrowCenter.X - 2.2f, arrowCenter.Y + 4.5f),
                            arrowCol);
                    }

                    var titleTextY = headerRowY + ((frameH - ImGui.GetTextLineHeight()) * 0.5f);
                    var titleTextX = cardStart.X + cardPadX + 18f;
                    cardDraw.AddText(
                        new Vector2(titleTextX, titleTextY),
                        ImGui.ColorConvertFloat4ToU32(toggleHovered ? QgTheme.CyanBright : QgTheme.TextPrimary),
                        g);

                    var badgeX = titleTextX + ImGui.CalcTextSize(g).X + 10f;
                    ImGui.SetCursorScreenPos(new Vector2(badgeX, headerRowY));
                    QgTheme.DrawPillBadge($"{groupEntries.Count} 条", QgTheme.CyanBright, QgTheme.CyanSoft, alignHeight: frameH);

                    var rightButtonsX = cardStart.X + cardWidth - cardPadX - rightButtonsW;
                    ImGui.SetCursorScreenPos(new Vector2(rightButtonsX, headerRowY));
                    if (ImGui.Button("重命名", new Vector2(renameBtnW, frameH)))
                    {
                        _renameGroupInput = g;
                        ImGui.OpenPopup("##RenamePopup");
                    }

                    if (ImGui.BeginPopup("##RenamePopup"))
                    {
                        ImGui.SetWindowFontScale(_config.UiFontScale);
                        QgTheme.DrawColoredText(QgTheme.TextMuted, $"重命名分组：{g}");
                        ImGui.SetNextItemWidth(200f);
                        ImGui.InputText("##RenameInput", ref _renameGroupInput, 32);
                        if (QgTheme.DrawSemanticButton("确定", QgTheme.CyanBg, QgTheme.CyanHover, QgTheme.CyanBorder, new Vector2(84f, 0f)))
                        {
                            var next = _renameGroupInput.Trim();
                            if (string.IsNullOrEmpty(next))
                            {
                                SetFeedback("新分组名不能为空。", isError: true);
                            }
                            else if (next != g && _config.Groups.Contains(next))
                            {
                                SetFeedback("该分组名已存在。", isError: true);
                            }
                            else
                            {
                                if (next != g)
                                {
                                    renameGroupAction = (i, g, next);
                                }

                                ImGui.CloseCurrentPopup();
                            }
                        }

                        ImGui.SameLine(0, 6f);
                        if (ImGui.Button("取消", new Vector2(84f, 0f)))
                        {
                            ImGui.CloseCurrentPopup();
                        }

                        ImGui.EndPopup();
                    }

                    ImGui.SameLine(0, 6f);
                    if (QgTheme.DrawSemanticButton(
                            "删除",
                            QgTheme.RoseBg,
                            QgTheme.RoseHover,
                            new Vector4(QgTheme.Rose.X, QgTheme.Rose.Y, QgTheme.Rose.Z, 0.55f),
                            new Vector2(deleteBtnW, frameH),
                            disabled: _config.Groups.Count <= 1))
                    {
                        deleteGroupIdx = i;
                    }

                    var contentBottomY = headerRowY + frameH;

                    if (isExpanded)
                    {
                        var sepY = contentBottomY + 6f;
                        cardDraw.AddLine(
                            new Vector2(cardStart.X + cardPadX, sepY),
                            new Vector2(cardStart.X + cardWidth - cardPadX, sepY),
                            ImGui.ColorConvertFloat4ToU32(QgTheme.BorderSubtle),
                            1f);

                        var entryCurY = sepY + 7f;
                        if (groupEntries.Count == 0)
                        {
                            ImGui.SetCursorScreenPos(new Vector2(cardStart.X + cardPadX + 4f, entryCurY));
                            QgTheme.DrawColoredText(QgTheme.TextDim, "该分组内暂无坐标条目。");
                            contentBottomY = ImGui.GetCursorScreenPos().Y;
                        }
                        else
                        {
                            var entryRightW = editBtnW + moveBtnW + 6f;
                            for (var ei = 0; ei < groupEntries.Count; ei++)
                            {
                                var ge = groupEntries[ei];
                                var isActiveEntry = _engine.ActiveEntry?.Id == ge.Id;
                                ImGui.PushID($"ge_{ge.Id}");

                                var entryRightX = cardStart.X + cardWidth - cardPadX - entryRightW;
                                var leftClipMaxX = MathF.Max(cardStart.X + cardPadX + goBtnW + 16f, entryRightX - 8f);
                                cardDraw.PushClipRect(
                                    new Vector2(cardStart.X + cardPadX, entryCurY - 1f),
                                    new Vector2(leftClipMaxX, entryCurY + frameH + 2f),
                                    true);

                                ImGui.SetCursorScreenPos(new Vector2(cardStart.X + cardPadX, entryCurY));
                                if (QgTheme.DrawSemanticButton(
                                        isActiveEntry ? "前往中" : "前往",
                                        isActiveEntry ? QgTheme.CyanBg : QgTheme.BgCardAlt,
                                        QgTheme.CyanHover,
                                        isActiveEntry ? QgTheme.CyanBright : QgTheme.CyanBorder,
                                        new Vector2(goBtnW, frameH)))
                                {
                                    _engine.StartNavigation(ge);
                                }

                                ImGui.SameLine(0, 8f);
                                ImGui.AlignTextToFramePadding();
                                ImGui.TextUnformatted(ge.Name);

                                var zDisp = ZoneResolver.FormatZoneWithWard(ge.ZoneName, ge.TerritoryTypeId, ge.HousingWard, ge.HousingSubdivision);
                                ImGui.SameLine(0, 6f);
                                ImGui.AlignTextToFramePadding();
                                QgTheme.DrawColoredText(QgTheme.TextMuted, $"{zDisp} ({ge.MapX:F1}, {ge.MapY:F1})");

                                if (ge.TargetType == WaypointTargetType.NpcOrObject)
                                {
                                    ImGui.SameLine(0, 5f);
                                    QgTheme.DrawPillBadge("NPC", QgTheme.Amber, new Vector4(QgTheme.Amber.X, QgTheme.Amber.Y, QgTheme.Amber.Z, 0.14f), alignHeight: frameH);
                                }

                                if (ge.AutoInteract)
                                {
                                    ImGui.SameLine(0, 4f);
                                    QgTheme.DrawPillBadge("交互", QgTheme.Emerald, new Vector4(QgTheme.Emerald.X, QgTheme.Emerald.Y, QgTheme.Emerald.Z, 0.14f), alignHeight: frameH);
                                }

                                if (ge.ShowInQuickBar)
                                {
                                    ImGui.SameLine(0, 4f);
                                    QgTheme.DrawPillBadge("栏", QgTheme.CyanBright, QgTheme.CyanSoft, alignHeight: frameH);
                                }

                                cardDraw.PopClipRect();

                                ImGui.SetCursorScreenPos(new Vector2(entryRightX, entryCurY));
                                if (ImGui.Button("编辑", new Vector2(editBtnW, frameH)))
                                {
                                    OpenEditForEntry(ge);
                                }

                                ImGui.SameLine(0, 6f);
                                if (ImGui.Button("改组", new Vector2(moveBtnW, frameH)))
                                {
                                    ImGui.OpenPopup("##MoveGroupPopup");
                                }

                                if (ImGui.BeginPopup("##MoveGroupPopup"))
                                {
                                    ImGui.SetWindowFontScale(_config.UiFontScale);
                                    QgTheme.DrawColoredText(QgTheme.TextMuted, $"移动 [{ge.Name}] 至：");
                                    ImGui.Separator();
                                    foreach (var targetGrp in _config.Groups)
                                    {
                                        if (ImGui.Selectable(targetGrp, ge.Group == targetGrp) && ge.Group != targetGrp)
                                        {
                                            ge.Group = targetGrp;
                                            _config.Save();
                                            SetFeedback($"已将 [{ge.Name}] 移至 [{targetGrp}]。");
                                        }
                                    }

                                    ImGui.EndPopup();
                                }

                                entryCurY += frameH + 5f;
                                contentBottomY = entryCurY - 5f;
                                ImGui.PopID();
                            }
                        }
                    }

                    var cardEnd = new Vector2(cardStart.X + cardWidth, contentBottomY + cardPadY);

                    cardDraw.ChannelsSetCurrent(0);
                    cardDraw.AddRectFilled(
                        cardStart,
                        cardEnd,
                        ImGui.ColorConvertFloat4ToU32(QgTheme.BgCard),
                        8f);
                    cardDraw.AddRect(
                        cardStart,
                        cardEnd,
                        ImGui.ColorConvertFloat4ToU32(isExpanded ? QgTheme.CyanBorder : QgTheme.BorderCard),
                        8f,
                        ImDrawFlags.None,
                        1f);
                    cardDraw.ChannelsMerge();

                    ImGui.SetCursorScreenPos(new Vector2(cardStart.X, cardEnd.Y + 6f));
                    ImGui.Dummy(Vector2.Zero);
                    ImGui.PopID();
                }

                if (renameGroupAction.HasValue)
                {
                    var (idx, oldName, newName) = renameGroupAction.Value;
                    foreach (var e in _config.Entries.Where(e => e.Group == oldName))
                    {
                        e.Group = newName;
                    }

                    _config.Groups[idx] = newName;
                    if (_selectedGroupFilter == oldName)
                    {
                        _selectedGroupFilter = newName;
                    }

                    if (_catalogTargetGroup == oldName)
                    {
                        _catalogTargetGroup = newName;
                    }

                    if (_manualGroup == oldName)
                    {
                        _manualGroup = newName;
                    }

                    if (_expandedGroups.Remove(oldName))
                    {
                        _expandedGroups.Add(newName);
                    }

                    _config.Save();
                    SetFeedback($"已重命名分组：{oldName} -> {newName}");
                }
                else if (deleteGroupIdx.HasValue && _config.Groups.Count > 1)
                {
                    var idx = deleteGroupIdx.Value;
                    var oldName = _config.Groups[idx];
                    var fallback = _config.Groups.First(x => x != oldName);
                    foreach (var e in _config.Entries.Where(e => e.Group == oldName))
                    {
                        e.Group = fallback;
                    }

                    _config.Groups.RemoveAt(idx);
                    _expandedGroups.Remove(oldName);
                    if (_selectedGroupFilter == oldName)
                    {
                        _selectedGroupFilter = AllGroupsLabel;
                    }

                    if (_catalogTargetGroup == oldName)
                    {
                        _catalogTargetGroup = fallback;
                    }

                    if (_manualGroup == oldName)
                    {
                        _manualGroup = fallback;
                    }

                    _config.Save();
                    SetFeedback($"已删除分组 [{oldName}]，原有条目已移至 [{fallback}]。");
                }
            }

            ImGui.EndChild();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor();
        }

        QgTheme.EndCard();
    }

    private void DrawSettingsTab(float cardHeight)
    {
        if (QgTheme.BeginCard("##QG_SettingsCard", height: cardHeight, scrollable: true))
        {
            ImGui.SetWindowFontScale(_config.UiFontScale);
            var changed = false;

            if (ImGui.CollapsingHeader("导航与寻路引擎参数", ImGuiTreeNodeFlags.DefaultOpen))
            {
                var mountDist = _config.MountDistanceThreshold;
                ImGui.SetNextItemWidth(220);
                if (ImGui.SliderFloat("自动上坐骑距离阈值 (m)", ref mountDist, 5f, 120f, "%.0f"))
                {
                    _config.MountDistanceThreshold = mountDist;
                    changed = true;
                }

                var interactDist = _config.InteractDistance;
                ImGui.SetNextItemWidth(220);
                if (ImGui.SliderFloat("NPC/物体交互距离 (m)", ref interactDist, 1.5f, 8.0f, "%.1f"))
                {
                    _config.InteractDistance = interactDist;
                    changed = true;
                }

                var autoDismount = _config.AutoDismountOnArrival;
                if (ImGui.Checkbox("到达目标后自动下坐骑", ref autoDismount))
                {
                    _config.AutoDismountOnArrival = autoDismount;
                    changed = true;
                }

                var currentModeIdx = _config.ManualControlMode == ManualControlBehavior.PauseAndResume ? 1 : 0;
                ImGui.SetNextItemWidth(260);
                if (ImGui.BeginCombo("手动操控角色时", ManualControlModeLabels[currentModeIdx]))
                {
                    ImGui.SetWindowFontScale(_config.UiFontScale);
                    for (var mi = 0; mi < ManualControlModeLabels.Length; mi++)
                    {
                        var selected = mi == currentModeIdx;
                        if (ImGui.Selectable(ManualControlModeLabels[mi], selected) && !selected)
                        {
                            _config.ManualControlMode = (ManualControlBehavior)mi;
                            _config.Save();
                        }

                        if (selected)
                        {
                            ImGui.SetItemDefaultFocus();
                        }
                    }

                    ImGui.EndCombo();
                }

                var backendIdx = Math.Clamp((int)_config.NavBackend, 0, NavBackendLabels.Length - 1);
                ImGui.SetNextItemWidth(260);
                if (ImGui.BeginCombo("寻路引擎", NavBackendLabels[backendIdx]))
                {
                    ImGui.SetWindowFontScale(_config.UiFontScale);
                    for (var bi = 0; bi < NavBackendLabels.Length; bi++)
                    {
                        var selected = bi == backendIdx;
                        if (ImGui.Selectable(NavBackendLabels[bi], selected) && !selected)
                        {
                            _nav.Stop();
                            _config.NavBackend = (NavBackendKind)bi;
                            _config.Save();
                        }

                        if (selected)
                        {
                            ImGui.SetItemDefaultFocus();
                        }
                    }

                    ImGui.EndCombo();
                }

                QgTheme.DrawColoredText(
                    QgTheme.TextDim,
                    $"当前检测到：vnavmesh ({(_cachedVnavOk ? "已加载" : "未加载")}) · Navex ({(_cachedNavexOk ? "已加载" : "未加载")})");
                ImGui.Spacing();
            }

            if (ImGui.CollapsingHeader("我的房屋快捷传送（仅住宅区生效）"))
            {
                var enableEstateShortcut = _config.EnableEstateShortcut;
                if (ImGui.Checkbox("目标在自家房屋附近时直传对应房屋", ref enableEstateShortcut))
                {
                    _config.EnableEstateShortcut = enableEstateShortcut;
                    changed = true;
                }

                var autoSyncLottery = _config.AutoSyncLotteryOnLogin;
                if (ImGui.Checkbox("登录角色后自动同步抽选房屋", ref autoSyncLottery))
                {
                    _config.AutoSyncLotteryOnLogin = autoSyncLottery;
                    changed = true;
                }

                var estateMaxDist = _config.EstateShortcutMaxDistance;
                ImGui.SetNextItemWidth(220);
                if (ImGui.SliderFloat("房屋直传最大距离 (m)", ref estateMaxDist, 20f, 400f, "%.0f"))
                {
                    _config.EstateShortcutMaxDistance = Math.Clamp(estateMaxDist, 20f, 400f);
                    changed = true;
                }

                if (QgTheme.DrawSemanticButton(
                        "自动识别我的房屋",
                        QgTheme.CyanBg,
                        QgTheme.CyanHover,
                        QgTheme.CyanBorder,
                        new Vector2(0f, 0f)))
                {
                    var syncedCount = _resolver.SyncOwnedEstatesFromGame(_config, _lifestream);
                    if (syncedCount > 0)
                    {
                        var withPosCount = _config.SavedEstates.Count(static e => e.HasWorldPosition);
                        SetFeedback($"已识别 {syncedCount} 处自有房屋（其中 {withPosCount} 处已就绪门口坐标）。");
                    }
                    else
                    {
                        SetFeedback("传送列表中未检测到住宅区自有房屋（请确认角色已登录并拥有房屋）。", isError: true);
                    }
                }

                var canRecordHere = _interaction.IsPlayerAvailable() &&
                                    ZoneResolver.IsResidentialTerritory(_interaction.GetCurrentTerritoryId());
                ImGui.BeginDisabled(!canRecordHere);
                if (ImGui.Button("记此处为个人房"))
                {
                    RecordCurrentPositionAsEstate(EstateKind.Personal);
                }

                ImGui.SameLine(0, 6f);
                if (ImGui.Button("记此处为部队房"))
                {
                    RecordCurrentPositionAsEstate(EstateKind.FreeCompany);
                }

                ImGui.SameLine(0, 6f);
                if (ImGui.Button("记此处为公寓"))
                {
                    RecordCurrentPositionAsEstate(EstateKind.Apartment);
                }

                ImGui.SameLine(0, 6f);
                if (ImGui.Button("记此处为共享房"))
                {
                    RecordCurrentPositionAsEstate(EstateKind.Shared);
                }

                ImGui.EndDisabled();

                if (!canRecordHere)
                {
                    QgTheme.DrawColoredText(QgTheme.TextDim, "提示：进入住宅区站在自家院门或公寓大厅外，可点击上方按钮精确记录房屋落地坐标。");
                }

                if (_config.SavedEstates.Count == 0)
                {
                    QgTheme.DrawColoredText(QgTheme.TextDim, "暂未保存自有房屋锚点。");
                }
                else if (ImGui.BeginTable("##QG_SavedEstatesTable", 4, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
                {
                    ImGui.TableSetupColumn("房屋标签", ImGuiTableColumnFlags.WidthStretch, 2.2f);
                    ImGui.TableSetupColumn("地图与小区", ImGuiTableColumnFlags.WidthStretch, 1.8f);
                    ImGui.TableSetupColumn("坐标状态", ImGuiTableColumnFlags.WidthStretch, 1.3f);
                    ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, 68f);
                    ImGui.TableHeadersRow();

                    for (var ei = 0; ei < _config.SavedEstates.Count; ei++)
                    {
                        var estate = _config.SavedEstates[ei];
                        ImGui.PushID(estate.Id);
                        ImGui.TableNextRow();

                        ImGui.TableNextColumn();
                        ImGui.AlignTextToFramePadding();
                        var estateLabel = string.IsNullOrWhiteSpace(estate.Label)
                            ? ZoneResolver.GetEstateKindLabel(estate.Kind)
                            : estate.Label;
                        ImGui.TextUnformatted(estateLabel);

                        ImGui.TableNextColumn();
                        ImGui.AlignTextToFramePadding();
                        var zName = _resolver.GetZoneName(estate.TerritoryTypeId);
                        var wardDisplay = ZoneResolver.FormatZoneWithWard(zName, estate.TerritoryTypeId, estate.HousingWard, estate.HousingSubdivision);
                        var plotSuffix = estate.Plot > 0 ? $" {estate.Plot}号" : string.Empty;
                        QgTheme.DrawColoredText(QgTheme.TextMuted, $"{wardDisplay}{plotSuffix}");

                        ImGui.TableNextColumn();
                        ImGui.AlignTextToFramePadding();
                        if (!estate.HasWorldPosition)
                        {
                            QgTheme.DrawColoredText(QgTheme.Amber, "未记录坐标");
                        }
                        else if (estate.AetheryteId == 0)
                        {
                            QgTheme.DrawColoredText(QgTheme.Amber, $"({estate.MapX:F1}, {estate.MapY:F1}) 待绑水晶");
                        }
                        else
                        {
                            QgTheme.DrawColoredText(QgTheme.Emerald, $"({estate.MapX:F1}, {estate.MapY:F1})");
                        }

                        ImGui.TableNextColumn();
                        if (QgTheme.DrawSemanticButton(
                                "删除",
                                QgTheme.RoseBg,
                                QgTheme.RoseHover,
                                new Vector4(0.98f, 0.44f, 0.52f, 0.55f),
                                new Vector2(-1f, 0f)))
                        {
                            _config.SavedEstates.RemoveAt(ei);
                            _config.Save();
                            SetFeedback($"已移除房屋锚点：{estateLabel}");
                            ImGui.PopID();
                            break;
                        }

                        ImGui.PopID();
                    }

                    ImGui.EndTable();
                }

                ImGui.Spacing();
            }

            if (ImGui.CollapsingHeader("悬浮快捷栏设置（/qgbar）"))
            {
                var showBar = _config.ShowQuickBar;
                if (ImGui.Checkbox("显示悬浮快捷小栏", ref showBar))
                {
                    _config.ShowQuickBar = showBar;
                    changed = true;
                }

                var lockBar = _config.LockQuickBar;
                if (ImGui.Checkbox("锁定悬浮栏位置与大小", ref lockBar))
                {
                    _config.LockQuickBar = lockBar;
                    changed = true;
                }

                var showTabs = _config.QuickBarShowGroupTabs;
                if (ImGui.Checkbox("悬浮栏顶部显示分组切换胶囊", ref showTabs))
                {
                    _config.QuickBarShowGroupTabs = showTabs;
                    changed = true;
                }

                var hideInCombat = _config.CloseQuickBarInCombat;
                if (ImGui.Checkbox("战斗中自动隐藏悬浮栏", ref hideInCombat))
                {
                    _config.CloseQuickBarInCombat = hideInCombat;
                    changed = true;
                }

                var cols = _config.QuickBarColumns;
                ImGui.SetNextItemWidth(220);
                if (ImGui.SliderInt("每行按钮列数", ref cols, 1, 8))
                {
                    _config.QuickBarColumns = cols;
                    changed = true;
                }

                var alpha = _config.QuickBarAlpha;
                ImGui.SetNextItemWidth(220);
                if (ImGui.SliderFloat("背景透明度", ref alpha, 0.25f, 1.0f, "%.2f"))
                {
                    _config.QuickBarAlpha = alpha;
                    changed = true;
                }

                var fontScale = _config.UiFontScale;
                ImGui.SetNextItemWidth(220);
                if (ImGui.SliderFloat("UI 文字大小", ref fontScale, 0.75f, 1.80f, "%.2fx"))
                {
                    _config.UiFontScale = Math.Clamp(fontScale, 0.75f, 1.80f);
                    changed = true;
                }

                ImGui.Spacing();
            }

            if (changed)
            {
                _config.Save();
            }

            if (ImGui.CollapsingHeader("剪贴板备份迁移"))
            {
                if (ImGui.Button("导出全部地点到剪贴板"))
                {
                    try
                    {
                        var json = JsonSerializer.Serialize(_config.Entries, new JsonSerializerOptions { WriteIndented = true });
                        ImGui.SetClipboardText(json);
                        SetFeedback($"已导出 {_config.Entries.Count} 条快捷地点到剪贴板。");
                    }
                    catch (Exception ex)
                    {
                        SetFeedback($"导出失败：{ex.Message}", isError: true);
                    }
                }

                ImGui.SameLine();
                if (ImGui.Button("从剪贴板导入（追加）"))
                {
                    try
                    {
                        var raw = ImGui.GetClipboardText();
                        var imported = JsonSerializer.Deserialize<List<WaypointEntry>>(raw);
                        if (imported == null || imported.Count == 0)
                        {
                            SetFeedback("剪贴板中未找到有效快捷地点数据。", isError: true);
                        }
                        else
                        {
                            var added = 0;
                            var skipped = 0;
                            foreach (var item in imported)
                            {
                                if (item == null || item.TerritoryTypeId == 0)
                                {
                                    skipped++;
                                    continue;
                                }

                                item.Id = Guid.NewGuid().ToString("N");
                                item.Group = string.IsNullOrWhiteSpace(item.Group) ? _config.Groups[0] : item.Group.Trim();
                                if (!_config.Groups.Contains(item.Group))
                                {
                                    _config.Groups.Add(item.Group);
                                }

                                item.ZoneName = string.IsNullOrWhiteSpace(item.ZoneName)
                                    ? _resolver.GetZoneName(item.TerritoryTypeId)
                                    : item.ZoneName.Trim();
                                item.Name = string.IsNullOrWhiteSpace(item.Name)
                                    ? $"{item.ZoneName} ({item.MapX:F1}, {item.MapY:F1})"
                                    : item.Name.Trim();
                                item.TargetObjectName = item.TargetObjectName?.Trim() ?? string.Empty;
                                item.Notes = item.Notes?.Trim() ?? string.Empty;

                                _config.Entries.Add(item);
                                added++;
                            }

                            if (added > 0)
                            {
                                _config.Save();
                                SetFeedback(skipped > 0
                                    ? $"已导入 {added} 条快捷地点（忽略 {skipped} 条无效数据）。"
                                    : $"已导入 {added} 条快捷地点。");
                            }
                            else
                            {
                                SetFeedback($"剪贴板中未找到有效快捷地点（忽略 {skipped} 条无效数据）。", isError: true);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        SetFeedback($"导入失败：{ex.Message}", isError: true);
                    }
                }
            }
        }

        QgTheme.EndCard();
    }

    private void DrawLogSplitter(float maxLogH)
    {
        ImGui.InvisibleButton("##QG_LogSplitter", new Vector2(-1f, 8f));
        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();

        if (hovered || active)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNs);
        }

        if (active)
        {
            _splitterDragging = true;
            var deltaY = ImGui.GetIO().MouseDelta.Y;
            if (MathF.Abs(deltaY) > 0.001f)
            {
                _config.LogPanelHeight = Math.Clamp(_config.LogPanelHeight - deltaY, 85f, maxLogH);
            }
        }
        else if (_splitterDragging)
        {
            _splitterDragging = false;
            _config.Save();
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            _config.Save();
        }

        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var center = (min + max) * 0.5f;
        var halfW = (hovered || active) ? 34f : 22f;
        var halfH = (hovered || active) ? 1.8f : 1.2f;
        var pillColor = active
            ? QgTheme.CyanBright
            : hovered
                ? QgTheme.Cyan
                : QgTheme.BorderCard;
        ImGui.GetWindowDrawList().AddRectFilled(
            new Vector2(center.X - halfW, center.Y - halfH),
            new Vector2(center.X + halfW, center.Y + halfH),
            ImGui.ColorConvertFloat4ToU32(pillColor),
            99f);
    }

    private void DrawLogsCard(float logH)
    {
        if (QgTheme.BeginCard("##QG_LogsCard", height: logH))
        {
            ImGui.SetWindowFontScale(_config.UiFontScale);
            QgTheme.DrawCardTitle("运行日志", QgTheme.Cyan, alignToFrame: true);
            var clearBtnW = ImGui.CalcTextSize("清空").X + ImGui.GetStyle().FramePadding.X * 2f + 2f;
            var clearBtnH = ImGui.GetFrameHeight();
            ImGui.SameLine(MathF.Max(100f, ImGui.GetWindowContentRegionMax().X - clearBtnW));
            if (ImGui.Button("清空##QG_ClearLogs", new Vector2(clearBtnW, clearBtnH)))
            {
                _engine.ClearLogs();
            }

            ImGui.PushStyleColor(ImGuiCol.ChildBg, QgTheme.BgTerminal);
            ImGui.PushStyleColor(ImGuiCol.Border, QgTheme.BorderSubtle);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 7f);
            var innerH = MathF.Max(40f, ImGui.GetContentRegionAvail().Y);
            if (ImGui.BeginChild("##QuickGotoLogs", new Vector2(0, innerH), true))
            {
                ImGui.SetWindowFontScale(_config.UiFontScale);
                foreach (var line in _engine.GetLogsSnapshot())
                {
                    var col = line.Contains("失败") || line.Contains("异常") || line.Contains("超时")
                        ? QgTheme.Rose
                        : line.Contains("到达") || line.Contains("完成") || line.Contains("抵达")
                            ? QgTheme.Emerald
                            : QgTheme.TextPrimary;
                    QgTheme.DrawColoredText(col, line);
                }

                if (ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 10f)
                {
                    ImGui.SetScrollHereY(1.0f);
                }
            }

            ImGui.EndChild();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor(2);
        }

        QgTheme.EndCard();
    }

    private void DrawEditModal()
    {
        if (_openEditPopupPending)
        {
            ImGui.OpenPopup("编辑快捷地点###EditWaypointModal");
            _openEditPopupPending = false;
        }

        var open = true;
        if (!ImGui.BeginPopupModal("编辑快捷地点###EditWaypointModal", ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            return;
        }

        if (_editingEntry == null)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        ImGui.SetWindowFontScale(_config.UiFontScale);

        var name = _editingEntry.Name;
        ImGui.SetNextItemWidth(280);
        if (ImGui.InputText("名称", ref name, 64))
        {
            _editingEntry.Name = name;
        }

        var grp = _editingEntry.Group;
        ImGui.SetNextItemWidth(200);
        if (ImGui.BeginCombo("分组", grp))
        {
            ImGui.SetWindowFontScale(_config.UiFontScale);
            foreach (var g in _config.Groups)
            {
                if (ImGui.Selectable(g, g == grp))
                {
                    _editingEntry.Group = g;
                }
            }

            ImGui.EndCombo();
        }

        if (ZoneResolver.IsResidentialTerritory(_editingEntry.TerritoryTypeId))
        {
            var editWard = _editingEntry.HousingWard;
            ImGui.SetNextItemWidth(120f);
            if (ImGui.InputInt("小区号 (0=不限, 1-30)", ref editWard))
            {
                _editingEntry.HousingWard = Math.Clamp(editWard, 0, 30);
                if (_editingEntry.HousingWard == 0)
                {
                    _editingEntry.HousingSubdivision = false;
                }
            }

            ImGui.SameLine();
            ImGui.BeginDisabled(_editingEntry.HousingWard <= 0);
            var editSubdiv = _editingEntry.HousingSubdivision;
            if (ImGui.Checkbox("扩展区##EditSubdiv", ref editSubdiv))
            {
                _editingEntry.HousingSubdivision = editSubdiv;
            }

            ImGui.EndDisabled();
        }

        var autoInteract = _editingEntry.AutoInteract;
        if (ImGui.Checkbox("到达后自动交互目标 NPC/物体", ref autoInteract))
        {
            _editingEntry.AutoInteract = autoInteract;
        }

        var showBar = _editingEntry.ShowInQuickBar;
        if (ImGui.Checkbox("显示在悬浮快捷小栏", ref showBar))
        {
            _editingEntry.ShowInQuickBar = showBar;
        }

        var preferFly = _editingEntry.PreferFly;
        if (ImGui.Checkbox("远距离优先召唤坐骑飞行", ref preferFly))
        {
            _editingEntry.PreferFly = preferFly;
        }

        var objName = _editingEntry.TargetObjectName;
        ImGui.SetNextItemWidth(280);
        if (ImGui.InputText("目标物体名（可选）", ref objName, 64))
        {
            _editingEntry.TargetObjectName = objName;
        }

        var editX = _editingEntry.MapX;
        var editY = _editingEntry.MapY;
        var coordsChanged = false;
        ImGui.SetNextItemWidth(110);
        if (ImGui.InputFloat("X##EditX", ref editX, 0f, 0f, "%.1f"))
        {
            _editingEntry.MapX = Math.Clamp(editX, 1.0f, 42.0f);
            coordsChanged = true;
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(110);
        if (ImGui.InputFloat("Y##EditY", ref editY, 0f, 0f, "%.1f"))
        {
            _editingEntry.MapY = Math.Clamp(editY, 1.0f, 42.0f);
            coordsChanged = true;
        }

        if (coordsChanged)
        {
            var (wx, wz) = _resolver.MapToWorldCoords(_editingEntry.TerritoryTypeId, _editingEntry.MapX, _editingEntry.MapY);
            _editingEntry.WorldX = wx;
            _editingEntry.WorldZ = wz;
            _editingEntry.HasExactWorldY = false;
        }

        var notes = _editingEntry.Notes;
        ImGui.SetNextItemWidth(280);
        if (ImGui.InputText("备注", ref notes, 128))
        {
            _editingEntry.Notes = notes;
        }

        var editZoneLabel = ZoneResolver.FormatZoneWithWard(
            _editingEntry.ZoneName,
            _editingEntry.TerritoryTypeId,
            _editingEntry.HousingWard,
            _editingEntry.HousingSubdivision);
        QgTheme.DrawColoredText(QgTheme.TextDim, $"地图：{editZoneLabel}  坐标：({_editingEntry.MapX:F1}, {_editingEntry.MapY:F1})  BaseId：{_editingEntry.TargetDataId}");
        ImGui.Separator();

        if (QgTheme.DrawSemanticButton("保存", QgTheme.CyanBg, QgTheme.CyanHover, QgTheme.CyanBorder, new Vector2(96, 0)))
        {
            var idx = _config.Entries.FindIndex(e => e.Id == _editingEntry.Id);
            if (idx >= 0)
            {
                _config.Entries[idx] = _editingEntry.Clone();
                _config.Save();
                SetFeedback($"已更新：{_editingEntry.Name}");
            }

            _editingEntry = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button("取消", new Vector2(96, 0)))
        {
            _editingEntry = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private static readonly (uint TerritoryId, string Label)[] ResidentialDistricts =
    [
        (339, "海雾村"),
        (340, "薰衣草苗圃"),
        (341, "高脚孤丘"),
        (641, "白银乡"),
        (979, "穹顶皓天"),
    ];

    private void DrawLotterySetupModal()
    {
        if (_openLotteryPopupPending)
        {
            ImGui.OpenPopup("设置正在抽选的房屋###QG_LotteryModal");
            _openLotteryPopupPending = false;
        }

        var open = true;
        if (!ImGui.BeginPopupModal("设置正在抽选的房屋###QG_LotteryModal", ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            return;
        }

        ImGui.SetWindowFontScale(_config.UiFontScale);

        var currentDistLabel = ResidentialDistricts.FirstOrDefault(d => d.TerritoryId == _lotTerritoryId).Label ?? "海雾村";
        ImGui.SetNextItemWidth(220f);
        if (ImGui.BeginCombo("住宅区##LotDist", currentDistLabel))
        {
            ImGui.SetWindowFontScale(_config.UiFontScale);
            foreach (var (terrId, label) in ResidentialDistricts)
            {
                if (ImGui.Selectable(label, _lotTerritoryId == terrId))
                {
                    _lotTerritoryId = terrId;
                }
            }

            ImGui.EndCombo();
        }

        ImGui.SetNextItemWidth(130f);
        if (ImGui.InputInt("小区号 (1-30)##LotWard", ref _lotWard))
        {
            _lotWard = Math.Clamp(_lotWard, 1, 30);
        }

        var isSub = _lotSubdivision;
        if (QgTheme.DrawSemanticButton(
                "主区 (1-30号)##LotMainDiv",
                !isSub ? QgTheme.CyanBg : QgTheme.BgCardAlt,
                QgTheme.CyanHover,
                !isSub ? QgTheme.CyanBright : QgTheme.BorderCard,
                new Vector2(128f, 0f)))
        {
            _lotSubdivision = false;
            if (_lotPlot is >= 31 and <= 60)
            {
                _lotPlot -= 30;
            }
        }

        ImGui.SameLine(0, 8f);
        if (QgTheme.DrawSemanticButton(
                "扩建区 (31-60号)##LotSubDiv",
                isSub ? QgTheme.CyanBg : QgTheme.BgCardAlt,
                QgTheme.CyanHover,
                isSub ? QgTheme.CyanBright : QgTheme.BorderCard,
                new Vector2(138f, 0f)))
        {
            _lotSubdivision = true;
            if (_lotPlot is >= 1 and <= 30)
            {
                _lotPlot += 30;
            }
        }

        ImGui.SetNextItemWidth(130f);
        if (ImGui.InputInt("房号 (0=仅到该区水晶, 1-60)##LotPlot", ref _lotPlot))
        {
            _lotPlot = Math.Clamp(_lotPlot, 0, 60);
            if (_lotPlot > 0)
            {
                _lotSubdivision = _lotPlot > 30;
            }
        }

        DrawLotterySetupModalFooter();
        ImGui.EndPopup();
    }

    private void DrawLotterySetupModalFooter()
    {
        ImGui.BeginDisabled(_lotPlot <= 0);
        ImGui.Checkbox("到达后自动交互门牌##LotAutoInteract", ref _lotAutoInteract);
        ImGui.EndDisabled();

        var autoSyncLogin = _config.AutoSyncLotteryOnLogin;
        if (ImGui.Checkbox("登录角色后自动同步抽选房屋##LotAutoSyncLogin", ref autoSyncLogin))
        {
            _config.AutoSyncLotteryOnLogin = autoSyncLogin;
            _config.Save();
        }

        if (ImGui.Button("自动读取抽选房屋##LotReadUi"))
        {
            SetFeedback("正在自动读取抽选房屋...");
            _ = _engine.StartAutoLotteryProbe(autoNavigateOnFound: false, (msg, isErr) =>
            {
                SetFeedback(msg, isErr);
                if (!isErr && _config.ActiveLotteryPlot is { IsConfigured: true } updated)
                {
                    SyncLotteryModalFieldsFromSaved(updated);
                }
            });
        }

        ImGui.SameLine(0, 6f);
        if (ImGui.Button("读取当前所在小区##LotReadCurr"))
        {
            var currTerr = _interaction.GetCurrentTerritoryId();
            var currWard = ZoneResolver.IsResidentialTerritory(currTerr) ? _interaction.GetCurrentHousingWard() : 0;
            if (currWard > 0)
            {
                _lotTerritoryId = currTerr;
                _lotWard = currWard;
                _lotSubdivision = _interaction.IsInHousingSubdivision();
                if (_lotPlot > 0)
                {
                    if (_lotSubdivision && _lotPlot <= 30)
                    {
                        _lotPlot += 30;
                    }
                    else if (!_lotSubdivision && _lotPlot > 30)
                    {
                        _lotPlot -= 30;
                    }
                }
            }
            else
            {
                SetFeedback("当前不在住宅区小区内。", isError: true);
            }
        }

        var preview = new SavedLotteryPlot
        {
            TerritoryTypeId = _lotTerritoryId,
            Ward = Math.Clamp(_lotWard, 1, 30),
            Plot = Math.Clamp(_lotPlot, 0, 60),
            Subdivision = _lotPlot > 0 ? _lotPlot > 30 : _lotSubdivision,
            SizeLabel = _lotSizeLabel,
        };
        QgTheme.DrawColoredText(QgTheme.Amber, $"预览：{_resolver.FormatLotteryPlotLabel(preview)}");
        if (!string.IsNullOrWhiteSpace(_lotTicketNumber) || !string.IsNullOrWhiteSpace(_lotUsageLabel))
        {
            var extra = string.Join("  ·  ", new[]
            {
                string.IsNullOrWhiteSpace(_lotTicketNumber) ? null : $"号码凭证：{_lotTicketNumber}",
                string.IsNullOrWhiteSpace(_lotUsageLabel) ? null : $"土地用途：{_lotUsageLabel}",
            }.Where(static s => s != null));
            QgTheme.DrawColoredText(QgTheme.TextMuted, extra);
        }

        ImGui.Separator();
        if (QgTheme.DrawSemanticButton("保存并立即前往##LotSaveGo", QgTheme.CyanBg, QgTheme.CyanHover, QgTheme.CyanBorder, new Vector2(128f, 0f)))
        {
            SaveLotteryModalSelection();
            var ok = _engine.TryNavigateToLotteryPlot(out var msg);
            SetFeedback(msg, isError: !ok);
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine(0, 6f);
        if (ImGui.Button("仅保存##LotSave", new Vector2(76f, 0f)))
        {
            SaveLotteryModalSelection();
            ImGui.CloseCurrentPopup();
        }

        if (_config.ActiveLotteryPlot is { IsConfigured: true })
        {
            ImGui.SameLine(0, 6f);
            if (QgTheme.DrawSemanticButton("清除记录##LotClear", QgTheme.RoseBg, QgTheme.RoseHover, QgTheme.Rose, new Vector2(84f, 0f)))
            {
                _config.ActiveLotteryPlot = null;
                _config.Save();
                SetFeedback("已清除抽选房屋记录。");
                ImGui.CloseCurrentPopup();
            }
        }

        ImGui.SameLine(0, 6f);
        if (ImGui.Button("取消##LotCancel", new Vector2(70f, 0f)))
        {
            ImGui.CloseCurrentPopup();
        }
    }

    private void SyncLotteryModalFieldsFromSaved(SavedLotteryPlot lot)
    {
        _lotTerritoryId = lot.TerritoryTypeId;
        _lotWard = lot.Ward;
        _lotPlot = lot.Plot;
        _lotSubdivision = lot.Plot > 0 ? lot.Plot > 30 : lot.Subdivision;
        _lotAutoInteract = lot.AutoInteractPlacard;
        _lotSizeLabel = lot.SizeLabel;
        _lotTicketNumber = lot.TicketNumber;
        _lotUsageLabel = lot.UsageLabel;
    }

    private void SaveLotteryModalSelection()
    {
        var ward = Math.Clamp(_lotWard, 1, 30);
        var plot = Math.Clamp(_lotPlot, 0, 60);
        var subdivision = plot > 0 ? plot > 30 : _lotSubdivision;
        var saved = new SavedLotteryPlot
        {
            TerritoryTypeId = _lotTerritoryId,
            Ward = ward,
            Plot = plot,
            Subdivision = subdivision,
            SizeLabel = _lotSizeLabel,
            TicketNumber = _lotTicketNumber,
            UsageLabel = _lotUsageLabel,
            AutoInteractPlacard = _lotAutoInteract,
        };

        if (plot is >= 1 and <= 60)
        {
            var entrance = _lifestream.GetPlotEntrance(_lotTerritoryId, plot - 1);
            if (entrance.HasValue)
            {
                var pos = entrance.Value;
                var (mapX, mapY) = _resolver.WorldToMapCoords(_lotTerritoryId, pos.X, pos.Z);
                saved.WorldX = pos.X;
                saved.WorldY = pos.Y;
                saved.WorldZ = pos.Z;
                saved.MapX = mapX;
                saved.MapY = mapY;
                saved.HasWorldPosition = true;
            }
        }

        _config.ActiveLotteryPlot = saved;
        _config.Save();
        SetFeedback($"已保存抽选房屋：{_resolver.FormatLotteryPlotLabel(saved)}");
    }

    private void RecordCurrentPositionAsEstate(EstateKind kind)
    {
        if (!_interaction.IsPlayerAvailable())
        {
            SetFeedback("当前角色尚未加载完成。", isError: true);
            return;
        }

        var terr = _interaction.GetCurrentTerritoryId();
        if (!ZoneResolver.IsResidentialTerritory(terr))
        {
            SetFeedback("当前不在住宅区地图，无法记录房屋坐标。", isError: true);
            return;
        }

        var pos = _interaction.GetPlayerPosition();
        var ward = _interaction.GetCurrentHousingWard();
        var sub = ward > 0 && _interaction.IsInHousingSubdivision();
        var (mapX, mapY) = _resolver.WorldToMapCoords(terr, pos.X, pos.Z);
        var matched = _resolver.TryFindOwnedEstateTeleportMatch(terr, ward, sub, kind, out var aeId, out var subIdx);

        SavedEstateAnchor? anchor = null;
        if (matched && aeId != 0)
        {
            anchor = _config.SavedEstates.FirstOrDefault(
                e => e.AetheryteId == aeId && e.SubIndex == subIdx && e.Kind == kind);
        }

        anchor ??= _config.SavedEstates.FirstOrDefault(
            e => e.Kind == kind &&
                 e.TerritoryTypeId == terr &&
                 (ward <= 0 || e.HousingWard == 0 || e.HousingWard == ward));

        if (anchor == null)
        {
            anchor = new SavedEstateAnchor
            {
                Kind = kind,
                TerritoryTypeId = terr,
                HousingWard = ward,
                HousingSubdivision = sub,
            };
            _config.SavedEstates.Add(anchor);
        }
        else
        {
            anchor.Kind = kind;
            anchor.TerritoryTypeId = terr;
            anchor.HousingWard = ward;
            anchor.HousingSubdivision = sub;
        }

        if (matched && aeId != 0)
        {
            anchor.AetheryteId = aeId;
            anchor.SubIndex = subIdx;
        }

        anchor.WorldX = pos.X;
        anchor.WorldY = pos.Y;
        anchor.WorldZ = pos.Z;
        anchor.MapX = mapX;
        anchor.MapY = mapY;
        anchor.HasWorldPosition = true;
        anchor.Label = _resolver.BuildEstateLabel(kind, terr, ward, sub, anchor.Plot);

        _config.Save();

        if (anchor.AetheryteId != 0)
        {
            SetFeedback($"已记录{ZoneResolver.GetEstateKindLabel(kind)}坐标：{anchor.Label} ({mapX:F1}, {mapY:F1})");
        }
        else
        {
            SetFeedback($"已记录{ZoneResolver.GetEstateKindLabel(kind)}位置 ({mapX:F1}, {mapY:F1})，但未匹配到自有房屋传送水晶（可点击“自动识别我的房屋”同步）。", isError: true);
        }
    }

    private static string BuildVersionTag()
    {
        var ver = typeof(Plugin).Assembly.GetName().Version;
        return ver != null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "v0.0.0";
    }
}
