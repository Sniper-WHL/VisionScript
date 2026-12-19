using System;
using System.Drawing;
using System.IO;
using System.Runtime.Serialization;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MouseStudio
{
    [DataContract]
    internal sealed class SearchRegion
    {
        [DataMember(Name="x", IsRequired=true)] public int X { get; private set; }
        [DataMember(Name="y", IsRequired=true)] public int Y { get; private set; }
        [DataMember(Name="width", IsRequired=true)] public int Width { get; private set; }
        [DataMember(Name="height", IsRequired=true)] public int Height { get; private set; }
        public SearchRegion(int x, int y, int w, int h) { X=x; Y=y; Width=w; Height=h; }
        public Rectangle Bounds { get { return new Rectangle(X,Y,Width,Height); } }
        public override string ToString() { return string.Format("({0}, {1})  {2} × {3}", X,Y,Width,Height); }
        public void Validate(BitmapSource image)
        {
            if (X < -1000000 || Y < -1000000 || X > 1000000 || Y > 1000000 ||
                Width < 1 || Height < 1 || Width > 1000000 || Height > 1000000)
                throw new InvalidDataException("区域坐标须在正负 1000000 以内，宽和高为 1 至 1000000 的整数。");
            if (Width < image.PixelWidth || Height < image.PixelHeight)
                throw new InvalidDataException("识图区域小于模板。宽高至少需要 " + image.PixelWidth + " × " + image.PixelHeight + " 像素。");
        }
    }

    [DataContract]
    internal sealed class IconRule
    {
        public const int MaxSide = 4096;
        public const int MaxImageBytes = 80 * 1024 * 1024;
        public const int MaxTotalPixels = 64 * 1024 * 1024;
        public const int DefaultBeforeClickMs = 500;
        [DataMember(Name = "png", EmitDefaultValue = false)] private string png;
        [DataMember(Name = "similarity", EmitDefaultValue = false)] public int Similarity { get; private set; }
        [DataMember(Name = "keyCode", EmitDefaultValue = false)] public int KeyCode { get; private set; }
        [DataMember(Name = "holdMs", EmitDefaultValue = false)] public int HoldMs { get; private set; }
        [DataMember(Name = "requiresMatch", EmitDefaultValue = false)] public bool RequiresMatch { get; private set; }
        // Older scripts omit this field and keep their original skip-on-miss behavior.
        [DataMember(Name = "waitForIcon", EmitDefaultValue = false)] public bool WaitForIcon { get; private set; }
        public bool IsKey { get { return KeyCode != 0; } }
        [DataMember(Name = "flow", EmitDefaultValue = false)] public StepFlow Flow { get; private set; }
        public bool IsDecision { get { return Flow != null && Flow.IsDecision; } }
        public bool IsClick { get { return !IsKey && !IsDecision; } }
        [DataMember(Name="region", EmitDefaultValue=false)] public SearchRegion Region { get; private set; }
        public IconRule WithRegion(SearchRegion region)
        {
            var rule = (IconRule)MemberwiseClone();
            rule.Region = region;
            rule.Validate();
            return rule;
        }
        public IconRule WithFlow(StepFlow flow)
        {
            var rule = (IconRule)MemberwiseClone();
            rule.Flow = flow == null || flow.Empty ? null : flow.Copy();
            return rule;
        }
        // A missing value in an older script is distinct from an explicit zero.
        [DataMember(Name = "beforeClickMs", EmitDefaultValue = false)] private int? beforeClickMs;
        public int BeforeClickMs { get { return IsKey ? 0 : (beforeClickMs ?? DefaultBeforeClickMs); } }
        [DataMember(Name = "waitMs", EmitDefaultValue = false)] public int WaitMs { get; private set; }
        [DataMember(Name = "offsetX", EmitDefaultValue = false)] public int OffsetX { get; private set; }
        [DataMember(Name = "offsetY", EmitDefaultValue = false)] public int OffsetY { get; private set; }
        public BitmapSource Preview { get; private set; }
        public IconMatcher Matcher { get; private set; }
        public BitmapSource Thumbnail
        {
            get { return Matcher==null ? Preview : Matcher.ButtonPreview ?? Preview; }
        }

        public static void CheckSize(int width, int height)
        {
            if (width < 8 || height < 8 || width > MaxSide || height > MaxSide)
                throw new InvalidDataException("图片宽、高须各为 8 至 " + MaxSide + " 像素。");
        }

        public static BitmapSource ReadImage(Stream stream)
        {
            if (stream.Length > MaxImageBytes) throw new InvalidDataException("请使用 80 MB 以内的图片。");
            try
            {
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand);
                var frame = decoder.Frames[0];
                CheckSize(frame.PixelWidth, frame.PixelHeight);
                var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
                int width = frame.PixelWidth, height = frame.PixelHeight;
                var pixels = new int[width * height];
                converted.CopyPixels(pixels, width * 4, 0);
                var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
                image.Freeze();
                return image;
            }
            catch (InvalidDataException) { throw; }
            catch (Exception ex) { throw new InvalidDataException("无法读取图标，请重新框选或选择有效的图片。", ex); }
        }

        private IconRule() { }

        internal static int ScaleSide(int size,double scale)
        {
            return (int)Math.Round(size*scale,MidpointRounding.AwayFromZero);
        }

        private static int ScaleOffset(int offset,int oldSize,int newSize)
        {
            // Pixel centers for in-image points; legacy scripts also support external offsets.
            int index=oldSize/2+offset;
            if(index<0 || index>=oldSize) return ScaleSide(offset,(double)newSize/oldSize);
            return (int)((index+.5)*newSize/oldSize)-newSize/2;
        }

        internal IconRule ForMatch(double scale)
        {
            int width=Preview.PixelWidth, height=Preview.PixelHeight;
            int w=ScaleSide(width,scale),h=ScaleSide(height,scale);
            CheckSize(w,h);
            var image=new TransformedBitmap(Preview,new ScaleTransform((double)w/width,(double)h/height));
            image.Freeze();
            var copy=(IconRule)MemberwiseClone();
            copy.Preview=image;
            copy.Matcher=new IconMatcher(image,Similarity);
            copy.OffsetX=ScaleOffset(OffsetX,width,image.PixelWidth);
            copy.OffsetY=ScaleOffset(OffsetY,height,image.PixelHeight);
            return copy;
        }

        public static IconRule KeyStroke(int code, int holdMs, int waitMs, bool requiresMatch)
        {
            if (code == 0) throw new InvalidDataException("请选择按键。");
            var rule = new IconRule { KeyCode = code, HoldMs = holdMs, WaitMs = waitMs, RequiresMatch = requiresMatch };
            rule.Validate();
            return rule;
        }

        public IconRule(BitmapSource image, int similarity, int waitMs = 0, int offsetX = 0, int offsetY = 0,
                        bool waitForIcon = false, int beforeClickMs = DefaultBeforeClickMs)
        {
            CheckSize(image.PixelWidth, image.PixelHeight);
            Similarity = similarity;
            WaitForIcon = waitForIcon;
            this.beforeClickMs = beforeClickMs;
            WaitMs = waitMs;
            OffsetX = offsetX;
            OffsetY = offsetY;
            using (var output = new MemoryStream())
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                encoder.Save(output);
                png = Convert.ToBase64String(output.GetBuffer(), 0, (int)output.Length);
            }
            if (image.IsFrozen && image.Format == PixelFormats.Bgra32) Preview = image;
            Validate();
        }

        public IconRule Configure(int similarity, int waitMs, int offsetX, int offsetY, bool waitForIcon, int beforeClickMs)
        {
            var rule = (IconRule)MemberwiseClone();
            if (Similarity != similarity) rule.Matcher = null;
            rule.Similarity = similarity;
            rule.WaitForIcon = waitForIcon;
            rule.beforeClickMs = beforeClickMs;
            rule.WaitMs = waitMs;
            rule.OffsetX = offsetX;
            rule.OffsetY = offsetY;
            rule.Validate();
            return rule;
        }

        public void Validate()
        {
            if (WaitMs < 0 || WaitMs > MouseScript.MaxDuration)
                throw new InvalidDataException("执行后等待须为 0 至 86400000 毫秒。");
            if (IsKey)
            {
                if (Region != null) throw new InvalidDataException("按键不支持识图区域。");
                if (beforeClickMs.HasValue) throw new InvalidDataException("按键步骤不能设置点击前等待。");
                if (WaitForIcon) throw new InvalidDataException("只有识图步骤可以设置等待图标出现。");
                if (png != null || !KeyChoice.Supported(KeyCode) || HoldMs < 0 || HoldMs > MouseScript.MaxDuration)
                    throw new InvalidDataException("请选择可用按键，按住时长须为 0 至 86400000 毫秒。");
                return;
            }
            if (BeforeClickMs < 0 || BeforeClickMs > MouseScript.MaxDuration)
                throw new InvalidDataException("点击前等待须为 0 至 86400000 毫秒。");
            if (RequiresMatch || HoldMs != 0) throw new InvalidDataException("识图步骤包含无效的键盘参数。");
            if (OffsetX < -32768 || OffsetX > 32767 || OffsetY < -32768 || OffsetY > 32767)
                throw new InvalidDataException("坐标偏移须为 -32768 至 32767 之间的整数。");
            if (Similarity < 85 || Similarity > 100 || string.IsNullOrEmpty(png) || png.Length > (MaxImageBytes + 2) / 3 * 4)
                throw new InvalidDataException("脚本的图标或相似度设置无效。");
            if (Matcher != null)
            {
                if (Region != null) Region.Validate(Preview);
                return;
            }
            try
            {
                if (Preview == null)
                    using (var input = new MemoryStream(Convert.FromBase64String(png)))
                        Preview = ReadImage(input);
            }
            catch (FormatException ex) { throw new InvalidDataException("脚本中的图标数据已损坏。", ex); }
            if (Region != null) Region.Validate(Preview);
            Matcher = new IconMatcher(Preview, Similarity);
        }
    }

    internal sealed class IconMatcher
    {
        private readonly int width, height, tolerance, count;
        private readonly int[] pixels, positions;
        private readonly int[] mask;
        private readonly int split;
        internal BitmapSource ButtonPreview { get; private set; }

        public IconMatcher(BitmapSource image, int similarity)
        {
            width = image.PixelWidth;
            height = image.PixelHeight;
            tolerance = (100 - similarity) * 765 / 100;
            pixels = new int[width * height];
            image.CopyPixels(pixels, width * 4, 0);
            long red = 0, green = 0, blue = 0;
            for (int index = 0; index < pixels.Length; index++)
            {
                int color = pixels[index];
                if ((uint)color >> 24 < 224) continue;
                count++;
                red += (color >> 16) & 255;
                green += (color >> 8) & 255;
                blue += color & 255;
            }
            if (count < 32) throw new InvalidDataException("图标中的不透明像素太少，请直接框选屏幕上的图标。");
            // A sparse template may deliberately isolate a heading and a button.
            // Require a pass in both bands so the larger one cannot obscure a label mismatch.
            if (count<=pixels.Length/16)
            {
                mask=new int[count];
                int previous=-1,used=0;
                for (int i=0;i<pixels.Length;i++)
                {
                    if ((uint)pixels[i]>>24<224) continue;
                    if (used>=32 && count-used>=32 && i/width-previous>height/2) split=used;
                    previous=i/width;
                    mask[used++]=i;
                }
                if(split>0)
                {
                    int x1=width,x2=0,y1=mask[split]/width,y2=mask[count-1]/width;
                    for(int i=split;i<count;i++)
                    {
                        int x=mask[i]%width;
                        x1=Math.Min(x1,x);
                        x2=Math.Max(x2,x);
                    }
                    var crop=new CroppedBitmap(image,new System.Windows.Int32Rect(x1,y1,x2-x1+1,y2-y1+1));
                    crop.Freeze();
                    ButtonPreview=crop;
                }
            }
            int average = (int)((red / count << 16) | (green / count << 8) | (blue / count));
            int first = Farthest(average);
            int second = Farthest(pixels[first]);
            if (Difference(pixels[first], pixels[second]) < 60)
                throw new InvalidDataException("图标颜色过于单一。请框选带有明显图案或文字的区域。");
            positions = new int[Math.Min(128, count)];
            positions[0] = first;
            positions[1] = second;
            int sample = 2, visible = 0;
            for (int index = 0; index < pixels.Length && sample < positions.Length; index++)
            {
                if ((uint)pixels[index] >> 24 < 224 || index == first || index == second) continue;
                if (visible++ == (long)(sample - 2) * (count - 2) / (positions.Length - 2))
                    positions[sample++] = index;
            }
        }

        private int Farthest(int color)
        {
            int best = 0, distance = -1;
            for (int index = 0; index < pixels.Length; index++)
            {
                if ((uint)pixels[index] >> 24 < 224) continue;
                int diff = Difference(pixels[index], color);
                if (diff > distance) { distance = diff; best = index; }
            }
            return best;
        }

        private static int Difference(int left, int right)
        {
            return Math.Abs((left & 255) - (right & 255)) +
                   Math.Abs(((left >> 8) & 255) - ((right >> 8) & 255)) +
                   Math.Abs(((left >> 16) & 255) - ((right >> 16) & 255));
        }

        public Point? Find(int[] frame, int stride, int rows, CancellationToken token,
                           Func<Point, bool> allowed = null, Point? requiredCenter = null)
        {
            double score;
            return FindScored(frame, stride, rows, token, out score, allowed, requiredCenter);
        }

        public Point? FindScored(int[] frame, int stride, int rows, CancellationToken token, out double score,
                                Func<Point, bool> allowed = null, Point? requiredCenter = null, Rectangle? limits = null)
        {
            score = 0;
            token.ThrowIfCancellationRequested();
            if (stride < width || rows < height) return null;
            var bounds = new Rectangle(0,0,stride,rows);
            if (limits.HasValue) bounds.Intersect(limits.Value);
            int firstX = bounds.Left, firstY = bounds.Top, lastX = bounds.Right - width, lastY = bounds.Bottom - height;
            if (lastX < firstX || lastY < firstY) return null;
            if (requiredCenter.HasValue)
            {
                firstX = requiredCenter.Value.X - width / 2;
                firstY = requiredCenter.Value.Y - height / 2;
                if (firstX < bounds.Left || firstY < bounds.Top || firstX > lastX || firstY > lastY) return null;
                lastX = firstX;
                lastY = firstY;
            }
            var offsets = new int[positions.Length];
            for (int index = 0; index < offsets.Length; index++)
                offsets[index] = positions[index] / width * stride + positions[index] % width;
            int primary = pixels[positions[0]], secondary = pixels[positions[1]];
            int contrast = Difference(primary, secondary);
            int anchorLimit = Math.Min(contrast * 2 / 3, tolerance * 4);
            int sampleLimit = positions.Length * tolerance * 2;
            long bestError = (long)tolerance * count + 1;
            Point? best = null;
            for (int top = firstY; top <= lastY; top++)
            {
                token.ThrowIfCancellationRequested();
                int line = top * stride;
                for (int left = firstX; left <= lastX; left++)
                {
                    int start = line + left;
                    int first = frame[start + offsets[0]];
                    int error = Difference(first, primary);
                    if (error > anchorLimit) continue;
                    int second = frame[start + offsets[1]];
                    int delta = Difference(second, secondary);
                    if (delta > anchorLimit || Difference(first, second) < contrast / 2) continue;
                    error += delta;
                    for (int index = 2; index < offsets.Length && error <= sampleLimit && error < bestError; index++)
                        error += Difference(frame[start + offsets[index]], pixels[positions[index]]);
                    if (error >= bestError || error > sampleLimit) continue;
                    long total = Compare(frame, start, stride, bestError, token);
                    if (total >= bestError) continue;
                    var center = new Point(left + width / 2, top + height / 2);
                    if (allowed != null && !allowed(center)) continue;
                    score = 100.0 * (1.0 - total / (765.0 * count));
                    if (total == 0) return center;
                    bestError = total;
                    best = center;
                }
            }
            return best;
        }

        private long Compare(int[] frame, int start, int stride, long limit, CancellationToken token)
        {
            long total = 0;
            if(mask!=null)
            {
                long firstBand=0;
                for(int i=0;i<mask.Length;i++)
                {
                    if((i&2047)==0) token.ThrowIfCancellationRequested();
                    if(i==split && split>0)
                    {
                        firstBand=total;
                        if(firstBand>(long)tolerance*split) return limit;
                    }
                    int k=mask[i];
                    total+=Difference(frame[start+k/width*stride+k%width],pixels[k]);
                    if(total>=limit) return total;
                }
                if(split>0 && total-firstBand>(long)tolerance*(count-split)) return limit;
                return total;
            }
            int index = 0;
            for (int row = 0; row < height; row++, start += stride)
            {
                if ((row & 31) == 0) token.ThrowIfCancellationRequested();
                for (int column = 0; column < width; column++)
                {
                    int pixel = pixels[index++];
                    if ((uint)pixel >> 24 < 224) continue;
                    total += Difference(frame[start + column], pixel);
                    if (total >= limit) return total;
                }
            }
            return total;
        }
    }
}
