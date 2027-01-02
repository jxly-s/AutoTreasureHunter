using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using QuickGoto.Data;
using QuickGoto.Engine;
using QuickGoto.Services;

namespace QuickGoto.UI;

public sealed class QuickBarWindow : Window
{
    private const string AllGroupsLabel = "全部";

    private readonly Configuration _config;
    private readonly ZoneResolver _resolver;
    private readonly NavigationEngine _engine;
    private readonly InteractionService _interaction;
    private readonly Action _openMainWindow;
    private readonly Action<WaypointEntry> _editEntry;
    private readonly Action _openLotterySetup;
    private string _activeGroup = AllGroupsLabel;
    private string _feedbackMessage = string.Empty;
    private Vector4 _feedbackColor = QgTheme.Emerald;
    private DateTime _feedbackUntilUtc = DateTime.MinValue;
    private string? _draggingEntryId;

    public QuickBarWindow(
        Configuration config,
        ZoneResolver resolver,
        NavigationEngine engine,
        InteractionService interaction,
        Action openMainWindow,
        Action<WaypointEntry> editEntry,
        Action openLotterySetup)
        : base("QuickGotoBar###QuickGotoBar")
    {
        _config = config;
        _resolver = resolver;
        _engine = engine;
        _interaction = interaction;
        _openMainWindow = openMainWindow;
        _editEntry = editEntry;
        _openLotterySetup = openLotterySetup;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(200, 110),
            MaximumSize = new Vector2(8192, 8192),
        };
        Size = new Vector2(320, 230);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void PreOpenCheck()
    {
        IsOpen = _config.ShowQuickBar && !(_config.CloseQuickBarInCombat && _interaction.IsInCombat());
    }

    public override void PreDraw()
    {
        QgTheme.ApplyConfig(_config);
        QgTheme.Push(_config.QuickBarAlpha);
        Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        if (_config.LockQuickBar)
        {
            Flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize;
        }
    }

    public override void PostDraw()
    {
        QgTheme.Pop();
    }

