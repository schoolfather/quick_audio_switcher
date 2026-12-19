using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickAudioSwitcher.Core.Services;

namespace QuickAudioSwitcher.Services
{
    /// <summary>
    /// Fast, allocation-light vibrant dominant accent color extractor for album artwork.
    /// Downsamples images to 16x16 BGRA32, selects the most vibrant non-muddy hue bucket,
    /// and clamps luminance so the resulting accent stays legible on both Dark and Light glass.
    /// </summary>
    public static class AlbumArtColorExtractor
    {
        private const int SampleDimension = 16;
        private const int HueBucketCount = 12;

        /// <summary>Fallback macOS Dark Mode accent (#0A84FF).</summary>
        public static Color DefaultDarkAccent => Color.FromRgb(0x0A, 0x84, 0xFF);

        /// <summary>Fallback macOS Light Mode accent (#007AFF).</summary>
        public static Color DefaultLightAccent => Color.FromRgb(0x00, 0x7A, 0xFF);

        /// <summary>Returns the theme-appropriate default accent color.</summary>
        public static Color GetFallbackAccent(bool isDarkTheme) =>
            isDarkTheme ? DefaultDarkAccent : DefaultLightAccent;

        /// <summary>
        /// Pure pixel-buffer dominant accent extractor for deterministic unit testing and fast image processing.
        /// Expects tightly packed BGRA32 pixel bytes (4 bytes per pixel: B, G, R, A).
        /// </summary>
        public static Color ExtractDominantColor(ReadOnlySpan<byte> bgraPixels, int pixelCount, bool isDarkTheme)
        {
            if (pixelCount <= 0 || bgraPixels.Length < 4)
            {
                return GetFallbackAccent(isDarkTheme);
            }

            int count = Math.Min(pixelCount, bgraPixels.Length / 4);
            if (count <= 0)
            {
                return GetFallbackAccent(isDarkTheme);
            }

            Span<double> bucketScore = stackalloc double[HueBucketCount];
            Span<double> bucketR = stackalloc double[HueBucketCount];
            Span<double> bucketG = stackalloc double[HueBucketCount];
            Span<double> bucketB = stackalloc double[HueBucketCount];
            Span<double> bucketWeight = stackalloc double[HueBucketCount];

            // Secondary low-saturation fallback in case artwork is muted/pastel
            double bestMutedScore = 0.0;
            byte bestMutedR = 0, bestMutedG = 0, bestMutedB = 0;

            for (int i = 0; i < count; i++)
            {
                int offset = i * 4;
                byte b = bgraPixels[offset];
                byte g = bgraPixels[offset + 1];
                byte r = bgraPixels[offset + 2];
                byte a = bgraPixels[offset + 3];

                if (a < 128) continue;

                RgbToHsl(r, g, b, out double h, out double s, out double l);

                // Reject near-black, near-white, or muddy low-lightness pixels
                if (l < 0.08 || l > 0.94) continue;

                double lightnessBalance = Math.Max(0.15, 1.0 - Math.Abs(l - 0.52) * 1.15);

                if (s >= 0.18)
                {
                    double score = (s * s) * lightnessBalance;
                    int bucket = (int)(h * HueBucketCount) % HueBucketCount;
                    if (bucket < 0) bucket += HueBucketCount;

                    bucketScore[bucket] += score;
                    bucketR[bucket] += r * score;
                    bucketG[bucket] += g * score;
                    bucketB[bucket] += b * score;
                    bucketWeight[bucket] += score;
                }
                else if (s >= 0.08)
                {
                    double score = s * lightnessBalance;
                    if (score > bestMutedScore)
                    {
                        bestMutedScore = score;
                        bestMutedR = r;
                        bestMutedG = g;
                        bestMutedB = b;
                    }
                }
            }

            int winningBucket = -1;
            double maxScore = 0.0;
            for (int i = 0; i < HueBucketCount; i++)
            {
                if (bucketScore[i] > maxScore)
                {
                    maxScore = bucketScore[i];
                    winningBucket = i;
                }
            }

            byte chosenR, chosenG, chosenB;
            if (winningBucket >= 0 && bucketWeight[winningBucket] > 0.0)
            {
                double w = bucketWeight[winningBucket];
                chosenR = (byte)Math.Clamp(Math.Round(bucketR[winningBucket] / w), 0, 255);
                chosenG = (byte)Math.Clamp(Math.Round(bucketG[winningBucket] / w), 0, 255);
                chosenB = (byte)Math.Clamp(Math.Round(bucketB[winningBucket] / w), 0, 255);
            }
            else if (bestMutedScore > 0.0)
            {
                chosenR = bestMutedR;
                chosenG = bestMutedG;
                chosenB = bestMutedB;
            }
            else
            {
                return GetFallbackAccent(isDarkTheme);
            }

            return ClampForReadability(chosenR, chosenG, chosenB, isDarkTheme);
        }

