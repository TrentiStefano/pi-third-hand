using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BackgroundWindows
{
    public sealed class WindowBorder : Form
    {
        const int borderWidth = 4, refreshMs = 80;
        const uint noActivate = 0x0010, noZOrder = 0x0004, showWindow = 0x0040;
        readonly IntPtr root;
        readonly uint targetPid, targetThread;
        readonly Process owner, app;
        bool shown;

        WindowBorder(IntPtr target, uint targetPid, uint targetThread, Process owner, Process app)
        {
            root = target;
            this.targetPid = targetPid;
            this.targetThread = targetThread;
            this.owner = owner;
            this.app = app;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            Opacity = 0.9;
            DoubleBuffered = true;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var styles = base.CreateParams;
                styles.ExStyle |= 0x08000000 | 0x00080000 | 0x00000080 | 0x00000020;
                return styles;
            }
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0084) { message.Result = new IntPtr(-1); return; }
            if (message.Msg == 0x0021) { message.Result = new IntPtr(3); return; }
            base.WndProc(ref message);
        }

        protected override void OnPaint(PaintEventArgs paint)
        {
            if (ClientSize.Width < 1 || ClientSize.Height < 1) return;
            using (var fill = new LinearGradientBrush(ClientRectangle, Color.FromArgb(33, 217, 190), Color.FromArgb(108, 108, 255), 35f))
                paint.Graphics.FillRectangle(fill, ClientRectangle);
        }

        public static void Run(string handle, uint pid, string started, uint thread, int ownerPid)
        {
            Desktop.Open(handle, pid, started, thread);
            var pointer = new IntPtr(long.Parse(handle, CultureInfo.InvariantCulture));
            SetThreadDpiAwarenessContext(new IntPtr(-4));
            using (var owner = Process.GetProcessById(ownerPid))
            using (var app = Process.GetProcessById((int)pid))
            using (var border = new WindowBorder(pointer, pid, thread, owner, app))
            using (var refresh = new Timer { Interval = refreshMs })
            {
                if (!border.Follow()) throw new InvalidOperationException("The control border could not be positioned.");
                Console.WriteLine("PI_THIRD_HAND_BORDER_READY");
                refresh.Tick += delegate { if (!border.Follow()) Application.ExitThread(); };
                refresh.Start();
                Application.Run();
            }
        }

        bool Follow()
        {
            uint ownerPid;
            if (owner.HasExited || app.HasExited || Native.GetWindowThreadProcessId(root, out ownerPid) != targetThread || ownerPid != targetPid)
                return false;
            var target = Desktop.ActiveWindow(root, targetPid);
            if (target == IntPtr.Zero || Native.IsIconic(root) || !Native.IsWindowVisible(root))
                return HideBorder();
            Native.Rect rect;
            if (DwmGetWindowAttribute(target, 9, out rect, Marshal.SizeOf(typeof(Native.Rect))) != 0 && !Native.GetWindowRect(target, out rect))
                return Desktop.ActiveWindow(root, targetPid) != target && HideBorder();
            var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            if (bounds.Width < borderWidth * 2 || bounds.Height < borderWidth * 2)
                return Desktop.ActiveWindow(root, targetPid) != target && HideBorder();
            var previous = Native.GetWindow(target, 3);
            if (shown && previous == Handle && Bounds == bounds) return true;
            uint flags = noActivate | showWindow;
            bool targetTopmost = (GetWindowLong(target, -20) & 8) != 0;
            if (previous == Handle) flags |= noZOrder;
            else if (previous == IntPtr.Zero && targetTopmost) previous = new IntPtr(-1);
            else if (!targetTopmost && previous != IntPtr.Zero && (GetWindowLong(previous, -20) & 8) != 0) previous = new IntPtr(-2);
            if (!shown || Bounds != bounds)
            {
                var outer = new Rectangle(Point.Empty, bounds.Size);
                var inside = Rectangle.Inflate(outer, -borderWidth, -borderWidth);
                var outline = new Region(outer);
                outline.Exclude(inside);
                var old = Region;
                Region = outline;
                if (old != null) old.Dispose();
            }
            shown = SetWindowPos(Handle, previous, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags) && Native.IsWindowVisible(Handle);
            return shown || (Desktop.ActiveWindow(root, targetPid) != target && HideBorder());
        }

        bool HideBorder()
        {
            if (IsHandleCreated && Native.IsWindowVisible(Handle)) ShowWindow(Handle, 0);
            shown = false;
            return true;
        }

        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr previous, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window, uint attribute, out Native.Rect rect, int size);
    }
}