    public override void Draw()
    {
        ImGui.SetWindowFontScale(_config.UiFontScale);
        QgTheme.DrawTopAccentStrip();

        // Fixed-height compact custom floating header (zero vertical shift when Stop button toggles)
        var draw = ImGui.GetWindowDrawList();
        var headerStartPos = ImGui.GetCursorScreenPos();
        var headerRowH = MathF.Max(28f, ImGui.GetFrameHeight());
        var headerAvailW = ImGui.GetContentRegionAvail().X;
        var framePadX = ImGui.GetStyle().FramePadding.X;

        var lockLabel = _config.LockQuickBar ? "解锁" : "锁定";
        var mainBtnW = ImGui.CalcTextSize("主界面").X + framePadX * 2f;
        var lockBtnW = ImGui.CalcTextSize(lockLabel).X + framePadX * 2f;
        var rightBtnsW = mainBtnW + 4f + lockBtnW;
        var rightBtnsStartX = headerStartPos.X + MathF.Max(72f, headerAvailW - rightBtnsW);

        var triCenterY = headerStartPos.Y + headerRowH * 0.5f;
        draw.AddTriangleFilled(
            new Vector2(headerStartPos.X + 7f, triCenterY - 5.5f),
            new Vector2(headerStartPos.X + 13f, triCenterY + 5.5f),
            new Vector2(headerStartPos.X + 1f, triCenterY + 5.5f),
            ImGui.ColorConvertFloat4ToU32(QgTheme.CyanBright));

        var leftStartX = headerStartPos.X + 18f;
        var textY = headerStartPos.Y + (headerRowH - ImGui.GetTextLineHeight()) * 0.5f;

        if (_engine.IsBusy)
        {
            var stopBtnW = MathF.Max(46f, ImGui.CalcTextSize("停止").X + framePadX * 2f);
            ImGui.SetCursorScreenPos(new Vector2(leftStartX, headerStartPos.Y));
            if (QgTheme.DrawSemanticButton(
                    "停止##QB_Stop",
                    QgTheme.RoseBg,
                    QgTheme.RoseHover,
                    new Vector4(0.98f, 0.44f, 0.52f, 0.55f),
                    new Vector2(stopBtnW, headerRowH)))
            {
                _engine.Stop("已从快捷栏停止");
            }

            var textStartX = leftStartX + stopBtnW + 6f;
            var textMaxX = rightBtnsStartX - 6f;
            if (textMaxX > textStartX + 6f)
            {
                var isManualPaused = _engine.State == NavState.ManualPaused;
                var labelText = isManualPaused
                    ? "手动控制中（松手后自动继续）"
                    : $"{_engine.ActiveEntry?.Name}{(_engine.RemainingDistance > 0.1f ? $" {_engine.RemainingDistance:F0}m" : string.Empty)}";
                var labelCol = isManualPaused ? QgTheme.Amber : QgTheme.CyanBright;

                draw.PushClipRect(
                    new Vector2(textStartX, headerStartPos.Y),
                    new Vector2(textMaxX, headerStartPos.Y + headerRowH),
                    true);
                draw.AddText(new Vector2(textStartX, textY), ImGui.ColorConvertFloat4ToU32(labelCol), labelText);
                draw.PopClipRect();
            }
        }
        else
        {
            var textMaxX = rightBtnsStartX - 6f;
            if (textMaxX > leftStartX + 6f)
            {
                draw.PushClipRect(
                    new Vector2(leftStartX, headerStartPos.Y),
                    new Vector2(textMaxX, headerStartPos.Y + headerRowH),
                    true);
                draw.AddText(new Vector2(leftStartX, textY), ImGui.ColorConvertFloat4ToU32(QgTheme.TextPrimary), "QuickGoto");
                draw.PopClipRect();
            }
        }

        ImGui.SetCursorScreenPos(new Vector2(rightBtnsStartX, headerStartPos.Y));
        if (ImGui.Button("主界面##QB_Main", new Vector2(mainBtnW, headerRowH)))
        {
            _openMainWindow();
        }

        ImGui.SameLine(0, 4f);
        if (ImGui.Button($"{lockLabel}##QB_Lock", new Vector2(lockBtnW, headerRowH)))
        {
            _config.LockQuickBar = !_config.LockQuickBar;
            _config.Save();
        }

        ImGui.SetCursorScreenPos(new Vector2(
            headerStartPos.X,
            headerStartPos.Y + headerRowH + ImGui.GetStyle().ItemSpacing.Y));

        // One-click quick capture row
        var targetGroup = _activeGroup != AllGroupsLabel && _config.Groups.Contains(_activeGroup)
            ? _activeGroup
            : _config.Groups[0];
        var avail = ImGui.GetContentRegionAvail().X;
        var capBtnW = MathF.Max(56f, (avail - 8f) / 3f);
        var capBtnH = MathF.Max(28f, ImGui.GetFrameHeight());

        if (QgTheme.DrawSemanticButton(
                "+目标",
                QgTheme.CapturePrimaryBg,
                QgTheme.CapturePrimaryHover,
                QgTheme.CapturePrimaryBorder,
                new Vector2(capBtnW, capBtnH)))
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

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("收藏当前选中 NPC / 物体");
        }

