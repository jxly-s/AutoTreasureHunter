using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace QuickGoto.UI;

public sealed record ThemePreset(string Name, Vector3 Accent, Vector3 Bg);

/// <summary>
/// Dynamic theme engine for QuickGoto.
/// Scoped strictly to PreDraw/PostDraw so Dalamud and other plugins remain unaffected.
/// </summary>
internal static class QgTheme
{
    public static readonly ThemePreset[] Presets =
    [
        new("极光青", new Vector3(0.220f, 0.741f, 0.973f), new Vector3(0.047f, 0.067f, 0.106f)),
        new("曜夜紫", new Vector3(0.655f, 0.545f, 0.980f), new Vector3(0.063f, 0.051f, 0.114f)),
        new("翡翠绿", new Vector3(0.204f, 0.827f, 0.600f), new Vector3(0.039f, 0.075f, 0.067f)),
        new("琥珀金", new Vector3(0.984f, 0.749f, 0.141f), new Vector3(0.082f, 0.067f, 0.043f)),
        new("绯樱红", new Vector3(0.984f, 0.443f, 0.522f), new Vector3(0.086f, 0.047f, 0.063f)),
        new("银雾灰", new Vector3(0.714f, 0.769f, 0.847f), new Vector3(0.063f, 0.071f, 0.086f)),
        new("暗夜黑", new Vector3(0.840f, 0.865f, 0.900f), new Vector3(0.032f, 0.034f, 0.038f)),
        new("晴雪白", new Vector3(0.145f, 0.455f, 0.890f), new Vector3(0.950f, 0.958f, 0.972f)),
        new("炽焰橙", new Vector3(0.980f, 0.490f, 0.140f), new Vector3(0.088f, 0.052f, 0.035f)),
    ];

    public static bool IsLightTheme;

    // Core surfaces
    public static Vector4 BgWindow = new(0.047f, 0.067f, 0.106f, 0.96f);
    public static Vector4 BgHeader = new(0.063f, 0.090f, 0.141f, 1.00f);
    public static Vector4 BgCard = new(0.075f, 0.106f, 0.165f, 0.98f);
    public static Vector4 BgCardAlt = new(0.098f, 0.137f, 0.212f, 1.00f);
    public static Vector4 BgInput = new(0.039f, 0.055f, 0.090f, 1.00f);
    public static Vector4 BgInputHover = new(0.071f, 0.102f, 0.161f, 1.00f);
    public static Vector4 BgTerminal = new(0.027f, 0.039f, 0.067f, 1.00f);

    // Borders
    public static Vector4 BorderWindow = new(0.180f, 0.267f, 0.396f, 0.85f);
    public static Vector4 BorderCard = new(0.137f, 0.200f, 0.306f, 0.90f);
    public static Vector4 BorderSubtle = new(0.137f, 0.200f, 0.306f, 0.45f);

    // Accents
    public static Vector4 Cyan = new(0.220f, 0.741f, 0.973f, 1.00f);
    public static Vector4 CyanBright = new(0.490f, 0.827f, 0.988f, 1.00f);
    public static Vector4 CyanSoft = new(0.220f, 0.741f, 0.973f, 0.16f);
    public static Vector4 CyanBorder = new(0.220f, 0.741f, 0.973f, 0.50f);
    public static Vector4 CyanBg = new(0.094f, 0.376f, 0.553f, 1.00f);
    public static Vector4 CyanHover = new(0.125f, 0.478f, 0.690f, 1.00f);

    public static Vector4 Indigo = new(0.388f, 0.400f, 0.945f, 1.00f);
    public static Vector4 Emerald = new(0.204f, 0.827f, 0.600f, 1.00f);
    public static Vector4 EmeraldBg = new(0.114f, 0.478f, 0.333f, 1.00f);
    public static Vector4 EmeraldHover = new(0.153f, 0.580f, 0.408f, 1.00f);

    public static Vector4 Amber = new(0.984f, 0.749f, 0.141f, 1.00f);
    public static Vector4 Rose = new(0.984f, 0.443f, 0.522f, 1.00f);
    public static Vector4 RoseBg = new(0.580f, 0.165f, 0.220f, 1.00f);
    public static Vector4 RoseHover = new(0.710f, 0.212f, 0.278f, 1.00f);

    // Theme-derived quick capture button styles
    public static Vector4 CapturePrimaryBg = new(0.094f, 0.376f, 0.553f, 1.00f);
    public static Vector4 CapturePrimaryHover = new(0.125f, 0.478f, 0.690f, 1.00f);
    public static Vector4 CapturePrimaryBorder = new(0.220f, 0.741f, 0.973f, 0.65f);

