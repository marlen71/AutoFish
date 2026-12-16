using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace RMacro
{
    internal sealed class BlackjackOcrUnavailableException : Exception
    {
        internal BlackjackOcrUnavailableException(string message) : base(message) { }
    }

    // The backend is constructed only on first use, so the manual form remains
    // available if WinRT OCR or the Russian OCR language component is missing.
    internal sealed class WindowsBlackjackOcrTextReader : IBlackjackOcrTextReader
    {
        private readonly string language;
        private object backend;
        internal WindowsBlackjackOcrTextReader() : this("ru-RU") { }
        internal WindowsBlackjackOcrTextReader(string language) { this.language = language; }
        public BlackjackOcrDocument Recognize(Bitmap normalized, Rectangle area, int scale, BlackjackOcrPreprocess preprocess)
        {
            if (backend == null)
            {
                try { backend = new WindowsBlackjackOcrBackend(language); }
                catch (BlackjackOcrUnavailableException) { throw; }
                catch (TypeLoadException) { throw Missing(); }
                catch (FileNotFoundException) { throw Missing(); }
                catch (FileLoadException) { throw Missing(); }
                catch (PlatformNotSupportedException) { throw Missing(); }
                catch (System.Runtime.InteropServices.COMException) { throw Missing(); }
            }
            // A decoding/recognition error after initialization is not evidence
            // that the language is absent. Let the caller discard this frame.
            return ((WindowsBlackjackOcrBackend)backend).Recognize(normalized, area, scale, preprocess);
        }
        private static BlackjackOcrUnavailableException Missing()
        { return new BlackjackOcrUnavailableException("Windows OCR недоступен. Нужны Windows 10/11 и установленное распознавание русского языка; используйте ручной ввод."); }
    }

    internal sealed class WindowsBlackjackOcrBackend
    {
        private readonly OcrEngine engine;
        internal WindowsBlackjackOcrBackend(string language)
        {
            engine = OcrEngine.TryCreateFromLanguage(new Language(language));
            if (engine == null)
                throw new BlackjackOcrUnavailableException("Не установлен компонент Windows OCR для языка " + language + ". Установите распознавание текста в параметрах языка Windows или используйте ручной ввод.");
        }
        private static int Quantile(int[] histogram, int size, int percent)
        {
            int wanted = (size * percent + 99) / 100, current = 0;
            for (int i = 0; i < histogram.Length; i++) { current += histogram[i]; if (current >= wanted) return i; }
            return 255;
        }
        private static Bitmap Crop(Bitmap source, Rectangle area, BlackjackOcrPreprocess preprocess)
        {
            Bitmap crop = source.Clone(area, PixelFormat.Format32bppArgb);
            if (preprocess == BlackjackOcrPreprocess.None) return crop;
            if (preprocess == BlackjackOcrPreprocess.BrightText)
            {
                // White captions on the busy game background are easier to
                // read as dark ink. This pass locates text only: button states
                // are always measured from the unaltered captured pixels.
                for (int y = 0; y < crop.Height; y++) for (int x = 0; x < crop.Width; x++)
                {
                    Color p = crop.GetPixel(x, y);
                    int lum = (299 * p.R + 587 * p.G + 114 * p.B) / 1000;
                    int v = lum >= 210 ? 0 : 255;
                    crop.SetPixel(x, y, Color.FromArgb(255, v, v, v));
                }
                return crop;
            }
            if (preprocess != BlackjackOcrPreprocess.Contrast)
            { crop.Dispose(); throw new ArgumentException("Неизвестная обработка OCR."); }
            int[] histogram = new int[256];
            for (int y = 0; y < crop.Height; y++) for (int x = 0; x < crop.Width; x++)
            {
                Color p = crop.GetPixel(x, y); histogram[(299 * p.R + 587 * p.G + 114 * p.B) / 1000]++;
            }
            int low = Quantile(histogram, crop.Width * crop.Height, 10);
            int high = Quantile(histogram, crop.Width * crop.Height, 98);
            if (high - low < 20) return crop;
            for (int y = 0; y < crop.Height; y++) for (int x = 0; x < crop.Width; x++)
            {
                Color p = crop.GetPixel(x, y);
                int lum = (299 * p.R + 587 * p.G + 114 * p.B) / 1000;
                int v = Math.Max(0, Math.Min(255, (lum - low) * 255 / (high - low)));
                crop.SetPixel(x, y, Color.FromArgb(255, v, v, v));
            }
            return crop;
        }
        internal BlackjackOcrDocument Recognize(Bitmap source, Rectangle area, int scale, BlackjackOcrPreprocess preprocess)
        {
            if (source == null || scale < 1 || scale > 4 || !new Rectangle(0, 0, source.Width, source.Height).Contains(area))
                throw new ArgumentException("Недопустимая область OCR.");
            byte[] png;
            using (Bitmap crop = Crop(source, area, preprocess))
            using (Bitmap enlarged = new Bitmap(area.Width * scale, area.Height * scale, PixelFormat.Format32bppArgb))
            using (MemoryStream memory = new MemoryStream())
            {
                using (Graphics graphics = Graphics.FromImage(enlarged))
                {
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(crop, new Rectangle(0, 0, enlarged.Width, enlarged.Height));
                }
                enlarged.Save(memory, ImageFormat.Png); png = memory.ToArray();
            }
            // Unlike the PowerShell prototype, OCR input stays in memory: no
            // temporary PNG and no persistent full-screen screenshot.
            using (InMemoryRandomAccessStream stream = new InMemoryRandomAccessStream())
            {
                using (DataWriter writer = new DataWriter(stream))
                {
                    writer.WriteBytes(png);
                    writer.StoreAsync().AsTask().GetAwaiter().GetResult();
                    writer.DetachStream();
                }
                stream.Seek(0);
                BitmapDecoder decoder = BitmapDecoder.CreateAsync(stream).AsTask().GetAwaiter().GetResult();
                using (SoftwareBitmap bitmap = decoder.GetSoftwareBitmapAsync().AsTask().GetAwaiter().GetResult())
                {
                    OcrResult result = engine.RecognizeAsync(bitmap).AsTask().GetAwaiter().GetResult();
                    BlackjackOcrDocument document = new BlackjackOcrDocument();
                    if (result == null) return document;
                    StringBuilder lines = new StringBuilder();
                    foreach (OcrLine line in result.Lines)
                    {
                        if (lines.Length > 0) lines.Append('\n');
                        lines.Append(line.Text);
                        foreach (OcrWord word in line.Words)
                        {
                            int left = Math.Max(area.Left, area.Left + (int)Math.Floor(word.BoundingRect.X / scale));
                            int top = Math.Max(area.Top, area.Top + (int)Math.Floor(word.BoundingRect.Y / scale));
                            int right = Math.Min(area.Right, area.Left + (int)Math.Ceiling((word.BoundingRect.X + word.BoundingRect.Width) / scale));
                            int bottom = Math.Min(area.Bottom, area.Top + (int)Math.Ceiling((word.BoundingRect.Y + word.BoundingRect.Height) / scale));
                            if (right > left && bottom > top)
                                document.Words.Add(new BlackjackOcrWord { Text = word.Text, Bounds = Rectangle.FromLTRB(left, top, right, bottom) });
                        }
                    }
                    document.Text = lines.ToString(); return document;
                }
            }
        }
    }
}