        ImGui.SameLine(0, 4f);
        if (QgTheme.DrawSemanticButton(
                "+位置",
                QgTheme.CaptureSecondaryBg,
                QgTheme.CaptureSecondaryHover,
                QgTheme.CaptureSecondaryBorder,
                new Vector2(capBtnW, capBtnH)))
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

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("收藏当前站立位置");
        }

        ImGui.SameLine(0, 4f);
        if (QgTheme.DrawSemanticButton(
                "+插旗",
                QgTheme.CaptureTertiaryBg,
                QgTheme.CaptureTertiaryHover,
                QgTheme.CaptureTertiaryBorder,
                new Vector2(capBtnW, capBtnH)))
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

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("收藏大地图插旗点");
        }

        var estateBtnW = MathF.Max(52f, (avail - 8f) / 3f);
        var estateBtnH = MathF.Max(26f, ImGui.GetFrameHeight());
        if (QgTheme.DrawSemanticButton(
                "个人房屋##QB_PersonalEstate",
                QgTheme.BgCardAlt,
                QgTheme.CyanHover,
                QgTheme.CyanBorder,
                new Vector2(estateBtnW, estateBtnH)))
        {
            var ok = _engine.TryNativeTeleportToEstate(EstateKind.Personal, out var msg);
            SetFeedback(msg, isError: !ok);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("直接调用游戏自带传送前往个人房屋");
        }

        ImGui.SameLine(0, 4f);
        if (QgTheme.DrawSemanticButton(
                "部队房屋##QB_FcEstate",
                QgTheme.BgCardAlt,
                QgTheme.CyanHover,
                QgTheme.CyanBorder,
                new Vector2(estateBtnW, estateBtnH)))
        {
            var ok = _engine.TryNativeTeleportToEstate(EstateKind.FreeCompany, out var msg);
            SetFeedback(msg, isError: !ok);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("直接调用游戏自带传送前往部队房屋");
        }

        ImGui.SameLine(0, 4f);
        DrawLotteryShortcutButton(estateBtnW, estateBtnH);

        if (_config.QuickBarShowGroupTabs && _config.Groups.Count > 0)
        {
            var tabs = new List<string>(_config.Groups.Count + 1) { AllGroupsLabel };
            tabs.AddRange(_config.Groups);
            if (!tabs.Contains(_activeGroup))
            {
                _activeGroup = AllGroupsLabel;
            }

            var availMaxX = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
            var tabBtnH = MathF.Max(26f, ImGui.GetFrameHeight());
            var padX2 = ImGui.GetStyle().FramePadding.X * 2f;
            for (var i = 0; i < tabs.Count; i++)
            {
                var g = tabs[i];
                var chipW = ImGui.CalcTextSize(g).X + padX2 + 4f;
                if (i > 0 && ImGui.GetItemRectMax().X + 4f + chipW < availMaxX)
                {
                    ImGui.SameLine(0, 4f);
                }

                var isSelected = _activeGroup == g;
                if (isSelected)
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, QgTheme.CyanSoft);
                    ImGui.PushStyleColor(ImGuiCol.Border, QgTheme.CyanBorder);
                    ImGui.PushStyleColor(ImGuiCol.Text, QgTheme.CyanBright);
                }

                if (ImGui.Button($"{g}##qbt_{i}", new Vector2(0f, tabBtnH)))
                {
                    _activeGroup = g;
                }

                if (isSelected)
                {
                    ImGui.PopStyleColor(3);
                }
            }
        }

        var items = _config.Entries
            .Where(e => e.ShowInQuickBar && (_activeGroup == AllGroupsLabel || e.Group == _activeGroup))
            .ToList();

        if (ImGui.BeginChild("##QuickBarItems", Vector2.Zero, false))
        {
            ImGui.SetWindowFontScale(_config.UiFontScale);
            if (items.Count == 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, QgTheme.TextDim);
                ImGui.TextWrapped("暂无快捷按钮（可点上方一键收藏，或在主界面编辑条目勾选“显示在悬浮快捷小栏”）");
                ImGui.PopStyleColor();
            }
            else
            {
                var cols = Math.Clamp(_config.QuickBarColumns, 1, 8);
                var itemBtnH = MathF.Max(30f, ImGui.GetFrameHeight() + 2f);
                var idleHover = Vector4.Clamp(
                    new Vector4(
                        QgTheme.BgCardAlt.X * 1.35f + QgTheme.Cyan.X * 0.08f,
                        QgTheme.BgCardAlt.Y * 1.35f + QgTheme.Cyan.Y * 0.08f,
                        QgTheme.BgCardAlt.Z * 1.35f + QgTheme.Cyan.Z * 0.08f,
                        1.0f),
                    Vector4.Zero,
                    Vector4.One);

                if (ImGui.BeginTable("##QuickBarGrid", cols, ImGuiTableFlags.SizingStretchSame))
                {
                    for (var i = 0; i < items.Count; i++)
                    {
                        ImGui.TableNextColumn();
                        var entry = items[i];
                        var isCurrent = _engine.ActiveEntry?.Id == entry.Id;

                        if (QgTheme.DrawSemanticButton(
                                $"{entry.Name}##qb_{entry.Id}",
                                isCurrent ? QgTheme.CyanBg : QgTheme.BgCardAlt,
                                isCurrent ? QgTheme.CyanHover : idleHover,
                                isCurrent ? QgTheme.CyanBright : QgTheme.BorderCard,
                                new Vector2(-1f, itemBtnH)))
                        {
                            _engine.StartNavigation(entry);
                        }

                        var btnMin = ImGui.GetItemRectMin();
                        var btnMax = ImGui.GetItemRectMax();

                        var movedInDragDrop = false;
                        if (ImGui.BeginDragDropSource())
                        {
                            ImGui.SetWindowFontScale(_config.UiFontScale);
                            _draggingEntryId = entry.Id;
                            ImGui.SetDragDropPayload("QG_BAR_ENTRY", [1], ImGuiCond.None);
                            ImGui.TextUnformatted($"拖动排序：{entry.Name}");
                            ImGui.EndDragDropSource();
                        }

                        if (ImGui.BeginDragDropTarget())
                        {
                            if (!string.IsNullOrEmpty(_draggingEntryId) &&
                                !string.Equals(_draggingEntryId, entry.Id, StringComparison.Ordinal))
                            {
                                QgTheme.DrawCustomDropHighlight(btnMin, btnMax, 7f);
                            }

                            var payload = ImGui.AcceptDragDropPayload("QG_BAR_ENTRY");
                            if (!payload.IsNull && !string.IsNullOrEmpty(_draggingEntryId))
                            {
                                if (MoveEntryToTarget(_draggingEntryId, entry.Id))
                                {
                                    movedInDragDrop = true;
                                }

                                _draggingEntryId = null;
                            }

                            ImGui.EndDragDropTarget();
                        }

                        var zoneDisplay = ZoneResolver.FormatZoneWithWard(
                            entry.ZoneName,
                            entry.TerritoryTypeId,
                            entry.HousingWard,
                            entry.HousingSubdivision);
                        var deletedInContext = false;
                        if (ImGui.BeginPopupContextItem($"##qb_ctx_{entry.Id}"))
                        {
                            ImGui.SetWindowFontScale(_config.UiFontScale);
                            if (ImGui.MenuItem("立刻前往"))
                            {
                                _engine.StartNavigation(entry);
                            }

                            if (ImGui.MenuItem("编辑条目"))
                            {
                                _editEntry(entry);
                            }

                            if (ImGui.MenuItem("复制坐标信息"))
                            {
                                ImGui.SetClipboardText($"{entry.Name} - {zoneDisplay} ({entry.MapX:F1}, {entry.MapY:F1})");
                                SetFeedback($"已复制：{entry.Name}");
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
                                    }
                                }

                                ImGui.EndMenu();
                            }

                            if (ImGui.MenuItem("移出悬浮栏"))
                            {
                                entry.ShowInQuickBar = false;
                                _config.Save();
                                SetFeedback($"已将 [{entry.Name}] 移出悬浮栏。");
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

                                _config.Entries.Remove(entry);
                                _config.Save();
                                SetFeedback($"已删除条目：{entry.Name}");
                                deletedInContext = true;
                            }

                            ImGui.EndPopup();
                        }

                        if (deletedInContext || movedInDragDrop)
                        {
                            break;
                        }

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

                            if (entry.AutoInteract)
                            {
                                QgTheme.DrawPillBadge("到达后自动交互", QgTheme.Emerald, new Vector4(0.20f, 0.83f, 0.60f, 0.14f), withDot: true);
                            }

                            if (!string.IsNullOrWhiteSpace(entry.Notes))
                            {
                                ImGui.TextUnformatted(entry.Notes);
                            }

                            QgTheme.DrawColoredText(QgTheme.TextDim, "左键前往 · 拖动排序 · 右键菜单");
                            ImGui.EndTooltip();
                        }
                    }

                    ImGui.EndTable();
                }
            }
        }

        ImGui.EndChild();

        if (!string.IsNullOrEmpty(_feedbackMessage) && DateTime.UtcNow < _feedbackUntilUtc)
        {
            QgTheme.DrawFloatingToast(_feedbackMessage, _feedbackColor);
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
            HousingWard = data.HousingWard,
            HousingSubdivision = data.HousingSubdivision,
        };

        _config.Entries.Add(entry);
        _config.Save();
        SetFeedback($"已收藏 [{entry.Name}] 至 [{group}]。");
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

    public void ShowExternalFeedback(string message, bool isError = false) => SetFeedback(message, isError);

    private void DrawLotteryShortcutButton(float btnW, float btnH)
    {
        var lot = _config.ActiveLotteryPlot;
        var hasLot = lot is { IsConfigured: true };
        var borderCol = hasLot
            ? new Vector4(QgTheme.Amber.X, QgTheme.Amber.Y, QgTheme.Amber.Z, 0.80f)
            : QgTheme.CyanBorder;
        var bgCol = hasLot ? QgTheme.CyanSoft : QgTheme.BgCardAlt;

        if (QgTheme.DrawSemanticButton(
                "抽选房屋##QB_LotteryEstate",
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

        if (ImGui.BeginPopupContextItem("##QB_LotteryCtx"))
        {
            ImGui.SetWindowFontScale(_config.UiFontScale);
            if (hasLot && ImGui.MenuItem("立刻前往"))
            {
                var ok = _engine.TryNavigateToLotteryPlot(out var msg);
                SetFeedback(msg, isError: !ok);
            }

            if (ImGui.MenuItem("设置 / 编辑抽选房屋"))
            {
                _openLotterySetup();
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
        _feedbackUntilUtc = DateTime.UtcNow.AddSeconds(4);
    }
}