    public static Vector4 CaptureSecondaryBg = new(0.110f, 0.255f, 0.420f, 1.00f);
    public static Vector4 CaptureSecondaryHover = new(0.145f, 0.330f, 0.530f, 1.00f);
    public static Vector4 CaptureSecondaryBorder = new(0.220f, 0.741f, 0.973f, 0.48f);

    public static Vector4 CaptureTertiaryBg = new(0.098f, 0.137f, 0.212f, 1.00f);
    public static Vector4 CaptureTertiaryHover = new(0.135f, 0.190f, 0.290f, 1.00f);
    public static Vector4 CaptureTertiaryBorder = new(0.220f, 0.741f, 0.973f, 0.34f);

    // Typography
    public static Vector4 TextPrimary = new(0.925f, 0.949f, 0.984f, 1.00f);
    public static Vector4 TextMuted = new(0.569f, 0.643f, 0.749f, 1.00f);
    public static Vector4 TextDim = new(0.404f, 0.475f, 0.580f, 1.00f);

    private const int PushedColorCount = 35;
    private const int PushedVarCount = 12;

    public static void ApplyConfig(Configuration config)
    {
        Vector3 accent;
        Vector3 bg;
        if (config.ThemePresetIndex >= 0 && config.ThemePresetIndex < Presets.Length)
        {
            var preset = Presets[config.ThemePresetIndex];
            accent = preset.Accent;
            bg = preset.Bg;
        }
        else
        {
            accent = Vector3.Clamp(new Vector3(config.CustomAccentR, config.CustomAccentG, config.CustomAccentB), Vector3.Zero, Vector3.One);
            bg = Vector3.Clamp(new Vector3(config.CustomBgR, config.CustomBgG, config.CustomBgB), Vector3.Zero, Vector3.One);
        }

        var bgLum = (bg.X * 0.299f) + (bg.Y * 0.587f) + (bg.Z * 0.114f);
        IsLightTheme = bgLum > 0.55f;

        var baseIndigo = new Vector3(0.388f, 0.400f, 0.945f);

        if (IsLightTheme)
        {
            BgWindow = new Vector4(bg, 0.97f);
            BgHeader = new Vector4(Vector3.Clamp(bg * 0.95f, Vector3.Zero, Vector3.One), 1.00f);
            BgCard = new Vector4(Vector3.Clamp(Vector3.Lerp(bg, Vector3.One, 0.68f), Vector3.Zero, Vector3.One), 0.98f);
            BgCardAlt = new Vector4(Vector3.Clamp(bg * 0.90f, Vector3.Zero, Vector3.One), 1.00f);
            BgInput = new Vector4(Vector3.Clamp(Vector3.Lerp(bg, Vector3.One, 0.88f), Vector3.Zero, Vector3.One), 1.00f);
            BgInputHover = new Vector4(Vector3.Clamp(bg * 0.94f, Vector3.Zero, Vector3.One), 1.00f);
            BgTerminal = new Vector4(Vector3.Clamp(bg * 0.92f, Vector3.Zero, Vector3.One), 1.00f);

            var borderCardRgb = Vector3.Clamp(bg * 0.76f + accent * 0.10f, Vector3.Zero, Vector3.One);
            var borderWinRgb = Vector3.Clamp(bg * 0.68f + accent * 0.16f, Vector3.Zero, Vector3.One);
            BorderWindow = new Vector4(borderWinRgb, 0.90f);
            BorderCard = new Vector4(borderCardRgb, 0.92f);
            BorderSubtle = new Vector4(borderCardRgb, 0.50f);

            TextPrimary = new Vector4(0.106f, 0.137f, 0.192f, 1.00f);
            TextMuted = new Vector4(0.325f, 0.380f, 0.467f, 1.00f);
            TextDim = new Vector4(0.475f, 0.525f, 0.608f, 1.00f);

            Cyan = new Vector4(accent, 1.00f);
            CyanBright = new Vector4(Vector3.Clamp(Vector3.Lerp(accent, Vector3.Zero, 0.18f), Vector3.Zero, Vector3.One), 1.00f);
            CyanSoft = new Vector4(accent, 0.14f);
            CyanBorder = new Vector4(accent, 0.55f);
            CyanBg = new Vector4(accent, 1.00f);
            CyanHover = new Vector4(Vector3.Clamp(Vector3.Lerp(accent, Vector3.Zero, 0.14f), Vector3.Zero, Vector3.One), 1.00f);

            var indigoRgb = Vector3.Clamp(Vector3.Lerp(accent, baseIndigo, 0.50f), Vector3.Zero, Vector3.One);
            Indigo = new Vector4(indigoRgb, 1.00f);

            Emerald = new Vector4(0.055f, 0.545f, 0.376f, 1.00f);
            EmeraldBg = new Vector4(0.086f, 0.620f, 0.435f, 1.00f);
            EmeraldHover = new Vector4(0.067f, 0.525f, 0.365f, 1.00f);

            Amber = new Vector4(0.710f, 0.455f, 0.035f, 1.00f);
            Rose = new Vector4(0.800f, 0.176f, 0.255f, 1.00f);
            RoseBg = new Vector4(0.855f, 0.235f, 0.310f, 1.00f);
            RoseHover = new Vector4(0.745f, 0.180f, 0.255f, 1.00f);

            CapturePrimaryBg = new Vector4(accent, 1.00f);
            CapturePrimaryHover = new Vector4(Vector3.Clamp(Vector3.Lerp(accent, Vector3.Zero, 0.14f), Vector3.Zero, Vector3.One), 1.00f);
            CapturePrimaryBorder = new Vector4(Vector3.Clamp(Vector3.Lerp(accent, Vector3.Zero, 0.22f), Vector3.Zero, Vector3.One), 0.72f);

            var secAccent = Vector3.Lerp(accent, indigoRgb, 0.35f);
            var secBgRgb = Vector3.Clamp(Vector3.Lerp(bg, secAccent, 0.24f), Vector3.Zero, Vector3.One);
            CaptureSecondaryBg = new Vector4(secBgRgb, 1.00f);
            CaptureSecondaryHover = new Vector4(Vector3.Clamp(Vector3.Lerp(bg, secAccent, 0.36f), Vector3.Zero, Vector3.One), 1.00f);
            CaptureSecondaryBorder = new Vector4(secAccent, 0.55f);

            var terBgRgb = Vector3.Clamp(Vector3.Lerp(bg, accent, 0.11f), Vector3.Zero, Vector3.One);
            CaptureTertiaryBg = new Vector4(terBgRgb, 1.00f);
            CaptureTertiaryHover = new Vector4(Vector3.Clamp(Vector3.Lerp(bg, accent, 0.20f), Vector3.Zero, Vector3.One), 1.00f);
            CaptureTertiaryBorder = new Vector4(borderCardRgb, 0.95f);
        }
        else
        {
            BgWindow = new Vector4(bg, 0.96f);
            BgHeader = new Vector4(Vector3.Clamp(bg * 1.32f + new Vector3(0.014f), Vector3.Zero, Vector3.One), 1.00f);
            BgCard = new Vector4(Vector3.Clamp(bg * 1.52f + new Vector3(0.020f), Vector3.Zero, Vector3.One), 0.98f);
            BgCardAlt = new Vector4(Vector3.Clamp(bg * 1.95f + new Vector3(0.042f), Vector3.Zero, Vector3.One), 1.00f);
            BgInput = new Vector4(Vector3.Clamp(bg * 0.82f + new Vector3(0.006f), Vector3.Zero, Vector3.One), 1.00f);
            BgInputHover = new Vector4(Vector3.Clamp(bg * 1.45f + new Vector3(0.022f), Vector3.Zero, Vector3.One), 1.00f);
            BgTerminal = new Vector4(Vector3.Clamp(bg * 0.60f + new Vector3(0.004f), Vector3.Zero, Vector3.One), 1.00f);

            var borderCardRgb = Vector3.Clamp(bg * 2.10f + accent * 0.16f + new Vector3(0.055f), Vector3.Zero, Vector3.One);
            var borderWinRgb = Vector3.Clamp(bg * 2.55f + accent * 0.24f + new Vector3(0.070f), Vector3.Zero, Vector3.One);
            BorderWindow = new Vector4(borderWinRgb, 0.85f);
            BorderCard = new Vector4(borderCardRgb, 0.90f);
            BorderSubtle = new Vector4(borderCardRgb, 0.48f);

            TextPrimary = new Vector4(0.925f, 0.949f, 0.984f, 1.00f);
            TextMuted = new Vector4(0.569f, 0.643f, 0.749f, 1.00f);
            TextDim = new Vector4(0.404f, 0.475f, 0.580f, 1.00f);

            Cyan = new Vector4(accent, 1.00f);
            CyanBright = new Vector4(Vector3.Clamp(Vector3.Lerp(accent, Vector3.One, 0.35f), Vector3.Zero, Vector3.One), 1.00f);
            CyanSoft = new Vector4(accent, 0.16f);
            CyanBorder = new Vector4(accent, 0.50f);
            CyanBg = new Vector4(Vector3.Clamp(Vector3.Lerp(bg, accent, 0.48f) * 0.95f + new Vector3(0.012f), Vector3.Zero, Vector3.One), 1.00f);
            CyanHover = new Vector4(Vector3.Clamp(Vector3.Lerp(bg, accent, 0.62f) + new Vector3(0.015f), Vector3.Zero, Vector3.One), 1.00f);

            var indigoRgb = Vector3.Clamp(Vector3.Lerp(accent, baseIndigo, 0.55f), Vector3.Zero, Vector3.One);
            Indigo = new Vector4(indigoRgb, 1.00f);

            Emerald = new Vector4(0.204f, 0.827f, 0.600f, 1.00f);
            EmeraldBg = new Vector4(0.114f, 0.478f, 0.333f, 1.00f);
            EmeraldHover = new Vector4(0.153f, 0.580f, 0.408f, 1.00f);

            Amber = new Vector4(0.984f, 0.749f, 0.141f, 1.00f);
            Rose = new Vector4(0.984f, 0.443f, 0.522f, 1.00f);
            RoseBg = new Vector4(0.580f, 0.165f, 0.220f, 1.00f);
            RoseHover = new Vector4(0.710f, 0.212f, 0.278f, 1.00f);

            var priRgb = Vector3.Clamp(Vector3.Lerp(bg, accent, 0.58f) + new Vector3(0.015f), Vector3.Zero, Vector3.One);
            CapturePrimaryBg = new Vector4(priRgb, 1.00f);
            CapturePrimaryHover = new Vector4(Vector3.Clamp(Vector3.Lerp(bg, accent, 0.72f) + new Vector3(0.020f), Vector3.Zero, Vector3.One), 1.00f);
            CapturePrimaryBorder = new Vector4(accent, 0.68f);

            var secAccent = Vector3.Lerp(accent, indigoRgb, 0.36f);
            var secRgb = Vector3.Clamp(Vector3.Lerp(bg, secAccent, 0.40f) + new Vector3(0.024f), Vector3.Zero, Vector3.One);
            CaptureSecondaryBg = new Vector4(secRgb, 1.00f);
            CaptureSecondaryHover = new Vector4(Vector3.Clamp(Vector3.Lerp(bg, secAccent, 0.54f) + new Vector3(0.030f), Vector3.Zero, Vector3.One), 1.00f);
            CaptureSecondaryBorder = new Vector4(secAccent, 0.52f);

            var cardAltRgb = new Vector3(BgCardAlt.X, BgCardAlt.Y, BgCardAlt.Z);
            var terRgb = Vector3.Clamp(Vector3.Lerp(cardAltRgb, accent, 0.15f), Vector3.Zero, Vector3.One);
            CaptureTertiaryBg = new Vector4(terRgb, 1.00f);
            CaptureTertiaryHover = new Vector4(Vector3.Clamp(Vector3.Lerp(cardAltRgb, accent, 0.28f) + new Vector3(0.018f), Vector3.Zero, Vector3.One), 1.00f);
            CaptureTertiaryBorder = new Vector4(accent, 0.36f);
        }
    }

