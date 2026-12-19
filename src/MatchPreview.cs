using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace MouseStudio
{
    internal sealed class MatchPreview
    {
        public BitmapSource Image;
        public Rectangle Bounds;
        public Point Target;
        public double Score;
        public long ElapsedMs;
        public string ScaleText="100%";
        public bool Found { get { return Image != null; } }

        // Keep only a small annotated crop in memory, never the captured desktop.
        public static MatchPreview Render(IconRule rule, int[] frame, Size frameSize, Rectangle limits,
                                          Point center, Point origin, double score)
        {
            int w=rule.Preview.PixelWidth, h=rule.Preview.PixelHeight;
            var box = new Rectangle(center.X-w/2,center.Y-h/2,w,h);
            var p = new Point(center.X+rule.OffsetX,center.Y+rule.OffsetY);
            var crop=box;
            crop.Inflate(Math.Max(70,w/3), Math.Max(36,h/3));
            crop.Intersect(limits);
            double z=Math.Min(5,Math.Min(960.0/crop.Width,420.0/crop.Height));
            int pw=Math.Max(1,(int)Math.Ceiling(crop.Width*z)), ph=Math.Max(1,(int)Math.Ceiling(crop.Height*z));
            var pixels=new int[pw*ph];
            for(int y=0;y<ph;y++)
            {
                int start=(crop.Top+(int)(y/z))*frameSize.Width+crop.Left;
                for(int x=0;x<pw;x++) pixels[y*pw+x]=frame[start+(int)(x/z)];
            }
            using(var bitmap=new Bitmap(pw,ph,PixelFormat.Format32bppRgb))
            {
                var rect=new Rectangle(0,0,pw,ph);
                var bits=bitmap.LockBits(rect,ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
                try { Marshal.Copy(pixels,0,bits.Scan0,pixels.Length); }
                finally { bitmap.UnlockBits(bits); }
                using(var g=Graphics.FromImage(bitmap))
                using(var halo=new Pen(Color.FromArgb(215,20,40,77),5))
                using(var outline=new Pen(Color.FromArgb(64,255,191),3))
                {
                    g.SmoothingMode=SmoothingMode.AntiAlias;
                    float left=(float)((box.Left-crop.Left)*z), top=(float)((box.Top-crop.Top)*z);
                    g.DrawRectangle(halo,left,top,(float)(w*z)-1,(float)(h*z)-1);
                    g.DrawRectangle(outline,left,top,(float)(w*z)-1,(float)(h*z)-1);
                    float x=(float)((p.X-crop.Left+.5)*z), y=(float)((p.Y-crop.Top+.5)*z);
                    g.FillEllipse(Brushes.White,x-8,y-8,16,16);
                    g.FillEllipse(Brushes.OrangeRed,x-6,y-6,12,12);
                }
                bits=bitmap.LockBits(rect,ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
                try { Marshal.Copy(bits.Scan0,pixels,0,pixels.Length); }
                finally { bitmap.UnlockBits(bits); }
            }
            var image=BitmapSource.Create(pw,ph,96,96,System.Windows.Media.PixelFormats.Bgr32,null,pixels,pw*4);
            image.Freeze();
            box.Offset(origin);
            p.Offset(origin);
            return new MatchPreview { Image=image, Target=p, Bounds=box, Score=score };
        }
    }
}
