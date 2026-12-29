using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AutoTreasureHunter.UI;

/// <summary>
/// Standalone Obsidian + Champagne Gold theme for AutoTreasureHunter.
/// Scoped strictly to PreDraw/PostDraw so Dalamud and other plugins remain unaffected.
/// </summary>
internal static class AthTheme
{
    // Core surfaces
    public static readonly Vector4 BgWindow = new(0.051f, 0.067f, 0.098f, 0.96f);       // #0D1119
    public static readonly Vector4 BgHeader = new(0.067f, 0.086f, 0.125f, 1.00f);       // #111620
    public static readonly Vector4 BgCard = new(0.078f, 0.102f, 0.149f, 0.98f);         // #141A26
    public static readonly Vector4 BgCardAlt = new(0.098f, 0.129f, 0.188f, 1.00f);      // #192130
    public static readonly Vector4 BgInput = new(0.043f, 0.055f, 0.082f, 1.00f);        // #0B0E15
    public static readonly Vector4 BgInputHover = new(0.075f, 0.098f, 0.145f, 1.00f);   // #131925
    public static readonly Vector4 BgTerminal = new(0.031f, 0.039f, 0.063f, 1.00f);     // #080A10

    // Borders
    public static readonly Vector4 BorderWindow = new(0.200f, 0.255f, 0.357f, 0.85f);   // #33415B
    public static readonly Vector4 BorderCard = new(0.145f, 0.188f, 0.278f, 0.90f);     // #253047
    public static readonly Vector4 BorderSubtle = new(0.145f, 0.188f, 0.278f, 0.45f);

    // Accents
    public static readonly Vector4 Gold = new(0.910f, 0.745f, 0.408f, 1.00f);           // #E8BE68
    public static readonly Vector4 GoldBright = new(0.980f, 0.835f, 0.510f, 1.00f);     // #FAD582
    public static readonly Vector4 GoldSoft = new(0.910f, 0.745f, 0.408f, 0.16f);
    public static readonly Vector4 GoldBorder = new(0.910f, 0.745f, 0.408f, 0.50f);

    public static readonly Vector4 Emerald = new(0.204f, 0.827f, 0.600f, 1.00f);        // #34D399
    public static readonly Vector4 EmeraldBg = new(0.114f, 0.478f, 0.333f, 1.00f);      // #1D7A55
    public static readonly Vector4 EmeraldHover = new(0.153f, 0.580f, 0.408f, 1.00f);

    public static readonly Vector4 Amber = new(0.984f, 0.749f, 0.141f, 1.00f);          // #FBBF24
    public static readonly Vector4 AmberBg = new(0.569f, 0.388f, 0.082f, 1.00f);

    public static readonly Vector4 Rose = new(0.984f, 0.443f, 0.522f, 1.00f);           // #FB7185
    public static readonly Vector4 RoseBg = new(0.580f, 0.165f, 0.220f, 1.00f);
    public static readonly Vector4 RoseHover = new(0.710f, 0.212f, 0.278f, 1.00f);

    public static readonly Vector4 Sky = new(0.380f, 0.780f, 0.980f, 1.00f);            // #61C7FA

    // Typography
    public static readonly Vector4 TextPrimary = new(0.925f, 0.945f, 0.976f, 1.00f);    // #ECF1F9
    public static readonly Vector4 TextMuted = new(0.576f, 0.635f, 0.733f, 1.00f);      // #93A2BB
    public static readonly Vector4 TextDim = new(0.412f, 0.467f, 0.561f, 1.00f);        // #69778F

    private const int PushedColorCount = 34;
    private const int PushedVarCount = 12;
    private static readonly Dictionary<string, float> AutoCardHeights = new(StringComparer.Ordinal);
    private static readonly Stack<(string Id, bool Drawn)> ActiveAutoCards = new();