        /// <summary>
        /// Downsamples a WPF <see cref="BitmapSource"/> to 16x16 and extracts a vibrant readable accent color.
        /// </summary>
        public static Color ExtractDominantColor(BitmapSource? source, bool isDarkTheme)
        {
            if (source == null || source.PixelWidth <= 0 || source.PixelHeight <= 0)
            {
                return GetFallbackAccent(isDarkTheme);
            }

            try
            {
                BitmapSource working = source;
                if (source.PixelWidth > SampleDimension || source.PixelHeight > SampleDimension)
                {
                    double scaleX = (double)SampleDimension / source.PixelWidth;
                    double scaleY = (double)SampleDimension / source.PixelHeight;
                    working = new TransformedBitmap(source, new ScaleTransform(scaleX, scaleY));
                }

                if (working.Format != PixelFormats.Bgra32)
                {
                    working = new FormatConvertedBitmap(working, PixelFormats.Bgra32, null, 0);
                }

                int width = Math.Max(1, working.PixelWidth);
                int height = Math.Max(1, working.PixelHeight);
                int stride = width * 4;
                byte[] pixels = new byte[stride * height];
                working.CopyPixels(pixels, stride, 0);

                return ExtractDominantColor(pixels, width * height, isDarkTheme);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return GetFallbackAccent(isDarkTheme);
            }
        }

        /// <summary>
        /// Decodes encoded album art bytes (PNG/JPEG) directly at 16px width and extracts a vibrant readable accent color.
        /// </summary>
        public static Color ExtractDominantColor(byte[]? encodedImageBytes, bool isDarkTheme)
        {
            if (encodedImageBytes == null || encodedImageBytes.Length == 0)
            {
                return GetFallbackAccent(isDarkTheme);
            }

            try
            {
                using var stream = new MemoryStream(encodedImageBytes, writable: false);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bmp.DecodePixelWidth = SampleDimension;
                bmp.StreamSource = stream;
                bmp.EndInit();
                bmp.Freeze();

                return ExtractDominantColor(bmp, isDarkTheme);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Instance.LogSwallowed(ex);
                return GetFallbackAccent(isDarkTheme);
            }
        }

        /// <summary>Creates a frozen <see cref="SolidColorBrush"/> from a <see cref="BitmapSource"/>.</summary>
        public static SolidColorBrush CreateFrozenAccentBrush(BitmapSource? source, bool isDarkTheme)
        {
            var brush = new SolidColorBrush(ExtractDominantColor(source, isDarkTheme));
            brush.Freeze();
            return brush;
        }

        /// <summary>Creates a frozen <see cref="SolidColorBrush"/> from encoded album art bytes.</summary>
        public static SolidColorBrush CreateFrozenAccentBrush(byte[]? encodedImageBytes, bool isDarkTheme)
        {
            var brush = new SolidColorBrush(ExtractDominantColor(encodedImageBytes, isDarkTheme));
            brush.Freeze();
            return brush;
        }

        private static Color ClampForReadability(byte r, byte g, byte b, bool isDarkTheme)
        {
            RgbToHsl(r, g, b, out double h, out double s, out double l);

            // Boost dull accents slightly while preventing neon oversaturation
            s = Math.Clamp(s, 0.48, 0.92);

            // Ensure crisp contrast on Dark glass (lighter accent) vs Light glass (deeper accent)
            l = isDarkTheme
                ? Math.Clamp(l, 0.56, 0.78)
                : Math.Clamp(l, 0.30, 0.48);

            HslToRgb(h, s, l, out byte outR, out byte outG, out byte outB);
            return Color.FromRgb(outR, outG, outB);
        }

        private static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
        {
            double r = rByte / 255.0;
            double g = gByte / 255.0;
            double b = bByte / 255.0;

            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double delta = max - min;

            l = (max + min) * 0.5;

            if (delta < 1e-6)
            {
                h = 0.0;
                s = 0.0;
                return;
            }

            s = l > 0.5
                ? delta / (2.0 - max - min)
                : delta / (max + min);

            if (max == r)
            {
                h = ((g - b) / delta) + (g < b ? 6.0 : 0.0);
            }
            else if (max == g)
            {
                h = ((b - r) / delta) + 2.0;
            }
            else
            {
                h = ((r - g) / delta) + 4.0;
            }

            h /= 6.0;
        }

        private static void HslToRgb(double h, double s, double l, out byte rByte, out byte gByte, out byte bByte)
        {
            if (s <= 1e-6)
            {
                byte gray = (byte)Math.Clamp(Math.Round(l * 255.0), 0, 255);
                rByte = gray;
                gByte = gray;
                bByte = gray;
                return;
            }

            double q = l < 0.5 ? l * (1.0 + s) : l + s - (l * s);
            double p = 2.0 * l - q;

            double r = HueToRgb(p, q, h + (1.0 / 3.0));
            double g = HueToRgb(p, q, h);
            double b = HueToRgb(p, q, h - (1.0 / 3.0));

            rByte = (byte)Math.Clamp(Math.Round(r * 255.0), 0, 255);
            gByte = (byte)Math.Clamp(Math.Round(g * 255.0), 0, 255);
            bByte = (byte)Math.Clamp(Math.Round(b * 255.0), 0, 255);
        }

        private static double HueToRgb(double p, double q, double t)
        {
            if (t < 0.0) t += 1.0;
            if (t > 1.0) t -= 1.0;
            if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3.0) return p + (q - p) * ((2.0 / 3.0) - t) * 6.0;
            return p;
        }
    }
}