    public static void Push(float bgAlpha = 0.96f)
    {
        var winBg = new Vector4(BgWindow.X, BgWindow.Y, BgWindow.Z, Math.Clamp(bgAlpha, 0.25f, 1.0f));
        var cardAltVec = new Vector3(BgCardAlt.X, BgCardAlt.Y, BgCardAlt.Z);
        var cyanVec = new Vector3(Cyan.X, Cyan.Y, Cyan.Z);

        Vector3 btnHoverRgb;
        Vector3 btnActiveRgb;
        Vector3 scrollGrabRgb;
        Vector3 scrollHoverRgb;
        Vector4 tableRowAlt;

        if (IsLightTheme)
        {
            btnHoverRgb = Vector3.Clamp(Vector3.Lerp(cardAltVec * 0.93f, cyanVec, 0.10f), Vector3.Zero, Vector3.One);
            btnActiveRgb = Vector3.Clamp(Vector3.Lerp(cardAltVec * 0.87f, cyanVec, 0.16f), Vector3.Zero, Vector3.One);
            scrollGrabRgb = Vector3.Clamp(new Vector3(BorderCard.X, BorderCard.Y, BorderCard.Z) * 0.88f, Vector3.Zero, Vector3.One);
            scrollHoverRgb = Vector3.Clamp(new Vector3(BorderWindow.X, BorderWindow.Y, BorderWindow.Z) * 0.82f, Vector3.Zero, Vector3.One);
            tableRowAlt = new Vector4(0f, 0f, 0f, 0.03f);
        }
        else
        {
            btnHoverRgb = Vector3.Clamp(cardAltVec * 1.32f + cyanVec * 0.08f + new Vector3(0.018f), Vector3.Zero, Vector3.One);
            btnActiveRgb = Vector3.Clamp(cardAltVec * 1.15f + cyanVec * 0.05f + new Vector3(0.010f), Vector3.Zero, Vector3.One);
            scrollGrabRgb = Vector3.Clamp(new Vector3(BorderCard.X, BorderCard.Y, BorderCard.Z) * 1.35f, Vector3.Zero, Vector3.One);
            scrollHoverRgb = Vector3.Clamp(new Vector3(BorderWindow.X, BorderWindow.Y, BorderWindow.Z) * 1.35f, Vector3.Zero, Vector3.One);
            tableRowAlt = new Vector4(1f, 1f, 1f, 0.025f);
        }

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
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(btnHoverRgb, 1.00f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(btnActiveRgb, 1.00f));

        ImGui.PushStyleColor(ImGuiCol.Header, CyanSoft);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, new Vector4(Cyan.X, Cyan.Y, Cyan.Z, 0.26f));
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, new Vector4(Cyan.X, Cyan.Y, Cyan.Z, 0.34f));

        ImGui.PushStyleColor(ImGuiCol.CheckMark, CyanBright);
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, Cyan);
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, CyanBright);

        ImGui.PushStyleColor(ImGuiCol.Separator, BorderSubtle);
        ImGui.PushStyleColor(ImGuiCol.SeparatorHovered, CyanBorder);
        ImGui.PushStyleColor(ImGuiCol.SeparatorActive, Cyan);

        ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, BgTerminal);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, new Vector4(scrollGrabRgb, 0.90f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, new Vector4(scrollHoverRgb, 1.00f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, Cyan);

        ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, BgCardAlt);
        ImGui.PushStyleColor(ImGuiCol.TableBorderStrong, BorderCard);
        ImGui.PushStyleColor(ImGuiCol.TableBorderLight, BorderSubtle);
        ImGui.PushStyleColor(ImGuiCol.TableRowBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.TableRowBgAlt, tableRowAlt);

        ImGui.PushStyleColor(ImGuiCol.ResizeGrip, new Vector4(Cyan.X, Cyan.Y, Cyan.Z, 0.25f));
        ImGui.PushStyleColor(ImGuiCol.ResizeGripHovered, new Vector4(Cyan.X, Cyan.Y, Cyan.Z, 0.65f));
        ImGui.PushStyleColor(ImGuiCol.ResizeGripActive, CyanBright);

        ImGui.PushStyleColor(ImGuiCol.DragDropTarget, Vector4.Zero);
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
        var leftCol = ImGui.ColorConvertFloat4ToU32(new Vector4(Cyan.X, Cyan.Y, Cyan.Z, 0.95f));
        var rightCol = ImGui.ColorConvertFloat4ToU32(new Vector4(Indigo.X, Indigo.Y, Indigo.Z, 0.90f));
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
        Action? drawRightControls = null,
        bool isCollapsed = false,
        Action? onToggleCollapse = null)
    {
        var draw = ImGui.GetWindowDrawList();
        var cursor = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var rowTopY = cursor.Y + 1f;

        ImGui.SetCursorScreenPos(new Vector2(cursor.X + 38f, rowTopY + 2f));
        ImGui.BeginGroup();
        ImGui.PushStyleColor(ImGuiCol.Text, TextPrimary);
        ImGui.TextUnformatted(title);
        ImGui.PopStyleColor();
        ImGui.SameLine(0, 8f);
        ImGui.SetCursorScreenPos(new Vector2(ImGui.GetCursorScreenPos().X, rowTopY));
        DrawPillBadge(versionTag, CyanBright, CyanSoft);

        var badgeBottomY = rowTopY + ImGui.GetTextLineHeight() + 4f;
        ImGui.SetCursorScreenPos(new Vector2(cursor.X + 38f, badgeBottomY + 2f));
        ImGui.PushStyleColor(ImGuiCol.Text, TextMuted);
        ImGui.TextUnformatted(subtitle);
        ImGui.PopStyleColor();
        ImGui.EndGroup();

        var groupMaxY = ImGui.GetItemRectMax().Y;
        var headerBottomY = MathF.Max(cursor.Y + 42f, groupMaxY + 8f);

        // Orbit compass emblem centered vertically in header
        var center = new Vector2(cursor.X + 15f, (cursor.Y + headerBottomY - 2f) * 0.5f);
        draw.AddCircleFilled(center, 15f, ImGui.ColorConvertFloat4ToU32(new Vector4(Cyan.X, Cyan.Y, Cyan.Z, 0.14f)));
        draw.AddCircle(center, 15f, ImGui.ColorConvertFloat4ToU32(CyanBorder), 24, 1.2f);
        draw.AddTriangleFilled(
            new Vector2(center.X, center.Y - 7f),
            new Vector2(center.X + 5.5f, center.Y + 5f),
            new Vector2(center.X - 5.5f, center.Y + 5f),
            ImGui.ColorConvertFloat4ToU32(CyanBright));
        draw.AddCircleFilled(new Vector2(center.X, center.Y + 1f), 2.2f, ImGui.ColorConvertFloat4ToU32(BgHeader));

        var rightBtnY = cursor.Y + MathF.Max(4f, (headerBottomY - cursor.Y - 28f) * 0.5f);
        var closeBtnX = cursor.X + width - 28f;
        var subtleBtnBg = IsLightTheme ? new Vector4(0f, 0f, 0f, 0.04f) : new Vector4(1f, 1f, 1f, 0.04f);

        if (drawRightControls != null)
        {
            var rightOffset = onToggleCollapse != null ? 130f : 96f;
            ImGui.SetCursorScreenPos(new Vector2(closeBtnX - rightOffset, rightBtnY));
            drawRightControls();
        }

        if (onToggleCollapse != null)
        {
            var collapseBtnX = closeBtnX - 34f;
            ImGui.SetCursorScreenPos(new Vector2(collapseBtnX, rightBtnY));
            ImGui.PushStyleColor(ImGuiCol.Button, subtleBtnBg);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, CyanSoft);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, CyanBg);
            ImGui.PushStyleColor(ImGuiCol.Border, BorderSubtle);
            var toggled = ImGui.Button("##QG_CollapseBtn", new Vector2(28f, 28f));
            var cMin = ImGui.GetItemRectMin();
            var cMax = ImGui.GetItemRectMax();
            var cCenter = (cMin + cMax) * 0.5f;
            var cHovered = ImGui.IsItemHovered();
            var chevCol = ImGui.ColorConvertFloat4ToU32(cHovered ? TextPrimary : TextMuted);
            if (isCollapsed)
            {
                draw.AddLine(new Vector2(cCenter.X - 4.8f, cCenter.Y - 2.0f), new Vector2(cCenter.X, cCenter.Y + 2.8f), chevCol, 1.7f);
                draw.AddLine(new Vector2(cCenter.X, cCenter.Y + 2.8f), new Vector2(cCenter.X + 4.8f, cCenter.Y - 2.0f), chevCol, 1.7f);
            }
            else
            {
                draw.AddLine(new Vector2(cCenter.X - 4.8f, cCenter.Y + 2.2f), new Vector2(cCenter.X, cCenter.Y - 2.6f), chevCol, 1.7f);
                draw.AddLine(new Vector2(cCenter.X, cCenter.Y - 2.6f), new Vector2(cCenter.X + 4.8f, cCenter.Y + 2.2f), chevCol, 1.7f);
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

        ImGui.SetCursorScreenPos(new Vector2(closeBtnX, rightBtnY));
        ImGui.PushStyleColor(ImGuiCol.Button, subtleBtnBg);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, RoseBg);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, RoseHover);
        ImGui.PushStyleColor(ImGuiCol.Border, BorderSubtle);
        var closed = ImGui.Button("##QG_CloseBtn", new Vector2(28f, 28f));
        var btnMin = ImGui.GetItemRectMin();
        var btnMax = ImGui.GetItemRectMax();
        var btnCenter = (btnMin + btnMax) * 0.5f;
        var closeHovered = ImGui.IsItemHovered();
        var xCol = ImGui.ColorConvertFloat4ToU32(closeHovered ? new Vector4(0.98f, 0.98f, 0.99f, 1f) : TextMuted);
        draw.AddLine(new Vector2(btnCenter.X - 4.5f, btnCenter.Y - 4.5f), new Vector2(btnCenter.X + 4.5f, btnCenter.Y + 4.5f), xCol, 1.6f);
        draw.AddLine(new Vector2(btnCenter.X + 4.5f, btnCenter.Y - 4.5f), new Vector2(btnCenter.X - 4.5f, btnCenter.Y + 4.5f), xCol, 1.6f);
        ImGui.PopStyleColor(4);
        if (closed)
        {
            onClose();
        }

        if (!isCollapsed)
        {
            draw.AddLine(
                new Vector2(cursor.X, headerBottomY),
                new Vector2(cursor.X + width, headerBottomY),
                ImGui.ColorConvertFloat4ToU32(BorderSubtle),
                1f);
            ImGui.SetCursorScreenPos(new Vector2(cursor.X, headerBottomY + 6f));
        }
        else
        {
            ImGui.SetCursorScreenPos(new Vector2(cursor.X, headerBottomY));
        }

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
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(Cyan.X, Cyan.Y, Cyan.Z, 0.22f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(Cyan.X, Cyan.Y, Cyan.Z, 0.28f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(Cyan.X, Cyan.Y, Cyan.Z, 0.34f));
                    ImGui.PushStyleColor(ImGuiCol.Border, CyanBorder);
                    ImGui.PushStyleColor(ImGuiCol.Text, CyanBright);
                }
                else
                {
                    var tabHover = IsLightTheme ? new Vector4(0f, 0f, 0f, 0.05f) : new Vector4(1f, 1f, 1f, 0.05f);
                    var tabActive = IsLightTheme ? new Vector4(0f, 0f, 0f, 0.09f) : new Vector4(1f, 1f, 1f, 0.08f);
                    ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, tabHover);
                    ImGui.PushStyleColor(ImGuiCol.ButtonActive, tabActive);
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

    public static void DrawPillBadge(string text, Vector4 textColor, Vector4 bgColor, bool withDot = false, float alignHeight = 0f)
    {
        var draw = ImGui.GetWindowDrawList();
        var textSize = ImGui.CalcTextSize(text);
        var padX = 7f;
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

    public static void EndCard()
    {
        ImGui.EndChild();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(2);
    }

    public static void DrawCardTitle(string title, Vector4? accent = null, bool alignToFrame = false)
    {
        var color = accent ?? Cyan;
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

    public static bool DrawSemanticButton(string label, Vector4 bg, Vector4 hover, Vector4 border, Vector2 size, bool disabled = false)
    {
        var lum = (bg.X * 0.299f) + (bg.Y * 0.587f) + (bg.Z * 0.114f);
        var textCol = bg.W < 0.25f
            ? TextPrimary
            : lum > 0.55f
                ? new Vector4(0.09f, 0.11f, 0.15f, 1.00f)
                : new Vector4(0.96f, 0.97f, 0.99f, 1.00f);

        ImGui.BeginDisabled(disabled);
        ImGui.PushStyleColor(ImGuiCol.Button, bg);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, bg);
        ImGui.PushStyleColor(ImGuiCol.Border, border);
        ImGui.PushStyleColor(ImGuiCol.Text, textCol);
        var clicked = ImGui.Button(label, size);
        ImGui.PopStyleColor(5);
        ImGui.EndDisabled();
        return clicked;
    }

    public static void DrawCustomDropHighlight(Vector2 min, Vector2 max, float rounding = 7f)
    {
        min += new Vector2(1.5f, 1.5f);
        max -= new Vector2(1.5f, 1.5f);
        if (max.X <= min.X + 6f || max.Y <= min.Y + 6f)
        {
            return;
        }

        var draw = ImGui.GetWindowDrawList();
        var fillAlpha = IsLightTheme ? 0.18f : 0.22f;
        var fillCol = ImGui.ColorConvertFloat4ToU32(new Vector4(Cyan.X, Cyan.Y, Cyan.Z, fillAlpha));
        var borderCol = ImGui.ColorConvertFloat4ToU32(CyanBright);

        draw.AddRectFilled(min, max, fillCol, rounding);
        draw.AddRect(min, max, borderCol, rounding, ImDrawFlags.None, 1.6f);

        var barTop = min.Y + 4f;
        var barBottom = max.Y - 4f;
        if (barBottom > barTop + 2f)
        {
            draw.AddRectFilled(
                new Vector2(min.X + 2.5f, barTop),
                new Vector2(min.X + 5.5f, barBottom),
                borderCol,
                1.5f);
        }
    }

    public static bool InputTextWithClear(string id, string hint, ref string value, uint maxLength, float width)
    {
        var maxLen = (int)Math.Min(maxLength, int.MaxValue);
        if (string.IsNullOrEmpty(value))
        {
            ImGui.SetNextItemWidth(width);
            return ImGui.InputTextWithHint(id, hint, ref value, maxLen);
        }

        var btnSize = ImGui.GetFrameHeight();
        var baseW = width <= 0f ? ImGui.GetContentRegionAvail().X : width;
        var inputW = MathF.Max(60f, baseW - btnSize - 4f);
        ImGui.SetNextItemWidth(inputW);
        var changed = ImGui.InputTextWithHint(id, hint, ref value, maxLen);

        ImGui.SameLine(0, 4f);
        var clicked = ImGui.Button($"##clr_{id}", new Vector2(btnSize, btnSize));
        var bMin = ImGui.GetItemRectMin();
        var bMax = ImGui.GetItemRectMax();
        var bCenter = (bMin + bMax) * 0.5f;
        var bHovered = ImGui.IsItemHovered();
        var xCol = ImGui.ColorConvertFloat4ToU32(bHovered ? TextPrimary : TextMuted);
        var draw = ImGui.GetWindowDrawList();
        var r = MathF.Max(3.2f, MathF.Min(4.5f, btnSize * 0.16f));
        draw.AddLine(new Vector2(bCenter.X - r, bCenter.Y - r), new Vector2(bCenter.X + r, bCenter.Y + r), xCol, 1.5f);
        draw.AddLine(new Vector2(bCenter.X + r, bCenter.Y - r), new Vector2(bCenter.X - r, bCenter.Y + r), xCol, 1.5f);

        if (bHovered)
        {
            ImGui.SetTooltip("清空搜索");
        }

        if (clicked)
        {
            value = string.Empty;
            changed = true;
        }

        return changed;
    }

    public static void DrawColoredText(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
    }

    public static void DrawFloatingToast(string message, Vector4 accentColor)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var winPos = ImGui.GetWindowPos();
        var winSize = ImGui.GetWindowSize();
        if (winSize.X < 40f || winSize.Y < 40f)
        {
            return;
        }

        var textSize = ImGui.CalcTextSize(message);
        const float padX = 12f;
        const float padY = 6f;
        const float dotAreaW = 14f;
        var maxToastW = MathF.Max(48f, winSize.X - 24f);
        var desiredW = dotAreaW + textSize.X + padX * 2f;
        var toastW = MathF.Min(maxToastW, desiredW);
        var toastH = MathF.Max(26f, textSize.Y + padY * 2f);

        var minX = winPos.X + (winSize.X - toastW) * 0.5f;
        var maxY = winPos.Y + winSize.Y - 14f;
        var minY = maxY - toastH;
        var min = new Vector2(minX, minY);
        var max = new Vector2(minX + toastW, maxY);

        var draw = ImGui.GetForegroundDrawList();
        draw.PushClipRect(winPos, winPos + winSize, true);

        var bgCol = new Vector4(BgHeader.X, BgHeader.Y, BgHeader.Z, 0.95f);
        var borderCol = new Vector4(accentColor.X, accentColor.Y, accentColor.Z, 0.85f);
        var rounding = MathF.Min(13f, toastH * 0.5f);

        draw.AddRectFilled(min, max, ImGui.ColorConvertFloat4ToU32(bgCol), rounding);
        draw.AddRect(min, max, ImGui.ColorConvertFloat4ToU32(borderCol), rounding, 0, 1.2f);

        var dotCenter = new Vector2(min.X + padX + 3.5f, (min.Y + max.Y) * 0.5f);
        draw.AddCircleFilled(dotCenter, 3.6f, ImGui.ColorConvertFloat4ToU32(accentColor));

        var textStartX = min.X + padX + dotAreaW;
        var textMaxX = max.X - padX;
        if (textMaxX > textStartX + 4f)
        {
            draw.PushClipRect(new Vector2(textStartX, min.Y), new Vector2(textMaxX, max.Y), true);
            draw.AddText(
                ImGui.GetFont(),
                ImGui.GetFontSize(),
                new Vector2(textStartX, min.Y + (toastH - textSize.Y) * 0.5f),
                ImGui.ColorConvertFloat4ToU32(TextPrimary),
                message);
            draw.PopClipRect();
        }

        draw.PopClipRect();
    }
}
