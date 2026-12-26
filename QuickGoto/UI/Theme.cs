using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace QuickGoto.UI;

/// <summary>
/// Standalone Obsidian + Aurora Cyan theme for QuickGoto.
/// Scoped strictly to PreDraw/PostDraw so Dalamud and other plugins remain unaffected.
/// </summary>
internal static class QgTheme
{
    // Core surfaces
    public static readonly Vector4 BgWindow = new(0.047f, 0.067f, 0.106f, 0.96f);       // #0C111B
    public static readonly Vector4 BgHeader = new(0.063f, 0.090f, 0.141f, 1.00f);       // #101724
    public static readonly Vector4 BgCard = new(0.075f, 0.106f, 0.165f, 0.98f);         // #131B2A
    public static readonly Vector4 BgCardAlt = new(0.098f, 0.137f, 0.212f, 1.00f);      // #192336
    public static readonly Vector4 BgInput = new(0.039f, 0.055f, 0.090f, 1.00f);        // #0A0E17
    public static readonly Vector4 BgInputHover = new(0.071f, 0.102f, 0.161f, 1.00f);
    public static readonly Vector4 BgTerminal = new(0.027f, 0.039f, 0.067f, 1.00f);     // #070A11

    // Borders
    public static readonly Vector4 BorderWindow = new(0.180f, 0.267f, 0.396f, 0.85f);
    public static readonly Vector4 BorderCard = new(0.137f, 0.200f, 0.306f, 0.90f);
    public static readonly Vector4 BorderSubtle = new(0.137f, 0.200f, 0.306f, 0.45f);

    // Accents
    public static readonly Vector4 Cyan = new(0.220f, 0.741f, 0.973f, 1.00f);           // #38BDF8
    public static readonly Vector4 CyanBright = new(0.490f, 0.827f, 0.988f, 1.00f);     // #7DD3FC
    public static readonly Vector4 CyanSoft = new(0.220f, 0.741f, 0.973f, 0.16f);
    public static readonly Vector4 CyanBorder = new(0.220f, 0.741f, 0.973f, 0.50f);
    public static readonly Vector4 CyanBg = new(0.094f, 0.376f, 0.553f, 1.00f);
    public static readonly Vector4 CyanHover = new(0.125f, 0.478f, 0.690f, 1.00f);

    public static readonly Vector4 Indigo = new(0.388f, 0.400f, 0.945f, 1.00f);         // #6366F1
    public static readonly Vector4 Emerald = new(0.204f, 0.827f, 0.600f, 1.00f);
    public static readonly Vector4 EmeraldBg = new(0.114f, 0.478f, 0.333f, 1.00f);
    public static readonly Vector4 EmeraldHover = new(0.153f, 0.580f, 0.408f, 1.00f);

    public static readonly Vector4 Amber = new(0.984f, 0.749f, 0.141f, 1.00f);
    public static readonly Vector4 Rose = new(0.984f, 0.443f, 0.522f, 1.00f);
    public static readonly Vector4 RoseBg = new(0.580f, 0.165f, 0.220f, 1.00f);
    public static readonly Vector4 RoseHover = new(0.710f, 0.212f, 0.278f, 1.00f);

    // Typography
    public static readonly Vector4 TextPrimary = new(0.925f, 0.949f, 0.984f, 1.00f);
    public static readonly Vector4 TextMuted = new(0.569f, 0.643f, 0.749f, 1.00f);
    public static readonly Vector4 TextDim = new(0.404f, 0.475f, 0.580f, 1.00f);

    private const int PushedColorCount = 34;
    private const int PushedVarCount = 12;

