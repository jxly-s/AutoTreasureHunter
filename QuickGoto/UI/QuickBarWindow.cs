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
        : base("QuickGoto 快捷栏###QuickGotoBar")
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
        BgAlpha = Math.Clamp(_config.QuickBarAlpha, 0.25f, 1.0f);
        Flags = ImGuiWindowFlags.AlwaysAutoResize;
        if (_config.LockQuickBar)
        {
            Flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize;
        }
    }

    public override void Draw()
    {
        // Header row: status + stop + open main window
        if (_engine.IsBusy)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.75f, 0.20f, 0.20f, 1.0f));
            if (ImGui.SmallButton("停止"))
            {
                _engine.Stop("已从快捷栏停止");
            }

            ImGui.PopStyleColor();
            ImGui.SameLine();
            var distText = _engine.RemainingDistance > 0.1f ? $" {_engine.RemainingDistance:F0}m" : string.Empty;
            ImGui.TextColored(new Vector4(0.45f, 0.90f, 1.0f, 1.0f), $"{_engine.ActiveEntry?.Name}{distText}");
        }
        else
        {
            ImGui.TextDisabled("QuickGoto");
        }

        ImGui.SameLine();
        if (ImGui.SmallButton("主界面"))
        {
            _openMainWindow();
        }

        if (_config.QuickBarShowGroupTabs && _config.Groups.Count > 0)
        {
            var tabs = new List<string>(_config.Groups.Count + 1) { AllGroupsLabel };
            tabs.AddRange(_config.Groups);
            if (!tabs.Contains(_activeGroup))
            {
                _activeGroup = AllGroupsLabel;
            }

            for (var i = 0; i < tabs.Count; i++)
            {
                var g = tabs[i];
                if (i > 0)
                {
                    ImGui.SameLine();
                }

                var isSelected = _activeGroup == g;
                if (isSelected)
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.22f, 0.48f, 0.78f, 1.0f));
                }

                if (ImGui.SmallButton($"{g}##qbt_{i}"))
                {
                    _activeGroup = g;
                }

                if (isSelected)
                {
                    ImGui.PopStyleColor();
                }
            }
        }

        var items = _config.Entries
            .Where(e => e.ShowInQuickBar && (_activeGroup == AllGroupsLabel || e.Group == _activeGroup))
            .ToList();

        if (items.Count == 0)
        {
            ImGui.TextDisabled("暂无快捷按钮（主界面勾选[快捷栏]）");
            return;
        }

        var cols = Math.Clamp(_config.QuickBarColumns, 1, 8);
        var btnWidth = cols == 1 ? 190f : 120f;

        if (ImGui.BeginTable("##QuickBarGrid", cols, ImGuiTableFlags.SizingFixedFit))
        {
            for (var i = 0; i < items.Count; i++)
            {
                ImGui.TableNextColumn();
                var entry = items[i];
                var isCurrent = _engine.ActiveEntry?.Id == entry.Id;

                if (isCurrent)
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.20f, 0.55f, 0.85f, 1.0f));
                }

                if (ImGui.Button($"{entry.Name}##qb_{entry.Id}", new Vector2(btnWidth, 0)))
                {
                    _engine.StartNavigation(entry);
                }

                if (isCurrent)
                {
                    ImGui.PopStyleColor();
                }

                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted($"{entry.Name}");
                    ImGui.TextDisabled($"{entry.ZoneName} ({entry.MapX:F1}, {entry.MapY:F1})");
                    if (entry.AutoInteract)
                    {
                        ImGui.TextColored(new Vector4(0.45f, 0.90f, 0.55f, 1.0f), "到达自动交互");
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
