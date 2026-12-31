using System.Runtime.InteropServices;

namespace TaskbarThermals;

// Keep the form (and its tray icon, menus and sampling thread) independent of Explorer.
// This disposable surface follows the taskbar when Windows raises it for Start.
internal sealed partial class OverlayForm
{
    private sealed class TaskbarSurface : Control
    {
        private readonly IntPtr _tray;
        private readonly OverlayForm _owner;

        public TaskbarSurface(IntPtr tray, OverlayForm owner)
        {
            _tray = tray;
            _owner = owner;
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Text = "Taskbar Thermals Surface";
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Parent = _tray;
                cp.Style = 0x40000000; // WS_CHILD, initially hidden until the first frame is ready
                cp.ExStyle = Native.WS_EX_LAYERED | Native.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetParent(IntPtr hwnd);

        public bool AttachedTo(IntPtr tray) =>
            tray == _tray && IsHandleCreated && GetParent(Handle) == tray;

        public bool Draw(Bitmap bitmap, Point screenPosition, Rectangle bar)
        {
            var local = new Point(screenPosition.X - bar.X, screenPosition.Y - bar.Y);
            return Native.UpdateLayered(Handle, bitmap, local) &&
                Native.SetWindowPos(Handle, IntPtr.Zero, local.X, local.Y, bitmap.Width, bitmap.Height,
                    Native.SWP_NOACTIVATE | 0x40 /* SWP_SHOWWINDOW */);
        }

        protected override void OnMouseEnter(EventArgs e) => _owner.OnMouseEnter(e);
        protected override void OnMouseLeave(EventArgs e) => _owner.OnMouseLeave(e);
        protected override void OnMouseDown(MouseEventArgs e) => _owner.OnMouseDown(e);
        protected override void OnMouseMove(MouseEventArgs e) => _owner.OnMouseMove(e);
        protected override void OnMouseUp(MouseEventArgs e) => _owner.OnMouseUp(e);
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) _owner._dragging = false;
        }
    }
}
