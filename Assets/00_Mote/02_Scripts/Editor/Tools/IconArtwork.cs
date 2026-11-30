using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Mote.EditorTools
{
    internal enum IconLayer { Full, Background, Foreground }

    // Sample the original file, independent of the source texture's import size or readability.
    internal sealed class IconArtwork
    {
        private readonly Color32[] pixels;
        private readonly int width, height;
        private readonly float adaptiveScale;
        private readonly Color32 background;

        public IconArtwork(Texture2D source)
        {
            string path = AssetDatabase.GetAssetPath(source);
            if (!File.Exists(path) || !string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("프로젝트의 PNG 원본을 선택하세요.");
            var original = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                if (!original.LoadImage(File.ReadAllBytes(path))) throw new IOException("PNG를 읽을 수 없습니다.");
                width = original.width;
                height = original.height;
                pixels = original.GetPixels32();
            }
            finally { UnityEngine.Object.DestroyImmediate(original); }

            // Remove the nearly white paper for the adaptive foreground and retain the painted edges.
            // Store premultiplied RGB so area filtering cannot pull white fringes into the symbol.
            bool hasTransparency = Array.Exists(pixels, pixel => pixel.a == 0);
            background = new Color32(255, 255, 255, 255);
            var corner = pixels[0];
            bool hasSolidColor = !hasTransparency && corner.a == 255 &&
                !corner.Equals(background) && corner.Equals(pixels[width - 1]) &&
                corner.Equals(pixels[pixels.Length - width]) && corner.Equals(pixels[pixels.Length - 1]) &&
                Mathf.Max(corner.r, Mathf.Max(corner.g, corner.b)) - Mathf.Min(corner.r, Mathf.Min(corner.g, corner.b)) > 24;
            if (hasSolidColor) background = corner;
            float radiusSquared = 0;
            for (int i = 0; i < pixels.Length; i++)
            {
                var p = pixels[i];
                float key = hasSolidColor ? SolidBackgroundKey(p, background) :
                    hasTransparency ? 1f : Mathf.Clamp01((250 - Mathf.Min(p.r, Mathf.Min(p.g, p.b))) / 15f);
                float alpha = key * p.a / 255f;
                pixels[i] = new Color32(Premultiply(p.r, background.r, key, p.a),
                    Premultiply(p.g, background.g, key, p.a), Premultiply(p.b, background.b, key, p.a), Byte(alpha * 255));
                if (alpha < .1f) continue;
                float x = i % width + .5f - width * .5f;
                float y = i / width + .5f - height * .5f;
                radiusSquared = Mathf.Max(radiusSquared, x * x + y * y);
            }
            if (radiusSquared == 0) throw new ArgumentException("원본에서 아이콘 심볼을 찾을 수 없습니다.");
            adaptiveScale = (65f / 108f) / (2f * Mathf.Sqrt(radiusSquared));
        }

        private static float SolidBackgroundKey(Color32 color, Color32 background)
        {
            // Find the smallest coverage consistent with an RGB composite on this background.
            float red = ChannelCoverage(color.r, background.r);
            float green = ChannelCoverage(color.g, background.g);
            float blue = ChannelCoverage(color.b, background.b);
            return Mathf.Max(red, Mathf.Max(green, blue));
        }

        private static float ChannelCoverage(byte channel, byte background) =>
            channel > background ? (channel - background) / (255f - background) :
            channel < background ? (background - channel) / (float)background : 0f;

        private static byte Premultiply(byte channel, byte background, float key, byte alpha) =>
            Byte((channel - (1f - key) * background) * alpha / 255f);

        internal const int MinPadding = -10;
        internal const int MaxPadding = 30;
        internal Color32 Background => background;

        public Texture2D Render(int size, IconLayer layer, bool launcherPreview = false, int paddingPercent = 0,
            Color32? androidBackground = null)
        {
            bool foreground = layer == IconLayer.Foreground;
            var fill = (layer == IconLayer.Background || launcherPreview) && androidBackground.HasValue
                ? androidBackground.Value : background;
            var output = new Color32[size * size];
            if (layer == IconLayer.Background) Array.Fill(output, new Color32(fill.r, fill.g, fill.b, 255));
            else
            {
                float scale = foreground || launcherPreview ? adaptiveScale : 1f / Mathf.Max(width, height);
                scale *= 1f - .02f * Mathf.Clamp(paddingPercent, MinPadding, MaxPadding);
                float step = 1f / (size * scale * (launcherPreview ? 1.5f : 1f));
                float left = (width - size * step) * .5f, bottom = (height - size * step) * .5f;
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                        output[y * size + x] = Sample(left + x * step, bottom + y * step, step, foreground, fill);
            }
            var texture = new Texture2D(size, size, foreground ? TextureFormat.RGBA32 : TextureFormat.RGB24, false);
            texture.SetPixels32(output);
            texture.Apply();
            return texture;
        }

        // Exact area average for each output texel, including fractional pixels at its boundary.
        private Color32 Sample(float left, float bottom, float step, bool transparent, Color32 fill)
        {
            float right = left + step, top = bottom + step;
            int xEnd = Mathf.Min(width, Mathf.CeilToInt(right)), yEnd = Mathf.Min(height, Mathf.CeilToInt(top));
            int xStart = Mathf.Max(0, Mathf.FloorToInt(left));
            float r = 0, g = 0, b = 0, a = 0;
            for (int y = Mathf.Max(0, Mathf.FloorToInt(bottom)); y < yEnd; y++)
            {
                float dy = Mathf.Min(y + 1, top) - Mathf.Max(y, bottom);
                for (int x = xStart; x < xEnd; x++)
                {
                    float weight = dy * (Mathf.Min(x + 1, right) - Mathf.Max(x, left));
                    var p = pixels[y * width + x];
                    r += p.r * weight; g += p.g * weight; b += p.b * weight; a += p.a * weight;
                }
            }
            float area = step * step;
            if (transparent && a <= 0) return default;
            float factor = transparent ? 255f / a : 1f / area;
            float backgroundCoverage = transparent ? 0f : 1f - Mathf.Clamp01(a / (255f * area));
            return new Color32(Byte(r * factor + fill.r * backgroundCoverage),
                Byte(g * factor + fill.g * backgroundCoverage), Byte(b * factor + fill.b * backgroundCoverage),
                transparent ? Byte(a / area) : (byte)255);
        }

        private static byte Byte(float value) => (byte)Mathf.Clamp(Mathf.RoundToInt(value), 0, 255);
    }
}