    public static void Push()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 12f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 7f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 9f);
        ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 8f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14f, 12f));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10f, 6f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8f, 7f));

        ImGui.PushStyleColor(ImGuiCol.WindowBg, BgWindow);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, BgCard);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, BgHeader);
        ImGui.PushStyleColor(ImGuiCol.Border, BorderWindow);
        ImGui.PushStyleColor(ImGuiCol.BorderShadow, Vector4.Zero);

        ImGui.PushStyleColor(ImGuiCol.Text, TextPrimary);
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, TextDim);

        ImGui.PushStyleColor(ImGuiCol.FrameBg, BgInput);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, BgInputHover);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, BgCardAlt);

        ImGui.PushStyleColor(ImGuiCol.Button, BgCardAlt);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.149f, 0.196f, 0.282f, 1.00f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.118f, 0.157f, 0.231f, 1.00f));

        ImGui.PushStyleColor(ImGuiCol.Header, GoldSoft);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, new Vector4(0.910f, 0.745f, 0.408f, 0.26f));
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, new Vector4(0.910f, 0.745f, 0.408f, 0.34f));

        ImGui.PushStyleColor(ImGuiCol.CheckMark, GoldBright);
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, Gold);
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, GoldBright);

        ImGui.PushStyleColor(ImGuiCol.Separator, BorderSubtle);
        ImGui.PushStyleColor(ImGuiCol.SeparatorHovered, GoldBorder);
        ImGui.PushStyleColor(ImGuiCol.SeparatorActive, Gold);

        ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, BgTerminal);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, new Vector4(0.22f, 0.27f, 0.38f, 0.90f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, new Vector4(0.32f, 0.39f, 0.52f, 1.00f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, Gold);

        ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, new Vector4(0.098f, 0.129f, 0.192f, 1.00f));
        ImGui.PushStyleColor(ImGuiCol.TableBorderStrong, BorderCard);
        ImGui.PushStyleColor(ImGuiCol.TableBorderLight, BorderSubtle);
        ImGui.PushStyleColor(ImGuiCol.TableRowBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.TableRowBgAlt, new Vector4(1f, 1f, 1f, 0.025f));

        ImGui.PushStyleColor(ImGuiCol.ResizeGrip, new Vector4(0.910f, 0.745f, 0.408f, 0.25f));
        ImGui.PushStyleColor(ImGuiCol.ResizeGripHovered, new Vector4(0.910f, 0.745f, 0.408f, 0.65f));
        ImGui.PushStyleColor(ImGuiCol.ResizeGripActive, GoldBright);
    }

    public static void Pop()
    {
        ImGui.PopStyleColor(PushedColorCount);
        ImGui.PopStyleVar(PushedVarCount);
    }

    public static void DrawTopAccentStrip()
    {
        var draw = ImGui.GetWindowDrawList();
        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        var leftCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.910f, 0.745f, 0.408f, 0.95f));
        var rightCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.204f, 0.827f, 0.600f, 0.80f));
        draw.AddRectFilledMultiColor(
            new Vector2(pos.X + 10f, pos.Y + 1f),
            new Vector2(pos.X + size.X - 10f, pos.Y + 3f),
            leftCol,
            rightCol,
            rightCol,
            leftCol);
    }

    public static bool DrawCustomHeader(
        string title,
        string versionTag,
        string subtitle,
        Action onClose,
        bool isCollapsed = false,
        Action? onToggleCollapse = null)
    {
        var draw = ImGui.GetWindowDrawList();
        var cursor = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;

        // Diamond emblem
        var center = new Vector2(cursor.X + 15f, cursor.Y + 18f);
        draw.AddCircleFilled(center, 15f, ImGui.ColorConvertFloat4ToU32(new Vector4(0.910f, 0.745f, 0.408f, 0.14f)));
        draw.AddCircle(center, 15f, ImGui.ColorConvertFloat4ToU32(GoldBorder), 24, 1.2f);
        draw.AddQuadFilled(
            new Vector2(center.X, center.Y - 7f),
            new Vector2(center.X + 6f, center.Y),
            new Vector2(center.X, center.Y + 7f),
            new Vector2(center.X - 6f, center.Y),
            ImGui.ColorConvertFloat4ToU32(GoldBright));

        ImGui.SetCursorScreenPos(new Vector2(cursor.X + 38f, cursor.Y + 1f));
        ImGui.BeginGroup();
        ImGui.PushStyleColor(ImGuiCol.Text, TextPrimary);
        ImGui.TextUnformatted(title);
        ImGui.PopStyleColor();
        ImGui.SameLine(0, 8f);
        DrawPillBadge(versionTag, Gold, new Vector4(0.910f, 0.745f, 0.408f, 0.14f));
        ImGui.PushStyleColor(ImGuiCol.Text, TextMuted);
        ImGui.TextUnformatted(subtitle);
        ImGui.PopStyleColor();
        ImGui.EndGroup();

        if (onToggleCollapse != null)
        {
            ImGui.SetCursorScreenPos(new Vector2(cursor.X + width - 62f, cursor.Y + 4f));
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(1f, 1f, 1f, 0.04f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, GoldSoft);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.910f, 0.745f, 0.408f, 0.28f));
            ImGui.PushStyleColor(ImGuiCol.Border, BorderSubtle);
            var toggled = ImGui.Button("##ATH_CollapseBtn", new Vector2(28f, 28f));
            var cHovered = ImGui.IsItemHovered();
            var cMin = ImGui.GetItemRectMin();
            var cMax = ImGui.GetItemRectMax();
            var cCenter = (cMin + cMax) * 0.5f;
            var cCol = ImGui.ColorConvertFloat4ToU32(cHovered ? GoldBright : TextMuted);
            if (isCollapsed)
            {
                draw.AddLine(new Vector2(cCenter.X - 5f, cCenter.Y - 2f), new Vector2(cCenter.X, cCenter.Y + 3f), cCol, 1.7f);
                draw.AddLine(new Vector2(cCenter.X, cCenter.Y + 3f), new Vector2(cCenter.X + 5f, cCenter.Y - 2f), cCol, 1.7f);
            }
            else
            {
                draw.AddLine(new Vector2(cCenter.X - 5f, cCenter.Y + 2f), new Vector2(cCenter.X, cCenter.Y - 3f), cCol, 1.7f);
                draw.AddLine(new Vector2(cCenter.X, cCenter.Y - 3f), new Vector2(cCenter.X + 5f, cCenter.Y + 2f), cCol, 1.7f);
            }

            ImGui.PopStyleColor(4);
            if (cHovered)
            {
                ImGui.SetTooltip(isCollapsed ? "展开主界面" : "折叠主界面");
            }

            if (toggled)
            {
                onToggleCollapse();
            }
        }

        // Custom close button on the right
        ImGui.SetCursorScreenPos(new Vector2(cursor.X + width - 30f, cursor.Y + 4f));
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(1f, 1f, 1f, 0.04f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, RoseBg);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, RoseHover);
        ImGui.PushStyleColor(ImGuiCol.Border, BorderSubtle);
        var closed = ImGui.Button("##ATH_CloseBtn", new Vector2(28f, 28f));
        var btnMin = ImGui.GetItemRectMin();
        var btnMax = ImGui.GetItemRectMax();
        var btnCenter = (btnMin + btnMax) * 0.5f;
        var xCol = ImGui.ColorConvertFloat4ToU32(ImGui.IsItemHovered() ? TextPrimary : TextMuted);
        draw.AddLine(new Vector2(btnCenter.X - 4.5f, btnCenter.Y - 4.5f), new Vector2(btnCenter.X + 4.5f, btnCenter.Y + 4.5f), xCol, 1.6f);
        draw.AddLine(new Vector2(btnCenter.X + 4.5f, btnCenter.Y - 4.5f), new Vector2(btnCenter.X - 4.5f, btnCenter.Y + 4.5f), xCol, 1.6f);
        ImGui.PopStyleColor(4);
        if (closed)
        {
            onClose();
        }

        ImGui.SetCursorScreenPos(new Vector2(cursor.X, cursor.Y + 44f));
        draw.AddLine(
            new Vector2(cursor.X, cursor.Y + 41f),
            new Vector2(cursor.X + width, cursor.Y + 41f),
            ImGui.ColorConvertFloat4ToU32(BorderSubtle),
            1f);
        ImGui.Dummy(new Vector2(0, 2f));
        return closed;
    }

    public static int DrawSegmentedTabs(string id, string[] labels, int activeIndex)
    {
        var nextIndex = activeIndex;
        var count = labels.Length;
        var totalWidth = ImGui.GetContentRegionAvail().X;
        var spacing = 4f;
        var pad = 4f;
        var tabWidth = MathF.Max(80f, (totalWidth - pad * 2f - spacing * (count - 1)) / count);

        ImGui.PushStyleColor(ImGuiCol.ChildBg, BgInput);
        ImGui.PushStyleColor(ImGuiCol.Border, BorderCard);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(pad, pad));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 9f);
        if (ImGui.BeginChild(id, new Vector2(0, 38f), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            for (var i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    ImGui.SameLine(0, spacing);
                }

                var isActive = i == activeIndex;
                if (isActive)
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.910f, 0.745f, 0.408f, 0.22f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.910f, 0.745f, 0.408f, 0.28f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.910f, 0.745f, 0.408f, 0.34f));
                    ImGui.PushStyleColor(ImGuiCol.Border, GoldBorder);
                    ImGui.PushStyleColor(ImGuiCol.Text, GoldBright);
                }
                else
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(1f, 1f, 1f, 0.05f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(1f, 1f, 1f, 0.08f));
                    ImGui.PushStyleColor(ImGuiCol.Border, Vector4.Zero);
                    ImGui.PushStyleColor(ImGuiCol.Text, TextMuted);
                }

                if (ImGui.Button($"{labels[i]}##tab_{i}", new Vector2(tabWidth, 28f)))
                {
                    nextIndex = i;
                }

                ImGui.PopStyleColor(5);
            }
        }

        ImGui.EndChild();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(2);
        return nextIndex;
    }

    public static void DrawPillBadge(string text, Vector4 textColor, Vector4 bgColor, bool withDot = false, float alignHeight = 0f)
    {
        var draw = ImGui.GetWindowDrawList();
        var textSize = ImGui.CalcTextSize(text);
        var padX = 8f;
        var padY = 2f;
        var dotExtra = withDot ? 11f : 0f;
        var pos = ImGui.GetCursorScreenPos();
        var totalW = textSize.X + padX * 2f + dotExtra;
        var totalH = textSize.Y + padY * 2f;
        var reservedH = MathF.Max(totalH, alignHeight);
        var offsetY = (reservedH - totalH) * 0.5f;
        var pillPos = new Vector2(pos.X, pos.Y + offsetY);
        var rectMax = new Vector2(pillPos.X + totalW, pillPos.Y + totalH);
        var borderCol = new Vector4(textColor.X, textColor.Y, textColor.Z, 0.40f);

        draw.AddRectFilled(pillPos, rectMax, ImGui.ColorConvertFloat4ToU32(bgColor), 99f);
        draw.AddRect(pillPos, rectMax, ImGui.ColorConvertFloat4ToU32(borderCol), 99f, ImDrawFlags.None, 1f);
        if (withDot)
        {
            var dotCenter = new Vector2(pillPos.X + padX + 3.2f, pillPos.Y + totalH * 0.5f);
            draw.AddCircleFilled(dotCenter, 3.2f, ImGui.ColorConvertFloat4ToU32(textColor));
        }

        draw.AddText(new Vector2(pillPos.X + padX + dotExtra, pillPos.Y + padY), ImGui.ColorConvertFloat4ToU32(textColor), text);
        ImGui.Dummy(new Vector2(totalW, reservedH));
    }

    public static bool BeginCard(string id, float height = 0f, bool autoResize = false, bool scrollable = false)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, BgCard);
        ImGui.PushStyleColor(ImGuiCol.Border, BorderCard);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12f, 10f));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f);
        var effectiveHeight = height > 0f ? height : (autoResize ? 0f : 0f);
        var flags = scrollable ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoScrollbar;
        return ImGui.BeginChild(id, new Vector2(0, effectiveHeight), true, flags);
    }

    public static bool BeginAutoCard(string id, float initialHeight = 80f)
    {
        var height = AutoCardHeights.TryGetValue(id, out var cached) ? cached : initialHeight;
        var drawn = BeginCard(id, height: MathF.Max(48f, height), autoResize: false, scrollable: false);
        ActiveAutoCards.Push((id, drawn));
        return drawn;
    }

    public static void EndAutoCard()
    {
        if (ActiveAutoCards.TryPop(out var card) && card.Drawn)
        {
            var measured = ImGui.GetCursorPosY() + ImGui.GetStyle().WindowPadding.Y + 2f;
            if (measured > 24f)
            {
                AutoCardHeights[card.Id] = MathF.Max(48f, MathF.Ceiling(measured));
            }
        }

        EndCard();
    }

    public static void EndCard()
    {
        ImGui.EndChild();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(2);
    }

    public static void DrawCardTitle(string title, Vector4? accent = null, bool alignToFrame = false)
    {
        var color = accent ?? Gold;
        var draw = ImGui.GetWindowDrawList();
        var framePadY = alignToFrame ? ImGui.GetStyle().FramePadding.Y : 0f;
        var pos = ImGui.GetCursorScreenPos();
        draw.AddRectFilled(
            new Vector2(pos.X, pos.Y + framePadY + 3f),
            new Vector2(pos.X + 3f, pos.Y + framePadY + ImGui.GetTextLineHeight() - 2f),
            ImGui.ColorConvertFloat4ToU32(color),
            2f);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 9f);
        if (alignToFrame)
        {
            ImGui.AlignTextToFramePadding();
        }

        ImGui.PushStyleColor(ImGuiCol.Text, TextPrimary);
        ImGui.TextUnformatted(title);
        ImGui.PopStyleColor();
    }

    public static void DrawMetricCard(string id, string label, string value, string sub, Vector4 accent, float width)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, BgCard);
        ImGui.PushStyleColor(ImGuiCol.Border, BorderCard);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 8f));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 9f);
        if (ImGui.BeginChild(id, new Vector2(width, 66f), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            var draw = ImGui.GetWindowDrawList();
            var pos = ImGui.GetWindowPos();
            draw.AddRectFilled(
                new Vector2(pos.X + 10f, pos.Y + 1f),
                new Vector2(pos.X + width - 10f, pos.Y + 3f),
                ImGui.ColorConvertFloat4ToU32(new Vector4(accent.X, accent.Y, accent.Z, 0.75f)),
                2f);

            ImGui.PushStyleColor(ImGuiCol.Text, TextMuted);
            ImGui.TextUnformatted(label);
            ImGui.PopStyleColor();

            ImGui.PushStyleColor(ImGuiCol.Text, accent);
            ImGui.TextUnformatted(value);
            ImGui.PopStyleColor();

            ImGui.SameLine(0, 5f);
            ImGui.PushStyleColor(ImGuiCol.Text, TextDim);
            ImGui.TextUnformatted(sub);
            ImGui.PopStyleColor();
        }

        ImGui.EndChild();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(2);
    }

    public static bool DrawSemanticButton(string label, Vector4 bg, Vector4 hover, Vector4 border, Vector2 size, bool disabled = false)
    {
        ImGui.BeginDisabled(disabled);
        ImGui.PushStyleColor(ImGuiCol.Button, bg);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, bg);
        ImGui.PushStyleColor(ImGuiCol.Border, border);
        ImGui.PushStyleColor(ImGuiCol.Text, TextPrimary);
        var clicked = ImGui.Button(label, size);
        ImGui.PopStyleColor(5);
        ImGui.EndDisabled();
        return clicked;
    }

    public static void DrawColoredText(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
    }
}
