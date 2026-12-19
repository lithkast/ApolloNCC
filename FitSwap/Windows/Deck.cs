using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace FitSwap.Windows;

/// <summary>The Stream Deck look: colours and the drawing of one key, shared by the deck and the settings preview.</summary>
public static class Deck
{
    public const int Columns = 3;

    public static readonly uint Body = Rgba(0x1E, 0x1F, 0x22);
    public static readonly uint BodyEdge = Rgba(0x3A, 0x3C, 0x41);
    public static readonly uint BodyHighlight = Rgba(0xFF, 0xFF, 0xFF, 0x14);
    public static readonly uint Faceplate = Rgba(0x0C, 0x0C, 0x0E);
    public static readonly uint KeyBase = Rgba(0x15, 0x16, 0x19);
    public static readonly uint KeyEmpty = Rgba(0x1B, 0x1C, 0x20);
    public static readonly uint KeyEdge = Rgba(0x00, 0x00, 0x00, 0xC0);
    public static readonly uint KeyHover = Rgba(0xFF, 0xFF, 0xFF, 0x40);
    public static readonly uint Shadow = Rgba(0x00, 0x00, 0x00, 0x90);
    public static readonly uint Glow = Rgba(0x3D, 0xA5, 0xFF);
    public static readonly uint Logo = Rgba(0x8A, 0x8D, 0x94);
    public static readonly uint Hint = Rgba(0x5A, 0x5D, 0x64);
    public static readonly uint Label = Rgba(0xF2, 0xF2, 0xF2);

    public static uint Rgba(byte r, byte g, byte b, byte a = 0xFF) => (uint)(a << 24 | b << 16 | g << 8 | r);

    public static uint WithAlpha(uint colour, float alpha) =>
        (colour & 0x00FFFFFF) | ((uint)Math.Clamp(alpha * 255f, 0, 255) << 24);

    /// <summary>Draws one key filling <paramref name="min"/> to <paramref name="max"/>.</summary>
    public static void DrawKey(
        ImDrawListPtr draw, Vector2 min, Vector2 max, OutfitSlot slot, int number, LabelMode labels,
        bool hovered, bool pressed, bool active)
    {
        var size = max.X - min.X;
        var rounding = size * 0.16f;
        var labelled = slot.Kind != OutfitKind.Empty && labels switch
        {
            LabelMode.Always => true,
            LabelMode.OnHover => hovered,
            _ => false,
        };
        var full = labels != LabelMode.Never && hovered;

        // A pressed key sinks a little into the deck.
        if (pressed)
        {
            var inset = size * 0.04f;
            min += new Vector2(inset);
            max -= new Vector2(inset);
        }

        if (active)
        {
            for (var i = 4; i >= 1; i--)
            {
                var grow = i * size * 0.022f;
                draw.AddRect(min - new Vector2(grow), max + new Vector2(grow), WithAlpha(Glow, 0.12f * (5 - i)),
                    rounding + grow, ImDrawFlags.None, 2f);
            }
        }

        if (!pressed)
            draw.AddRectFilled(min + new Vector2(0, size * 0.04f), max + new Vector2(0, size * 0.04f), Shadow, rounding);

        var art = Services.ArtStore.Get(slot.Art);
        if (art != null)
        {
            // fill the key, cropping the picture to a square from its middle
            var (uv0, uv1) = CoverSquare(art.Width, art.Height);
            draw.AddRectFilled(min, max, KeyBase, rounding);
            draw.AddImageRounded(art.Handle, min, max, uv0, uv1, pressed ? Rgba(0xC8, 0xC8, 0xC8) : 0xFFFFFFFF, rounding);
        }
        else
        {
            draw.AddRectFilled(min, max, slot.Kind == OutfitKind.Empty ? KeyEmpty : KeyBase, rounding);
            var hint = slot.Kind == OutfitKind.Empty ? "+" : number.ToString();
            var font = ImGui.GetFont();
            var fontSize = size * 0.42f;
            var hintSize = ImGui.CalcTextSize(hint) * (fontSize / ImGui.GetFontSize());
            draw.AddText(font, fontSize, (min + max) / 2 - hintSize / 2 - new Vector2(0, labels == LabelMode.Always ? size * 0.08f : 0), Hint, hint);
        }

        if (labelled)
            DrawLabel(draw, min, max, rounding, slot.DisplayName, full ? 3 : 1);

        // the glossy top edge every key has
        draw.AddLine(min + new Vector2(rounding, 1), new Vector2(max.X - rounding, min.Y + 1), Rgba(0xFF, 0xFF, 0xFF, 0x18));
        draw.AddRect(min, max, active ? Glow : hovered ? KeyHover : KeyEdge, rounding, ImDrawFlags.None, active ? 2f : 1f);
    }

