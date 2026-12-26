using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using QuickGoto.Engine;
using QuickGoto.Services;

namespace QuickGoto.UI;

public sealed class QuickBarWindow : Window
{
    private const string AllGroupsLabel = "全部";

    private readonly Configuration _config;
    private readonly NavigationEngine _engine;
    private readonly InteractionService _interaction;
    private readonly Action _openMainWindow;
    private string _activeGroup = AllGroupsLabel;

    public QuickBarWindow(
        Configuration config,
        NavigationEngine engine,
        InteractionService interaction,
        Action openMainWindow)
        : base("QuickGotoBar###QuickGotoBar")
    {
        _config = config;
        _engine = engine;
        _interaction = interaction;
        _openMainWindow = openMainWindow;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(160, 70),
            MaximumSize = new Vector2(900, 700),
        };
        Size = new Vector2(280, 180);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void PreOpenCheck()
    {
        IsOpen = _config.ShowQuickBar && !(_config.CloseQuickBarInCombat && _interaction.IsInCombat());
    }

    public override void PreDraw()
    {
        QgTheme.Push(_config.QuickBarAlpha);
        Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize;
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

        if (_config.QuickBarShowGroupTabs && _config.Groups.Count > 0)
        {
            var tabs = new List<string>(_config.Groups.Count + 1) { AllGroupsLabel };
            tabs.AddRange(_config.Groups);
            if (!tabs.Contains(_activeGroup))
            {
                _activeGroup = AllGroupsLabel;
            }

            var maxPerRow = Math.Max(3, Math.Clamp(_config.QuickBarColumns, 1, 8) + 1);
            for (var i = 0; i < tabs.Count; i++)
            {
                var g = tabs[i];
                if (i > 0 && i % maxPerRow != 0)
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

        if (items.Count == 0)
        {
            QgTheme.DrawColoredText(QgTheme.TextDim, "暂无快捷按钮（请在主界面点击条目“编辑”并勾选“显示在悬浮快捷小栏”）");
            return;
        }

        var cols = Math.Clamp(_config.QuickBarColumns, 1, 8);
        var btnWidth = cols == 1 ? 190f : 124f;

        if (ImGui.BeginTable("##QuickBarGrid", cols, ImGuiTableFlags.SizingFixedFit))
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
                        new Vector2(btnWidth, 28f)))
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
