using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MouseStudio
{
    internal sealed class ImagePointEditor
    {
        private readonly Window window;
        private readonly Grid zoom, mark;
        private readonly ScrollViewer viewport;
        private readonly TextBox posX, posY;
        private readonly TextBlock hint;
        private readonly Button apply;
        private readonly int width, height;
        private int x, y;
        private double scale;
        private bool updating, fit = true;

        public ImagePointEditor(Window owner, IconEntry row)
        {
            window = Program.LoadWindow("ImagePointEditor.xaml");
            window.Owner = owner;
            window.MaxHeight = Math.Max(window.MinHeight, SystemParameters.WorkArea.Height - 40);
            width = row.Image.PixelWidth;
            height = row.Image.PixelHeight;
            x = width / 2 + row.OffsetX;
            y = height / 2 + row.OffsetY;
            viewport = Find<ScrollViewer>("Viewport");
            zoom = Find<Grid>("Zoom");
            mark = Find<Grid>("Mark");
            posX = Find<TextBox>("PosX");
            posY = Find<TextBox>("PosY");
            hint = Find<TextBlock>("Hint");
            apply = Find<Button>("UsePoint");
            Find<TextBlock>("Heading").Text = "第 " + row.Number + " 步的点击位置";
            Find<TextBlock>("Size").Text = string.Format("{0} × {1} 像素    ·    图片左上角为 (0, 0)", width, height);
            Find<Image>("Picture").Source = row.Image;
            zoom.MouseLeftButtonDown += delegate(object sender, System.Windows.Input.MouseButtonEventArgs args) {
                Choose(args.GetPosition(zoom));
                apply.Focus();
            };
            viewport.PreviewMouseWheel += delegate(object sender, System.Windows.Input.MouseWheelEventArgs args) {
                if (args.Delta != 0) Magnify(args.Delta > 0 ? 1.5 : 1 / 1.5);
                args.Handled = true;
            };
            viewport.SizeChanged += delegate { if (fit) Fit(); };
            Find<Button>("Fit").Click += delegate { Fit(); };
            Find<Button>("Actual").Click += delegate { SetZoom(1, false); };
            Find<Button>("Minus").Click += delegate { Magnify(0.5); };
            Find<Button>("Plus").Click += delegate { Magnify(2); };
            Find<Button>("Center").Click += delegate { Select(width / 2, height / 2, true); };
            Find<Button>("Left").Click += delegate { Select(x - 1, y, true); };
            Find<Button>("Right").Click += delegate { Select(x + 1, y, true); };
            Find<Button>("Up").Click += delegate { Select(x, y - 1, true); };
            Find<Button>("Down").Click += delegate { Select(x, y + 1, true); };
            posX.TextChanged += delegate { ReadFields(); };
            posY.TextChanged += delegate { ReadFields(); };
            apply.Click += delegate {
                row.OffsetX = x - width / 2;
                row.OffsetY = y - height / 2;
                window.DialogResult = true;
            };
            window.Loaded += delegate { Fit(); Display(); };
        }

        private T Find<T>(string name) where T : class { return (T)window.FindName(name); }
        public bool Show() { return window.ShowDialog() == true; }

        private void Choose(Point pixel)
        {
            if (zoom.ActualWidth <= 0 || zoom.ActualHeight <= 0) return;
            Select((int)(pixel.X * width / zoom.ActualWidth), (int)(pixel.Y * height / zoom.ActualHeight), false);
        }

        private void Fit()
        {
            if (viewport.ActualWidth < 2 || viewport.ActualHeight < 2) return;
            SetZoom(Math.Min((viewport.ActualWidth - 2) / width, (viewport.ActualHeight - 2) / height), true);
        }

        private void Magnify(double factor) { SetZoom(scale * factor, false); }

        private void SetZoom(double value, bool fitting)
        {
            fit = fitting;
            scale = Math.Max(0.01, Math.Min(16, value));
            zoom.Width = width * scale;
            zoom.Height = height * scale;
            Find<TextBlock>("Percent").Text = (scale * 100).ToString("0.#") + "%";
            Find<Button>("Plus").IsEnabled = scale < 16;
            Find<Button>("Minus").IsEnabled = scale > 0.01;
            PositionMarker();
            if (!fit) Reveal(true);
        }

        private void Reveal(bool center)
        {
            viewport.UpdateLayout();
            double left = (x + 0.5) * scale, top = (y + 0.5) * scale;
            if (center || left < viewport.HorizontalOffset + 14 || left > viewport.HorizontalOffset + viewport.ViewportWidth - 14)
                viewport.ScrollToHorizontalOffset(left - viewport.ViewportWidth / 2);
            if (center || top < viewport.VerticalOffset + 14 || top > viewport.VerticalOffset + viewport.ViewportHeight - 14)
                viewport.ScrollToVerticalOffset(top - viewport.ViewportHeight / 2);
        }

        private void PositionMarker()
        {
            Canvas.SetLeft(mark, (x + 0.5) * scale - mark.Width / 2);
            Canvas.SetTop(mark, (y + 0.5) * scale - mark.Height / 2);
        }

        private void ReadFields()
        {
            if (updating) return;
            int column, line;
            bool valid = int.TryParse(posX.Text, out column) && column >= 0 && column < width;
            valid &= int.TryParse(posY.Text, out line) && line >= 0 && line < height;
            apply.IsEnabled = valid;
            mark.Visibility = valid ? Visibility.Visible : Visibility.Collapsed;
            hint.Foreground = valid ? Brushes.SlateGray : Brushes.Crimson;
            if (!valid)
            {
                hint.Text = string.Format("请填写图内坐标。X 范围为 0 至 {0}，Y 范围为 0 至 {1}。", width - 1, height - 1);
                return;
            }
            x = column;
            y = line;
            PositionMarker();
            if (!fit) Reveal(false);
            hint.Text = "在图上单击选点，滚轮围绕选点缩放。回放时点击橙色标记的中心。";
        }

        private void Display()
        {
            updating = true;
            posX.Text = x.ToString();
            posY.Text = y.ToString();
            updating = false;
            ReadFields();
        }

        private void Select(int column, int line, bool reveal)
        {
            x = Math.Max(0, Math.Min(width - 1, column));
            y = Math.Max(0, Math.Min(height - 1, line));
            Display();
            if (reveal && !fit) Reveal(false);
        }
    }
}