    /// <summary>The name in a dark band along the bottom of the key, wrapped onto up to <paramref name="maxLines"/> lines.</summary>
    private static void DrawLabel(ImDrawListPtr draw, Vector2 min, Vector2 max, float rounding, string text, int maxLines)
    {
        var size = max.X - min.X;
        var pad = size * 0.06f;
        var line = ImGui.GetTextLineHeight();
        var lines = Wrap(text, size - pad * 2, maxLines);
        var bandTop = MathF.Max(min.Y + pad, max.Y - line * lines.Count - pad * 1.6f);
        draw.AddRectFilledMultiColor(new Vector2(min.X, bandTop - line * 0.6f), new Vector2(max.X, bandTop),
            0, 0, Rgba(0, 0, 0, 0xB0), Rgba(0, 0, 0, 0xB0));
        draw.AddRectFilled(new Vector2(min.X, bandTop), max, Rgba(0, 0, 0, 0xB0), rounding, ImDrawFlags.RoundCornersBottom);

        var y = bandTop + pad * 0.6f;
        foreach (var part in lines)
        {
            var width = ImGui.CalcTextSize(part).X;
            var at = new Vector2(min.X + (size - width) / 2, y);
            draw.AddText(at + new Vector2(1, 1), Rgba(0, 0, 0, 0xC0), part);
            draw.AddText(at, Label, part);
            y += line;
        }
    }

    /// <summary>Breaks text into lines that fit the width, at spaces where it can; the last line is shortened if it must be.</summary>
    private static List<string> Wrap(string text, float width, int maxLines)
    {
        var lines = new List<string>();
        var rest = text.Trim();
        while (rest.Length > 0 && lines.Count < maxLines - 1)
        {
            if (ImGui.CalcTextSize(rest).X <= width)
                break;

            // the longest start of what's left that fits, cut at a space if there is one
            var fit = 1;
            while (fit < rest.Length && ImGui.CalcTextSize(rest[..(fit + 1)]).X <= width)
                fit++;
            var space = rest.LastIndexOf(' ', fit < rest.Length ? fit : rest.Length - 1);
            var cut = space > 0 ? space : fit;
            lines.Add(rest[..cut].TrimEnd());
            rest = rest[cut..].TrimStart();
        }

        if (rest.Length > 0)
            lines.Add(Fit(rest, width));
        return lines;
    }

    /// <summary>Shortens text with an ellipsis until it fits the width.</summary>
    public static string Fit(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width)
            return text;
        for (var n = text.Length - 1; n > 0; n--)
        {
            var cut = text[..n].TrimEnd() + "…";
            if (ImGui.CalcTextSize(cut).X <= width)
                return cut;
        }

        return "…";
    }

    private static (Vector2, Vector2) CoverSquare(int width, int height)
    {
        if (width <= 0 || height <= 0 || width == height)
            return (Vector2.Zero, Vector2.One);
        if (width > height)
        {
            var part = (float)height / width;
            var start = (1 - part) / 2;
            return (new Vector2(start, 0), new Vector2(start + part, 1));
        }
        else
        {
            var part = (float)width / height;
            var start = (1 - part) / 2;
            return (new Vector2(0, start), new Vector2(1, start + part));
        }
    }
}
