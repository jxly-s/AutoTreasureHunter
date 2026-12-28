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
    private string _activeGroup = AllGroupsLabel;
    private string _feedbackMessage = string.Empty;
    private Vector4 _feedbackColor = QgTheme.Emerald;
    private DateTime _feedbackUntilUtc = DateTime.MinValue;

    public QuickBarWindow(
        Configuration config,
        ZoneResolver resolver,
        NavigationEngine engine,
        InteractionService interaction,
        Action openMainWindow)
        : base("QuickGotoBar###QuickGotoBar")
    {
        _config = config;
        _resolver = resolver;
        _engine = engine;
        _interaction = interaction;
        _openMainWindow = openMainWindow;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(220, 120),
            MaximumSize = new Vector2(1200, 900),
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
        QgTheme.DrawTopAccentStrip();

        // Compact custom floating header
        var draw = ImGui.GetWindowDrawList();
        var cur = ImGui.GetCursorScreenPos();
        draw.AddTriangleFilled(
            new Vector2(cur.X + 7f, cur.Y + 2f),
            new Vector2(cur.X + 13f, cur.Y + 13f),
            new Vector2(cur.X + 1f, cur.Y + 13f),
            ImGui.ColorConvertFloat4ToU32(QgTheme.CyanBright));
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 18f);

        if (_engine.IsBusy)
        {
            if (QgTheme.DrawSemanticButton(
                    "停止",
                    QgTheme.RoseBg,
                    QgTheme.RoseHover,
                    new Vector4(0.98f, 0.44f, 0.52f, 0.55f),
                    new Vector2(46f, 0)))
            {
                _engine.Stop("已从快捷栏停止");
            }

            ImGui.SameLine(0, 6f);
            var distText = _engine.RemainingDistance > 0.1f ? $" {_engine.RemainingDistance:F0}m" : string.Empty;
            QgTheme.DrawColoredText(QgTheme.CyanBright, $"{_engine.ActiveEntry?.Name}{distText}");
        }
        else
        {
            QgTheme.DrawColoredText(QgTheme.TextPrimary, "QuickGoto");
        }

        ImGui.SameLine(0, 8f);
        if (ImGui.SmallButton("主界面"))
        {
            _openMainWindow();
        }

        ImGui.SameLine(0, 4f);
        if (ImGui.SmallButton(_config.LockQuickBar ? "解锁" : "锁定"))
        {
            _config.LockQuickBar = !_config.LockQuickBar;
            _config.Save();
        }

        // One-click quick capture row
        var targetGroup = _activeGroup != AllGroupsLabel && _config.Groups.Contains(_activeGroup)
            ? _activeGroup
            : _config.Groups[0];
        var avail = ImGui.GetContentRegionAvail().X;
        var capBtnW = MathF.Max(56f, (avail - 8f) / 3f);

        if (QgTheme.DrawSemanticButton(
                "+目标",
                QgTheme.EmeraldBg,
                QgTheme.EmeraldHover,
                new Vector4(0.20f, 0.83f, 0.60f, 0.55f),
                new Vector2(capBtnW, 24f)))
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
                QgTheme.CyanBg,
                QgTheme.CyanHover,
                QgTheme.CyanBorder,
                new Vector2(capBtnW, 24f)))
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
        if (ImGui.Button("+插旗", new Vector2(capBtnW, 24f)))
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

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("收藏大地图插旗点");
        }

        if (!string.IsNullOrEmpty(_feedbackMessage) && DateTime.UtcNow < _feedbackUntilUtc)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, _feedbackColor);
            ImGui.TextWrapped(_feedbackMessage);
            ImGui.PopStyleColor();
        }

        if (_config.QuickBarShowGroupTabs && _config.Groups.Count > 0)
        {
            var tabs = new List<string>(_config.Groups.Count + 1) { AllGroupsLabel };
            tabs.AddRange(_config.Groups);
            if (!tabs.Contains(_activeGroup))
            {
                _activeGroup = AllGroupsLabel;
            }

            var availMaxX = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
            for (var i = 0; i < tabs.Count; i++)
            {
                var g = tabs[i];
                var chipW = ImGui.CalcTextSize(g).X + 18f;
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

                if (ImGui.SmallButton($"{g}##qbt_{i}"))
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
            if (items.Count == 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, QgTheme.TextDim);
                ImGui.TextWrapped("暂无快捷按钮（可点上方一键收藏，或在主界面编辑条目勾选“显示在悬浮快捷小栏”）");
                ImGui.PopStyleColor();
            }
            else
            {
                var cols = Math.Clamp(_config.QuickBarColumns, 1, 8);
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
                                isCurrent ? QgTheme.CyanHover : new Vector4(0.145f, 0.212f, 0.322f, 1.0f),
                                isCurrent ? QgTheme.CyanBright : QgTheme.BorderCard,
                                new Vector2(-1f, 28f)))
                        {
                            _engine.StartNavigation(entry);
                        }

                        if (ImGui.IsItemHovered())
                        {
                            ImGui.BeginTooltip();
                            ImGui.TextUnformatted(entry.Name);
                            QgTheme.DrawColoredText(QgTheme.TextMuted, $"{entry.ZoneName} ({entry.MapX:F1}, {entry.MapY:F1})  ·  分组：{entry.Group}");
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

                            ImGui.EndTooltip();
                        }
                    }

                    ImGui.EndTable();
                }
            }
        }

        ImGui.EndChild();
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
        SetFeedback($"已收藏 [{entry.Name}] 至 [{group}]。");
    }

    private void SetFeedback(string message, bool isError = false)
    {
        _feedbackMessage = message;
        _feedbackColor = isError ? QgTheme.Rose : QgTheme.Emerald;
        _feedbackUntilUtc = DateTime.UtcNow.AddSeconds(4);
    }
}
