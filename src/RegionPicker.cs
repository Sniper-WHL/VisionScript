using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace MouseStudio
{
    internal sealed class RegionPicker : Form
    {
        private readonly Bitmap desktop;
        private Point start;
        private bool dragging;
        private Rectangle selected;
        private bool selectingRegion;

        private RegionPicker(Bitmap snapshot, Rectangle bounds)
        {
            desktop = snapshot;
            Font = new Font("SimSun", 11f);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;
            Bounds = bounds;
            Shown += delegate { Bounds = bounds; Activate(); };
            Cursor = Cursors.Cross;
            KeyDown += delegate(object sender, KeyEventArgs args) {
                if (args.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel;
            };
        }

        public static async Task<T> WithHiddenWindows<T>(System.Windows.Window window, Func<T> pick)
        {
            return await HiddenAsync(window, () => Task.FromResult(pick()));
        }

        public static async Task<T> HiddenAsync<T>(System.Windows.Window window, Func<Task<T>> pick)
        {
            var hidden = new System.Collections.Generic.Stack<IntPtr>();
            try
            {
                for (var current = window; current != null; current = current.Owner)
                {
                    var handle = new WindowInteropHelper(current).Handle;
                    if (Native.ShowWindow(handle, 0)) hidden.Push(handle);
                }
                await Task.Delay(220);
                return await pick();
            }
            finally
            {
                while (hidden.Count > 0) Native.ShowWindow(hidden.Pop(), hidden.Count == 0 ? 5 : 8);
                window.Activate();
            }
        }

        private static Bitmap Snapshot(Rectangle bounds,FullScreenSession session)
        {
            if (session!=null) return session.Snapshot();
            var bitmap=new Bitmap(bounds.Width,bounds.Height,PixelFormat.Format32bppRgb);
            try
            {
                using(var graphics=Graphics.FromImage(bitmap))
                    graphics.CopyFromScreen(bounds.Location,Point.Empty,bounds.Size);
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }

        public static Rectangle? PickRegion(Rectangle bounds, bool client, FullScreenSession session=null)
        {
            if (bounds.Width<=0 || bounds.Height<=0 || (long)bounds.Width*bounds.Height>64L*1024*1024)
                throw new InvalidDataException("当前画面尺寸不支持框选，请手动填写区域。");
            using (var snapshot = Snapshot(bounds,session))
            {
                using (var picker = new RegionPicker(snapshot, bounds) { selectingRegion=true })
                {
                    if (picker.ShowDialog() != DialogResult.OK) return null;
                    var result=picker.selected;
                    if (!client) result.Offset(bounds.Location);
                    return result;
                }
            }
        }

        public static Task<BitmapSource> PickTemplate(System.Windows.Window window,bool full)
        {
            return HiddenAsync<BitmapSource>(window,async delegate {
                if (full) await Task.Delay(3000);
                using(var session=full ? FullScreenSession.IfFullScreen() : null) return Pick(session);
            });
        }

        private static BitmapSource Pick(FullScreenSession session)
        {
            var bounds = session==null ? SystemInformation.VirtualScreen : session.Bounds;
            using (var snapshot = Snapshot(bounds,session))
            {
                using (var picker = new RegionPicker(snapshot, bounds))
                {
                    if (picker.ShowDialog() != DialogResult.OK) return null;
                    var selection = picker.selected;
                    IconRule.CheckSize(selection.Width, selection.Height);
                    using (var cropped = snapshot.Clone(selection, PixelFormat.Format24bppRgb))
                    using (var stream = new MemoryStream())
                    {
                        cropped.Save(stream, ImageFormat.Png);
                        stream.Position = 0;
                        return IconRule.ReadImage(stream);
                    }
                }
            }
        }

        protected override void OnMouseDown(MouseEventArgs args)
        {
            if (args.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; return; }
            if (args.Button != MouseButtons.Left) return;
            start = args.Location;
            dragging = true;
            Capture = true;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs args)
        {
            if (!dragging) return;
            selected = Rectangle.Intersect(ClientRectangle, Rectangle.FromLTRB(
                Math.Min(start.X, args.X), Math.Min(start.Y, args.Y), Math.Max(start.X, args.X), Math.Max(start.Y, args.Y)));
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs args)
        {
            if (!dragging || args.Button != MouseButtons.Left) return;
            OnMouseMove(args);
            dragging = false;
            Capture = false;
            if (selected.Width > 0 && selected.Height > 0) DialogResult = DialogResult.OK;
            else Invalidate();
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            var canvas = args.Graphics;
            canvas.DrawImageUnscaled(desktop, Point.Empty);
            using (var shade = new SolidBrush(Color.FromArgb(98, 12, 19, 52)))
                canvas.FillRectangle(shade, ClientRectangle);
            if (dragging && selected.Width > 0 && selected.Height > 0)
            {
                canvas.DrawImage(desktop, selected, selected, GraphicsUnit.Pixel);
                using (var outline = new Pen(Color.FromArgb(86, 231, 255), 2))
                    canvas.DrawRectangle(outline, selected);
            }
            string label = dragging ? string.Format("{0} × {1} 像素    松开完成  ·  右键取消", selected.Width, selected.Height) :
                selectingRegion ? "拖动鼠标框选识图区域    Esc 或右键取消" :
                "拖动鼠标框选图片（宽高各 8 至 4096 像素）    Esc 或右键取消";
            var size = TextRenderer.MeasureText(label, Font);
            var screen = RectangleToClient(Screen.FromPoint(Cursor.Position).Bounds);
            var tip = new Rectangle(screen.Left + (screen.Width - size.Width) / 2 - 12, screen.Top + 24, size.Width + 24, size.Height + 16);
            if (tip.Contains(PointToClient(Cursor.Position)) || tip.IntersectsWith(selected)) tip.Y = screen.Bottom - tip.Height - 24;
            using (var fill = new SolidBrush(Color.FromArgb(49, 75, 184))) canvas.FillRectangle(fill, tip);
            TextRenderer.DrawText(canvas, label, Font, tip, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}
