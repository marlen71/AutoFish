using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace RMacro
{
    internal interface IBlackjackCaptureSource
    {
        bool Ready(Rectangle helper, out string reason);
        bool TryCapture(Rectangle helper, out Bitmap frame, out string reason);
    }
    // Optional geometry for a non-activating highlight; tests may supply a fake.
    internal interface IBlackjackCaptureLocation
    {
        bool TryGameBounds(Rectangle helper, out Rectangle bounds);
    }
    internal sealed class WindowsBlackjackCaptureSource : IBlackjackCaptureSource, IBlackjackCaptureLocation
    {
        public bool Ready(Rectangle helper, out string reason)
        { IntPtr window; Rectangle bounds; return BlackjackCapture.GameReady(helper, out window, out bounds, out reason); }
        public bool TryCapture(Rectangle helper, out Bitmap frame, out string reason)
        { return BlackjackCapture.TryCapture(helper, out frame, out reason); }
        public bool TryGameBounds(Rectangle helper, out Rectangle bounds)
        { IntPtr window; string reason; return BlackjackCapture.GameReady(helper, out window, out bounds, out reason); }
    }

    // Read-only visible desktop capture. No hooks, input, game memory or upload.
    // Capture is only attempted while GTA5 owns the foreground window, and is
    // discarded if focus/geometry changed while the frame was being obtained.
    internal static class BlackjackCapture
    {
        [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out NativeRect rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

        private static bool Bounds(IntPtr window, out Rectangle result)
        {
            result = Rectangle.Empty; NativeRect rect; NativePoint point = new NativePoint();
            if (window == IntPtr.Zero || IsIconic(window) || !GetClientRect(window, out rect) || !ClientToScreen(window, ref point)) return false;
            int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
            if (width < 1280 || height < 720 || (long)width * height > 16000000 || Math.Abs(width / (double)height - 16.0 / 9.0) > 0.02) return false;
            int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
            if (point.X < vx || point.Y < vy || (long)point.X + width > (long)vx + vw || (long)point.Y + height > (long)vy + vh) return false;
            result = new Rectangle(point.X, point.Y, width, height); return true;
        }
        private static Rectangle Area(Rectangle bounds, int x, int y, int width, int height)
        {
            int left = bounds.Left + (int)Math.Floor(x * bounds.Width / 1568.0);
            int top = bounds.Top + (int)Math.Floor(y * bounds.Height / 882.0);
            int right = bounds.Left + (int)Math.Ceiling((x + width) * bounds.Width / 1568.0);
            int bottom = bounds.Top + (int)Math.Ceiling((y + height) * bounds.Height / 882.0);
            return Rectangle.FromLTRB(left, top, right, bottom);
        }
        private static Rectangle OcrArea(Rectangle bounds, int x, int y, int width, int height)
        {
            int left = bounds.Left + (int)Math.Floor(x * bounds.Width / 1920.0);
            int top = bounds.Top + (int)Math.Floor(y * bounds.Height / 1080.0);
            int right = bounds.Left + (int)Math.Ceiling((x + width) * bounds.Width / 1920.0);
            int bottom = bounds.Top + (int)Math.Ceiling((y + height) * bounds.Height / 1080.0);
            return Rectangle.FromLTRB(left, top, right, bottom);
        }
        internal static bool OverlapsImportantArea(Rectangle bounds, Rectangle helper)
        {
            // Both the previous rank-reader areas and the complete OCR crops
            // must remain visible; the upper crop keeps a small safety margin.
            return helper.IntersectsWith(Area(bounds, 700, 125, 170, 75)) ||
                helper.IntersectsWith(Area(bounds, 630, 690, 310, 70)) ||
                helper.IntersectsWith(Area(bounds, 625, 765, 325, 95)) ||
                helper.IntersectsWith(OcrArea(bounds, 700, 20, 540, 162)) ||
                helper.IntersectsWith(OcrArea(bounds, 520, 760, 900, 320));
        }
        internal static bool IsGameProcess(string name)
        {
            return String.Equals(name, "GTA5", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(name, "GTA5_Enhanced", StringComparison.OrdinalIgnoreCase);
        }
        internal static bool GameReady(Rectangle helper, out IntPtr window, out Rectangle bounds, out string reason)
        {
            bounds = Rectangle.Empty; window = GetForegroundWindow();
            reason = "Переключитесь в открытое окно GTA5."; uint pid;
            if (window == IntPtr.Zero) return false;
            GetWindowThreadProcessId(window, out pid);
            if (pid == 0) return false;
            try
            {
                using (Process process = Process.GetProcessById((int)pid))
                    if (!IsGameProcess(process.ProcessName)) return false;
                if (!Bounds(window, out bounds))
                {
                    reason = "Окно GTA5 должно быть полностью видно, 16:9, не меньше 1280×720; свёрнутый режим не поддерживается.";
                    return false;
                }
                if (OverlapsImportantArea(bounds, helper))
                { reason = "Окно помощника закрывает область OCR, карты или кнопки. Переместите его в сторону."; return false; }
                reason = "GTA5 в фокусе"; return true;
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (Win32Exception) { reason = "Windows не разрешила проверку окна игры."; return false; }
        }
        internal static bool TryCapture(Rectangle helper, out Bitmap frame, out string reason)
        {
            frame = null; IntPtr window; Rectangle bounds;
            if (!GameReady(helper, out window, out bounds, out reason)) return false;
            try
            {
                Bitmap captured = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
                try
                {
                    using (Graphics graphics = Graphics.FromImage(captured))
                        graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
                    IntPtr afterWindow; Rectangle after;
                    if (!GameReady(helper, out afterWindow, out after, out reason) || afterWindow != window || after != bounds)
                    { reason = "Игра потеряла фокус или размер окна изменился."; return false; }
                    frame = captured; captured = null; reason = "GTA5 в фокусе"; return true;
                }
                finally { if (captured != null) captured.Dispose(); }
            }
            catch (ArgumentException) { reason = "Не удалось снять видимый экран игры."; return false; }
            catch (InvalidOperationException) { reason = "Не удалось снять видимый экран игры."; return false; }
            catch (Win32Exception) { reason = "Windows не разрешила снимок окна игры."; return false; }
            catch (System.Runtime.InteropServices.ExternalException) { reason = "Не удалось снять видимый экран игры."; return false; }
        }
    }
}