    public static void Push(float bgAlpha = 0.96f)
    {
        var winBg = new Vector4(BgWindow.X, BgWindow.Y, BgWindow.Z, Math.Clamp(bgAlpha, 0.25f, 1.0f));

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

        ImGui.PushStyleColor(ImGuiCol.WindowBg, winBg);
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
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.145f, 0.204f, 0.306f, 1.00f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.114f, 0.161f, 0.247f, 1.00f));

        ImGui.PushStyleColor(ImGuiCol.Header, CyanSoft);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, new Vector4(0.220f, 0.741f, 0.973f, 0.26f));
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, new Vector4(0.220f, 0.741f, 0.973f, 0.34f));

        ImGui.PushStyleColor(ImGuiCol.CheckMark, CyanBright);
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, Cyan);
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, CyanBright);

        ImGui.PushStyleColor(ImGuiCol.Separator, BorderSubtle);
        ImGui.PushStyleColor(ImGuiCol.SeparatorHovered, CyanBorder);
        ImGui.PushStyleColor(ImGuiCol.SeparatorActive, Cyan);

        ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, BgTerminal);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, new Vector4(0.20f, 0.29f, 0.42f, 0.90f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, new Vector4(0.28f, 0.40f, 0.56f, 1.00f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, Cyan);

        ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, new Vector4(0.094f, 0.133f, 0.208f, 1.00f));
        ImGui.PushStyleColor(ImGuiCol.TableBorderStrong, BorderCard);
        ImGui.PushStyleColor(ImGuiCol.TableBorderLight, BorderSubtle);
        ImGui.PushStyleColor(ImGuiCol.TableRowBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.TableRowBgAlt, new Vector4(1f, 1f, 1f, 0.025f));

        ImGui.PushStyleColor(ImGuiCol.ResizeGrip, new Vector4(0.220f, 0.741f, 0.973f, 0.25f));
        ImGui.PushStyleColor(ImGuiCol.ResizeGripHovered, new Vector4(0.220f, 0.741f, 0.973f, 0.65f));
        ImGui.PushStyleColor(ImGuiCol.ResizeGripActive, CyanBright);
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
        var leftCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.220f, 0.741f, 0.973f, 0.95f));
        var rightCol = ImGui.ColorConvertFloat4ToU32(new Vector4(0.388f, 0.400f, 0.945f, 0.90f));
        draw.AddRectFilledMultiColor(
            new Vector2(pos.X + 10f, pos.Y + 1f),
            new Vector2(pos.X + size.X - 10f, pos.Y + 3f),
            leftCol,
            rightCol,
            rightCol,
            leftCol);
    }

    public static bool DrawCustomHeader(string title, string versionTag, string subtitle, Action onClose)
    {
        var draw = ImGui.GetWindowDrawList();
        var cursor = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;

        // Orbit compass emblem
        var center = new Vector2(cursor.X + 15f, cursor.Y + 18f);
        draw.AddCircleFilled(center, 15f, ImGui.ColorConvertFloat4ToU32(new Vector4(0.220f, 0.741f, 0.973f, 0.14f)));
        draw.AddCircle(center, 15f, ImGui.ColorConvertFloat4ToU32(CyanBorder), 24, 1.2f);
        draw.AddTriangleFilled(
            new Vector2(center.X, center.Y - 7f),
            new Vector2(center.X + 5.5f, center.Y + 5f),
            new Vector2(center.X - 5.5f, center.Y + 5f),
            ImGui.ColorConvertFloat4ToU32(CyanBright));
        draw.AddCircleFilled(new Vector2(center.X, center.Y + 1f), 2.2f, ImGui.ColorConvertFloat4ToU32(BgHeader));

        ImGui.SetCursorScreenPos(new Vector2(cursor.X + 38f, cursor.Y + 1f));
        ImGui.BeginGroup();
        ImGui.PushStyleColor(ImGuiCol.Text, TextPrimary);
        ImGui.TextUnformatted(title);
        ImGui.PopStyleColor();
        ImGui.SameLine(0, 8f);
        DrawPillBadge(versionTag, CyanBright, CyanSoft);
        ImGui.PushStyleColor(ImGuiCol.Text, TextMuted);
        ImGui.TextUnformatted(subtitle);
        ImGui.PopStyleColor();
        ImGui.EndGroup();

        ImGui.SetCursorScreenPos(new Vector2(cursor.X + width - 30f, cursor.Y + 4f));
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(1f, 1f, 1f, 0.04f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, RoseBg);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, RoseHover);
        ImGui.PushStyleColor(ImGuiCol.Border, BorderSubtle);
        var closed = ImGui.Button("##QG_CloseBtn", new Vector2(28f, 28f));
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
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.220f, 0.741f, 0.973f, 0.22f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.220f, 0.741f, 0.973f, 0.28f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.220f, 0.741f, 0.973f, 0.34f));
                    ImGui.PushStyleColor(ImGuiCol.Border, CyanBorder);
                    ImGui.PushStyleColor(ImGuiCol.Text, CyanBright);
                }
                else
                {
                    ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(1f, 1f, 1f, 0.05f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(1f, 1f, 1f, 0.08f));
                    ImGui.PushStyleColor(ImGuiCol.Border, Vector4.Zero);
                    ImGui.PushStyleColor(ImGuiCol.Text, TextMuted);
                }

                if (ImGui.Button($"{labels[i]}##qgtab_{i}", new Vector2(tabWidth, 28f)))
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

    public static void DrawPillBadge(string text, Vector4 textColor, Vector4 bgColor, bool withDot = false)
    {
        var draw = ImGui.GetWindowDrawList();
        var textSize = ImGui.CalcTextSize(text);
        var padX = 7f;
        var padY = 2f;
        var dotExtra = withDot ? 11f : 0f;
        var pos = ImGui.GetCursorScreenPos();
        var totalW = textSize.X + padX * 2f + dotExtra;
        var totalH = textSize.Y + padY * 2f;
        var rectMax = new Vector2(pos.X + totalW, pos.Y + totalH);
        var borderCol = new Vector4(textColor.X, textColor.Y, textColor.Z, 0.40f);

        draw.AddRectFilled(pos, rectMax, ImGui.ColorConvertFloat4ToU32(bgColor), 99f);
        draw.AddRect(pos, rectMax, ImGui.ColorConvertFloat4ToU32(borderCol), 99f, ImDrawFlags.None, 1f);
        if (withDot)
        {
            var dotCenter = new Vector2(pos.X + padX + 3.2f, pos.Y + totalH * 0.5f);
            draw.AddCircleFilled(dotCenter, 3.2f, ImGui.ColorConvertFloat4ToU32(textColor));
        }

        draw.AddText(new Vector2(pos.X + padX + dotExtra, pos.Y + padY), ImGui.ColorConvertFloat4ToU32(textColor), text);
        ImGui.Dummy(new Vector2(totalW, totalH));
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

    public static void EndCard()
    {
        ImGui.EndChild();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(2);
    }

    public static void DrawCardTitle(string title, Vector4? accent = null)
    {
        var color = accent ?? Cyan;
        var draw = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        draw.AddRectFilled(
            new Vector2(pos.X, pos.Y + 3f),
            new Vector2(pos.X + 3f, pos.Y + ImGui.GetTextLineHeight() - 2f),
            ImGui.ColorConvertFloat4ToU32(color),
            2f);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 9f);
        ImGui.PushStyleColor(ImGuiCol.Text, TextPrimary);
        ImGui.TextUnformatted(title);
        ImGui.PopStyleColor();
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
