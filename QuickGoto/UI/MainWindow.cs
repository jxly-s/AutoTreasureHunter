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

    private readonly Configuration _config;
    private readonly ZoneResolver _resolver;
    private readonly VnavmeshIpc _vnavmesh;
    private readonly LifestreamIpc _lifestream;
    private readonly InteractionService _interaction;
    private readonly NavigationEngine _engine;

    private string _selectedGroupFilter = AllGroupsLabel;
    private string _searchQuery = string.Empty;
    private string _feedbackMessage = string.Empty;
    private Vector4 _feedbackColor = new(0.5f, 1.0f, 0.5f, 1.0f);
    private DateTime _feedbackUntilUtc = DateTime.MinValue;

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

    // Group management inputs
    private string _newGroupName = string.Empty;
    private string _renameGroupInput = string.Empty;

    // Edit modal state
    private WaypointEntry? _editingEntry;
    private bool _openEditPopupPending;

    public MainWindow(
        Configuration config,
        ZoneResolver resolver,
        VnavmeshIpc vnavmesh,
        LifestreamIpc lifestream,
        InteractionService interaction,
        NavigationEngine engine)
        : base("QuickGoto - 快捷传送与 NPC 导航###QuickGotoMain")
    {
        _config = config;
        _resolver = resolver;
        _vnavmesh = vnavmesh;
        _lifestream = lifestream;
        _interaction = interaction;
        _engine = engine;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(620, 480),
            MaximumSize = new Vector2(1400, 1000),
        };
        Size = new Vector2(760, 620);
        SizeCondition = ImGuiCond.FirstUseEver;

        _manualGroup = _config.Groups.FirstOrDefault() ?? Configuration.DefaultGroupName;
    }

    public override void Draw()
    {
        DrawStatusHeader();
        DrawFeedbackBanner();
        ImGui.Separator();

        if (ImGui.BeginTabBar("##QuickGotoTabs"))
        {
            if (ImGui.BeginTabItem("快捷列表"))
            {
                DrawQuickAddButtons();
                ImGui.Separator();
                DrawManualAddSection();
                ImGui.Separator();
                DrawGroupAndEntryList();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("分组管理"))
            {
                DrawGroupManagerTab();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("设置与备份"))
            {
                DrawSettingsTab();
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }

        ImGui.Separator();
        DrawLogsSection();
        DrawEditModal();
    }

    private void DrawStatusHeader()
    {
        var vnavOk = _vnavmesh.IsAvailable();
        var lifeOk = _lifestream.IsAvailable();

        ImGui.TextUnformatted("依赖状态：");
        ImGui.SameLine();
        DrawStatusDot("vnavmesh", vnavOk);
        ImGui.SameLine(0, 16);
        DrawStatusDot("Lifestream", lifeOk);

        ImGui.SameLine(ImGui.GetContentRegionAvail().X - 230);
        var quickBarLabel = _config.ShowQuickBar ? "隐藏悬浮栏" : "显示悬浮栏";
        if (ImGui.Button(quickBarLabel, new Vector2(105, 0)))
        {
            _config.ShowQuickBar = !_config.ShowQuickBar;
            _config.Save();
        }

        ImGui.SameLine();
        if (_engine.IsBusy)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.75f, 0.20f, 0.20f, 1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.90f, 0.28f, 0.28f, 1.0f));
            if (ImGui.Button("停止导航", new Vector2(105, 0)))
            {
                _engine.Stop("已手动停止导航");
            }

            ImGui.PopStyleColor(2);
        }
        else
        {
            ImGui.BeginDisabled();
            ImGui.Button("停止导航", new Vector2(105, 0));
            ImGui.EndDisabled();
        }

        var statusColor = _engine.IsBusy
            ? new Vector4(0.45f, 0.90f, 1.0f, 1.0f)
            : new Vector4(0.75f, 0.75f, 0.75f, 1.0f);
        ImGui.TextColored(statusColor, $"当前状态：{_engine.StatusText}");
        if (_engine.IsBusy && _engine.RemainingDistance > 0.1f)
        {
            ImGui.SameLine(0, 16);
            ImGui.TextUnformatted($"剩余距离：{_engine.RemainingDistance:F1}m");
        }
    }

    private static void DrawStatusDot(string label, bool ok)
    {
        var color = ok ? new Vector4(0.25f, 0.90f, 0.35f, 1.0f) : new Vector4(0.95f, 0.30f, 0.30f, 1.0f);
        ImGui.TextColored(color, ok ? $"● {label}" : $"● {label}(未加载)");
    }

    private void DrawFeedbackBanner()
    {
        if (!string.IsNullOrEmpty(_feedbackMessage) && DateTime.UtcNow < _feedbackUntilUtc)
        {
            ImGui.TextColored(_feedbackColor, _feedbackMessage);
        }
    }

    private void SetFeedback(string message, bool isError = false)
    {
        _feedbackMessage = message;
        _feedbackColor = isError
            ? new Vector4(1.0f, 0.40f, 0.40f, 1.0f)
            : new Vector4(0.40f, 0.95f, 0.50f, 1.0f);
        _feedbackUntilUtc = DateTime.UtcNow.AddSeconds(5);
    }

    private void DrawQuickAddButtons()
    {
        var targetGroup = _selectedGroupFilter != AllGroupsLabel && _config.Groups.Contains(_selectedGroupFilter)
            ? _selectedGroupFilter
            : _config.Groups[0];

        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.18f, 0.48f, 0.32f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.24f, 0.60f, 0.40f, 1.0f));
        if (ImGui.Button("收藏当前选中 NPC/物体"))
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

        ImGui.PopStyleColor(2);
        ImGui.SameLine();

        if (ImGui.Button("收藏当前站立位置"))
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

        ImGui.SameLine();
        if (ImGui.Button("收藏当前地图插旗点"))
        {
            if (_resolver.TryGetFlagMarker(out var flag) && flag != null)
            {
                var entry = new WaypointEntry
                {
                    Name = $"{flag.ZoneName} 插旗 ({flag.MapX:F1}, {flag.MapY:F1})",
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
        };

        _config.Entries.Add(entry);
        _config.Save();
        SetFeedback($"已收藏 [{entry.Name}] 至分组 [{group}]。");
    }

    private void DrawManualAddSection()
    {
        if (!ImGui.CollapsingHeader("手动添加（搜索地图 + 输入 X/Y 坐标）"))
        {
            return;
        }

        if (!_config.Groups.Contains(_manualGroup))
        {
            _manualGroup = _config.Groups[0];
        }

        var selectedZone = _manualTerritoryId != 0 ? _resolver.GetZoneByTerritory(_manualTerritoryId) : null;
        var preview = selectedZone != null ? $"{selectedZone.ZoneName} (#{selectedZone.TerritoryTypeId})" : "点击选择地图...";

        ImGui.SetNextItemWidth(300);
        if (ImGui.BeginCombo("目标地图", preview))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##ZoneSearch", "输入中文地图名或 ID 搜索...", ref _manualZoneSearch, 64);
            var matches = _resolver.SearchZones(_manualZoneSearch, 60);
            foreach (var zone in matches)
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
        ImGui.SetNextItemWidth(150);
        if (ImGui.BeginCombo("分组##ManualGroup", _manualGroup))
        {
            foreach (var g in _config.Groups)
            {
                if (ImGui.Selectable(g, g == _manualGroup))
                {
                    _manualGroup = g;
                }
            }

            ImGui.EndCombo();
        }

        ImGui.SetNextItemWidth(220);
        ImGui.InputTextWithHint("显示名称", "留空自动使用地图与坐标", ref _manualName, 64);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(90);
        ImGui.InputFloat("X", ref _manualMapX, 0f, 0f, "%.1f");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(90);
        ImGui.InputFloat("Y", ref _manualMapY, 0f, 0f, "%.1f");

        ImGui.Checkbox("到达自动交互##ManualInteract", ref _manualAutoInteract);
        ImGui.SameLine();
        ImGui.Checkbox("加入悬浮快捷栏##ManualQuickBar", ref _manualShowInQuickBar);
        ImGui.SameLine();
        ImGui.Checkbox("优先飞行##ManualFly", ref _manualPreferFly);

        ImGui.SameLine();
        if (ImGui.Button("添加到列表"))
        {
            if (selectedZone == null)
            {
                SetFeedback("请先选择一个目标地图。", isError: true);
                return;
            }

            var (wx, wz) = ZoneResolver.MapToWorldCoords(_manualMapX, _manualMapY, selectedZone.SizeFactor, selectedZone.OffsetX, selectedZone.OffsetY);
            var displayName = string.IsNullOrWhiteSpace(_manualName)
                ? $"{selectedZone.ZoneName} ({_manualMapX:F1}, {_manualMapY:F1})"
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
            };

            _config.Entries.Add(entry);
            _config.Save();
            _manualName = string.Empty;
            _manualNotes = string.Empty;
            SetFeedback($"已手动添加：{entry.Name}");
        }
    }

    private void DrawGroupAndEntryList()
    {
        // Group filter tabs
        var filterOptions = new List<string>(_config.Groups.Count + 1) { AllGroupsLabel };
        filterOptions.AddRange(_config.Groups);
        if (!filterOptions.Contains(_selectedGroupFilter))
        {
            _selectedGroupFilter = AllGroupsLabel;
        }

        for (var i = 0; i < filterOptions.Count; i++)
        {
            var g = filterOptions[i];
            if (i > 0)
            {
                ImGui.SameLine();
            }

            var active = _selectedGroupFilter == g;
            if (active)
            {
                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.22f, 0.48f, 0.78f, 1.0f));
            }

            if (ImGui.SmallButton($"{g}##gf_{i}"))
            {
                _selectedGroupFilter = g;
            }

            if (active)
            {
                ImGui.PopStyleColor();
            }
        }

        ImGui.SetNextItemWidth(240);
        ImGui.InputTextWithHint("##EntrySearch", "搜索名称 / 地图 / 备注...", ref _searchQuery, 64);
        ImGui.SameLine();
        ImGui.TextDisabled($"共 {_config.Entries.Count} 条");

        var filtered = new List<int>();
        var q = _searchQuery.Trim();
        for (var i = 0; i < _config.Entries.Count; i++)
        {
            var e = _config.Entries[i];
            if (_selectedGroupFilter != AllGroupsLabel && e.Group != _selectedGroupFilter)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(q) &&
                !e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !e.ZoneName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !e.TargetObjectName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !e.Notes.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            filtered.Add(i);
        }

        var listHeight = MathF.Max(180f, ImGui.GetContentRegionAvail().Y - 135f);
        if (ImGui.BeginChild("##EntryListChild", new Vector2(0, listHeight), true))
        {
            if (filtered.Count == 0)
            {
                ImGui.TextDisabled("暂无符合条件的快捷地点，请使用上方按钮收藏或手动添加。");
            }

            for (var fi = 0; fi < filtered.Count; fi++)
            {
                var idx = filtered[fi];
                var entry = _config.Entries[idx];
                var isCurrent = _engine.ActiveEntry?.Id == entry.Id;

                ImGui.PushID(entry.Id);

                if (isCurrent)
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.20f, 0.55f, 0.85f, 1.0f));
                }

                if (ImGui.Button("前往", new Vector2(52, 0)))
                {
                    _engine.StartNavigation(entry);
                }

                if (isCurrent)
                {
                    ImGui.PopStyleColor();
                }

                ImGui.SameLine();
                ImGui.BeginGroup();
                ImGui.TextUnformatted(entry.Name);
                ImGui.SameLine();
                ImGui.TextDisabled($"[{entry.Group}] {entry.ZoneName} ({entry.MapX:F1}, {entry.MapY:F1})");
                if (entry.TargetType == WaypointTargetType.NpcOrObject)
                {
                    ImGui.SameLine();
                    ImGui.TextColored(new Vector4(0.95f, 0.78f, 0.35f, 1.0f), "[NPC]");
                }

                if (entry.AutoInteract)
                {
                    ImGui.SameLine();
                    ImGui.TextColored(new Vector4(0.45f, 0.90f, 0.55f, 1.0f), "[自动交互]");
                }

                if (entry.ShowInQuickBar)
                {
                    ImGui.SameLine();
                    ImGui.TextColored(new Vector4(0.45f, 0.80f, 1.0f, 1.0f), "[快捷栏]");
                }

                ImGui.EndGroup();

                var rightOffset = ImGui.GetContentRegionMax().X - 155f;
                ImGui.SameLine(MathF.Max(ImGui.GetCursorPosX(), rightOffset));

                if (ImGui.SmallButton("↑") && idx > 0)
                {
                    (_config.Entries[idx - 1], _config.Entries[idx]) = (_config.Entries[idx], _config.Entries[idx - 1]);
                    _config.Save();
                    ImGui.PopID();
                    break;
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("↓") && idx < _config.Entries.Count - 1)
                {
                    (_config.Entries[idx + 1], _config.Entries[idx]) = (_config.Entries[idx], _config.Entries[idx + 1]);
                    _config.Save();
                    ImGui.PopID();
                    break;
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("编辑"))
                {
                    _editingEntry = entry.Clone();
                    _openEditPopupPending = true;
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("删"))
                {
                    if (_engine.ActiveEntry?.Id == entry.Id)
                    {
                        _engine.Stop("目标条目已删除");
                    }

                    _config.Entries.RemoveAt(idx);
                    _config.Save();
                    ImGui.PopID();
                    break;
                }

                ImGui.PopID();
            }
        }

        ImGui.EndChild();
    }

    private void DrawGroupManagerTab()
    {
        ImGui.SetNextItemWidth(220);
        ImGui.InputTextWithHint("##NewGroup", "输入新分组名称", ref _newGroupName, 32);
        ImGui.SameLine();
        if (ImGui.Button("新建分组"))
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
                _config.Save();
                _newGroupName = string.Empty;
                SetFeedback($"已新建分组：{g}");
            }
        }

        ImGui.Separator();

        for (var i = 0; i < _config.Groups.Count; i++)
        {
            var g = _config.Groups[i];
            var count = _config.Entries.Count(e => e.Group == g);
            ImGui.PushID($"grp_{i}");
            ImGui.TextUnformatted($"{g}  ({count} 条)");
            ImGui.SameLine(260);

            if (ImGui.SmallButton("重命名"))
            {
                _renameGroupInput = g;
                ImGui.OpenPopup("重命名分组##RenamePopup");
            }

            if (ImGui.BeginPopup("重命名分组##RenamePopup"))
            {
                ImGui.SetNextItemWidth(180);
                ImGui.InputText("##RenameInput", ref _renameGroupInput, 32);
                if (ImGui.Button("确定"))
                {
                    var next = _renameGroupInput.Trim();
                    if (!string.IsNullOrEmpty(next) && !_config.Groups.Contains(next))
                    {
                        foreach (var e in _config.Entries.Where(e => e.Group == g))
                        {
                            e.Group = next;
                        }

                        _config.Groups[i] = next;
                        if (_selectedGroupFilter == g)
                        {
                            _selectedGroupFilter = next;
                        }

                        _config.Save();
                        SetFeedback($"已重命名分组：{g} -> {next}");
                        ImGui.CloseCurrentPopup();
                    }
                }

                ImGui.SameLine();
                if (ImGui.Button("取消"))
                {
                    ImGui.CloseCurrentPopup();
                }

                ImGui.EndPopup();
            }

            ImGui.SameLine();
            ImGui.BeginDisabled(_config.Groups.Count <= 1);
            if (ImGui.SmallButton("删除"))
            {
                var fallback = _config.Groups.First(x => x != g);
                foreach (var e in _config.Entries.Where(e => e.Group == g))
                {
                    e.Group = fallback;
                }

                _config.Groups.RemoveAt(i);
                _config.Save();
                SetFeedback($"已删除分组 [{g}]，原有条目已移至 [{fallback}]。");
                ImGui.EndDisabled();
                ImGui.PopID();
                break;
            }

            ImGui.EndDisabled();
            ImGui.PopID();
        }
    }

    private void DrawSettingsTab()
    {
        var changed = false;

        var mountDist = _config.MountDistanceThreshold;
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderFloat("自动上坐骑距离阈值 (m)", ref mountDist, 5f, 120f, "%.0f"))
        {
            _config.MountDistanceThreshold = mountDist;
            changed = true;
        }

        var interactDist = _config.InteractDistance;
        ImGui.SetNextItemWidth(200);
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

        ImGui.Separator();
        ImGui.TextUnformatted("悬浮快捷小栏设置（命令：/qgbar）");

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
        if (ImGui.Checkbox("悬浮栏顶部显示分组切换按钮", ref showTabs))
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
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderInt("悬浮栏每行列数", ref cols, 1, 8))
        {
            _config.QuickBarColumns = cols;
            changed = true;
        }

        var alpha = _config.QuickBarAlpha;
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderFloat("悬浮栏背景透明度", ref alpha, 0.25f, 1.0f, "%.2f"))
        {
            _config.QuickBarAlpha = alpha;
            changed = true;
        }

        if (changed)
        {
            _config.Save();
        }

        ImGui.Separator();
        ImGui.TextUnformatted("配置备份与迁移（JSON 剪贴板）");
        if (ImGui.Button("导出全部快捷地点到剪贴板"))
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
                    foreach (var item in imported)
                    {
                        item.Id = Guid.NewGuid().ToString("N");
                        if (!string.IsNullOrWhiteSpace(item.Group) && !_config.Groups.Contains(item.Group))
                        {
                            _config.Groups.Add(item.Group);
                        }

                        _config.Entries.Add(item);
                    }

                    _config.Save();
                    SetFeedback($"已导入 {imported.Count} 条快捷地点。");
                }
            }
            catch (Exception ex)
            {
                SetFeedback($"导入失败：{ex.Message}", isError: true);
            }
        }
    }

    private void DrawLogsSection()
    {
        if (!ImGui.CollapsingHeader("运行日志", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        if (ImGui.SmallButton("清空日志"))
        {
            _engine.ClearLogs();
        }

        if (ImGui.BeginChild("##QuickGotoLogs", new Vector2(0, 95), true))
        {
            var logs = _engine.GetLogsSnapshot();
            foreach (var line in logs)
            {
                ImGui.TextUnformatted(line);
            }

            if (ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 10f)
            {
                ImGui.SetScrollHereY(1.0f);
            }
        }

        ImGui.EndChild();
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
            foreach (var g in _config.Groups)
            {
                if (ImGui.Selectable(g, g == grp))
                {
                    _editingEntry.Group = g;
                }
            }

            ImGui.EndCombo();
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

        var notes = _editingEntry.Notes;
        ImGui.SetNextItemWidth(280);
        if (ImGui.InputText("备注", ref notes, 128))
        {
            _editingEntry.Notes = notes;
        }

        ImGui.TextDisabled($"地图：{_editingEntry.ZoneName}  坐标：({_editingEntry.MapX:F1}, {_editingEntry.MapY:F1})  DataId：{_editingEntry.TargetDataId}");

        ImGui.Separator();
        if (ImGui.Button("保存", new Vector2(90, 0)))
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
        if (ImGui.Button("取消", new Vector2(90, 0)))
        {
            _editingEntry = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }
}
