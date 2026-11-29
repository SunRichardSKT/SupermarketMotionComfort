using System.Collections.Generic;
using UnityEngine;

namespace SupermarketMotionComfort
{
    internal sealed partial class StoreAnalyzer
    {
        private const float PanelWidth = 1180f;
        private const float PanelHeight = 724f;
        private static readonly int[] TabOrder = { 0, 1, 2, 6, 3, 4, 5 };
        private static readonly Color Background = new Color32(14, 20, 28, 255);
        private static readonly Color Sidebar = new Color32(20, 30, 41, 255);
        private static readonly Color Border = new Color32(43, 62, 80, 255);
        private static readonly Color Foreground = new Color32(237, 245, 248, 255);
        private static readonly Color Muted = new Color32(172, 192, 205, 255);
        private static readonly Color Accent = new Color32(113, 226, 186, 255);
        private readonly List<Texture2D> themeTextures = new List<Texture2D>();
        private GUIStyle nav, selectedNav, primary, card, title, tabTitle, caption;
        private readonly Vector2[] tabScroll = new Vector2[Tabs.Length];
        private readonly int[] tabPages = new int[Tabs.Length];
        private readonly string[] tabFilters = new string[Tabs.Length];

        private void BuildTheme(GUISkin original)
        {
            font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei" }, 16);
            skin = UnityEngine.Object.Instantiate(original);
            if (font)
                skin.font = font;
            skin.label.fontSize = 15;
            skin.label.normal.textColor = Foreground;
            skin.button.fontSize = 14;
            skin.button.padding = new RectOffset(10, 10, 6, 6);

            var normal = Texture(new Color32(37, 52, 66, 255));
            var hover = Texture(new Color32(51, 72, 90, 255));
            var pressed = Texture(new Color32(36, 100, 95, 255));
            var sheet = Texture(new Color32(24, 36, 49, 255));
            var green = Texture(new Color32(25, 111, 89, 255));
            var brightGreen = Texture(new Color32(31, 135, 108, 255));
            StyleButton(skin.button, normal, hover, pressed);
            StyleButton(skin.verticalScrollbar, sheet, sheet, sheet);
            StyleButton(skin.verticalScrollbarThumb, hover, pressed, pressed);
            skin.verticalScrollbar.fixedWidth = 11;
            skin.verticalScrollbarThumb.fixedWidth = 11;

            skin.textField.fontSize = 15;
            skin.textField.padding = new RectOffset(9, 9, 5, 5);
            Set(skin.textField.normal, sheet, Foreground);
            Set(skin.textField.hover, normal, Foreground);
            Set(skin.textField.focused, hover, Foreground);
            skin.settings.selectionColor = new Color32(45, 122, 105, 255);
            skin.settings.cursorColor = Foreground;
            skin.toggle.fontSize = 14;
            skin.toggle.normal.textColor = skin.toggle.onNormal.textColor = Foreground;
            skin.toggle.hover.textColor = skin.toggle.onHover.textColor = Foreground;
            skin.toggle.active.textColor = skin.toggle.onActive.textColor = Foreground;
            skin.toggle.focused.textColor = skin.toggle.onFocused.textColor = Foreground;

            title = Label(26, Foreground, true);
            tabTitle = Label(23, Foreground, true);
            heading = Label(18, Foreground, true);
            note = Label(14, Foreground, false);
            caption = Label(14, Muted, false);
            nav = new GUIStyle(skin.button)
            {
                alignment = TextAnchor.MiddleLeft,
                fontSize = 16,
                padding = new RectOffset(15, 9, 0, 0),
                fontStyle = FontStyle.Normal
            };
            StyleButton(nav, Texture(Sidebar), normal, pressed);
            selectedNav = new GUIStyle(nav) { fontStyle = FontStyle.Bold };
            StyleButton(selectedNav, pressed, green, green);
            selectedNav.normal.textColor = Accent;
            primary = new GUIStyle(skin.button) { fontStyle = FontStyle.Bold };
            StyleButton(primary, green, brightGreen, pressed);
            card = new GUIStyle(skin.box) { padding = new RectOffset(13, 13, 10, 10), margin = new RectOffset(0, 7, 0, 5) };
            Set(card.normal, sheet, Foreground);
        }

        private GUIStyle Label(int size, Color color, bool bold)
        {
            var style = new GUIStyle(skin.label)
            {
                font = font, fontSize = size, fontStyle = bold ? FontStyle.Bold : FontStyle.Normal, wordWrap = true
            };
            style.normal.textColor = color;
            return style;
        }

        private Texture2D Texture(Color color)
        {
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixel(0, 0, color);
            texture.Apply(false, true);
            themeTextures.Add(texture);
            return texture;
        }

        private static void Set(GUIStyleState state, Texture2D background, Color text)
        {
            state.background = background;
            state.textColor = text;
        }

        private static void StyleButton(GUIStyle style, Texture2D normal, Texture2D hover, Texture2D active)
        {
            style.border = new RectOffset();
            Set(style.normal, normal, Foreground);
            Set(style.focused, normal, Foreground);
            Set(style.hover, hover, Foreground);
            Set(style.active, active, Foreground);
            Set(style.onNormal, active, Foreground);
            Set(style.onHover, active, Foreground);
            Set(style.onActive, active, Foreground);
            Set(style.onFocused, active, Foreground);
        }

        private void GoTo(int next)
        {
            if (next == tab)
                return;
            tabScroll[tab] = scroll;
            tabPages[tab] = page;
            tabFilters[tab] = filter;
            tab = next;
            scroll = tabScroll[tab];
            page = tabPages[tab];
            filter = tabFilters[tab] ?? "";
            preview = null;
            undoPrompt = false;
        }

        private void DrawNavigation()
        {
            GUILayout.BeginArea(new Rect(16, 98, 157, 578));
            foreach (int index in TabOrder)
                if (GUILayout.Button(Tabs[index], index == tab ? selectedNav : nav, GUILayout.Height(45)))
                {
                    GUI.FocusControl(null);
                    GoTo(index);
                }
            GUILayout.FlexibleSpace();
            GUILayout.Label("F7  开关面板\nF9  导出快照", caption);
            GUILayout.EndArea();
        }

        private void Metric(string name, string value, bool attention = false)
        {
            GUILayout.BeginVertical(card, GUILayout.ExpandWidth(true));
            GUILayout.Label(name, caption);
            var old = GUI.contentColor;
            if (attention) GUI.contentColor = new Color32(255, 204, 139, 255);
            GUILayout.Label(value, heading);
            GUI.contentColor = old;
            GUILayout.EndVertical();
        }
    }
}
