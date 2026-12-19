using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;

namespace MouseStudio
{
    internal sealed class IconPlayback
    {
        internal enum Phase { Searching, NoFrame, BeforeClick, Deciding, Checking, Retrying }
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr destination, uint flags);
        private const uint ClientOnly = 1, RenderFullContent = 2;
        private const int RetryMs = 250;
        private enum Attempt { Clicked, Missing, NoFrame, Skip, Found, Confirmed }
        private enum Mode { Click, Probe, Retry, Test }
        private MatchPreview preview;
        internal bool Remote;
        internal FullScreenSession FullScreen;
        private readonly RemoteTemplates variants=new RemoteTemplates();
        private string problem;
        private Rectangle lastArea;
        private string lastProblem;
        public Action<string> Trace;
        private void Log(string text) { if (Trace != null) Trace(text); }
        private const int MaxFramePixels = 32 * 1024 * 1024;
        private static int printing;
        private readonly WindowPlayback background;
        private readonly Func<MouseStep, bool, bool> send;
        private readonly CancellationToken token;
        private int[] frameBuffer;
        private int clicked, skipped, unavailable, decisions, positive, failed, retries, lastFailure;
        private int timedOut, lastTimeout;

        public IconPlayback(WindowPlayback background,
                            Func<MouseStep, bool, bool> send, CancellationToken token)
        {
            this.background = background;
            this.send = background == null ? send : background.TrySendClientMouse;
            this.token = token;
        }

        public string Summary()
        {
            string result = string.Format("识图点击 {0} 次，跳过 {1} 次。", clicked, skipped);
            if (unavailable > 0) result += string.Format("其中 {0} 次无法获取画面。", unavailable);
            if (timedOut > 0) result += string.Format("找图超时 {0} 次，最近一次在第 {1} 步。", timedOut, lastTimeout);
            if (decisions > 0) result += string.Format("图片判断 {0} 次，找到 {1} 次。", decisions, positive);
            if (retries > 0 || failed > 0) result += string.Format("重试 {0} 次，验证失败 {1} 次。", retries, failed);
            if (lastFailure > 0) result += string.Format("最近一次验证失败在第 {0} 步。", lastFailure);
            return result;
        }

        // Use the same input-free scan as the test button. A probe never advances the
        // player or sends an input. The chosen step is re-read by normal playback.
        public FullEntryMode WaitForEntry(MouseScript script,FullEntryMode requested)
        {
            if(FullScreen==null || !FullScreen.Seeking || !Player.CanDetectEntry(script))
                throw new InvalidOperationException("当前脚本不支持等待起始画面。");
            Log(requested==FullEntryMode.Automatic ? "等待第 1 或第 2 步的图片，优先识别游戏画面。" :
                requested==FullEntryMode.InGame ? "等待第 2 步的图片。" : "等待第 1 步的图片。");
            var clock=Stopwatch.StartNew();
            long nextHint=5000;
            for(;;)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if(FullScreen.TryObserve())
                    {
                        for(int index=1;index>=0;index--)
                        {
                            if(index==1 && requested==FullEntryMode.Launcher ||
                               index==0 && requested==FullEntryMode.InGame) continue;
                            var match=Inspect(script.Icons[index],Mode.Test,null);
                            preview=null;
                            if(match!=Attempt.Found) continue;
                            var selected=index==1 ? FullEntryMode.InGame : FullEntryMode.Launcher;
                            FullScreen.ConfirmEntry(selected);
                            Log(index==1 ? "已识别游戏画面，从第 2 步开始。" : "已识别启动器，从第 1 步开始。");
                            return selected;
                        }
                    }
                }
                catch(FullScreenChanged) { /* Another foreground window may appear on the next scan. */ }
                if(clock.ElapsedMilliseconds>=nextHint)
                {
                    Log("仍在等待起始图片，请让目标画面在前台显示。可按 F9 或 Ctrl+Alt+0 停止。");
                    nextHint=clock.ElapsedMilliseconds+30000;
                }
                token.WaitHandle.WaitOne(RetryMs);
            }
        }

        // One capture pass only, without any wait, retry, flow evaluation or input dispatch.
        public MatchPreview Test(IconRule rule)
        {
            if (rule.IsKey) throw new InvalidOperationException("按键不能进行识图测试。");
            preview = null;
            var clock = Stopwatch.StartNew();
            var result = Inspect(rule, Mode.Test, null);
            if (result == Attempt.NoFrame) throw new InvalidOperationException(problem ?? "无法读取画面，请检查目标窗口是否可见。");
            if (result == Attempt.Skip) throw new InvalidOperationException("区域在当前画面外、范围过小或点击位置不可用。");
            if (preview == null) preview = new MatchPreview();
            preview.ElapsedMs = clock.ElapsedMilliseconds;
            return preview;
        }

        public StepOutcome RunOnce(IconRule rule, Action<Phase> reportWait = null, int stepNumber = 0)
        {
            Phase? lastPhase = null;
            var waitingSince=Stopwatch.StartNew();
            long nextHint=5000;
            Action<Phase> report = phase => {
                if (lastPhase != phase && phase == Phase.NoFrame) Log(FullScreen!=null && FullScreen.Transferring ?
                    "等待新的全屏窗口或有效画面，尚未发送输入。" : "暂时无法获取画面。");
                if (lastPhase != phase && phase == Phase.Searching && FullScreen!=null)
                    Log("已读取画面，未找到可点击的目标图，继续等待。");
                if (reportWait != null && lastPhase != phase) reportWait(phase);
                lastPhase = phase;
            };
            if (rule.IsDecision)
            {
                report(Phase.Deciding);
                bool? visible = Visible(rule);
                if (!visible.HasValue) throw new InvalidOperationException("无法获取画面，已停止脚本，未执行图片判断的任一分支。");
                decisions++;
                if (visible.Value) positive++;
                return visible.Value ? StepOutcome.Success : StepOutcome.Failure;
            }
            int limit = rule.WaitForIcon && rule.Flow != null ? rule.Flow.SearchTimeoutMs : 0;
            var searchClock = limit > 0 ? Stopwatch.StartNew() : null;
            bool noFrame = false;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (searchClock != null && searchClock.ElapsedMilliseconds >= limit) break;
                Attempt result;
                try { result = Inspect(rule, Mode.Click, report, searchClock); }
                catch(FullScreenChanged)
                {
                    if(FullScreen==null || !FullScreen.Transferring) throw;
                    result=Attempt.NoFrame;
                }
                if (result == Attempt.Clicked)
                {
                    clicked++;
                    if (rule.Flow == null || !rule.Flow.Verifies || Verify(rule, report)) return StepOutcome.Success;
                    failed++;
                    lastFailure = stepNumber;
                    return StepOutcome.Failure;
                }
                noFrame = result == Attempt.NoFrame;
                if(result==Attempt.Skip && FullScreen!=null && FullScreen.Transferring)
                    throw new InvalidOperationException("第 2 步识图区域或点击位置在全屏范围外，已停止接续。");
                if (!rule.WaitForIcon || result == Attempt.Skip)
                {
                    Log(result == Attempt.Skip ? "识图区域或点击位置不可用，跳过。" :
                        noFrame ? "无法取得画面，跳过。" : "未找到图片，跳过点击。");
                    if (noFrame) unavailable++;
                    skipped++;
                    return StepOutcome.Failure;
                }
                report(noFrame ? Phase.NoFrame : Phase.Searching);
                if (!noFrame && waitingSince.ElapsedMilliseconds>=nextHint)
                {
                    Log("仍在等待图片，已等 "+(waitingSince.ElapsedMilliseconds/1000)+" 秒，本步尚未点击。"+
                        "请确认目标画面可见，并用「区域与测试」检查匹配结果。");
                    nextHint=waitingSince.ElapsedMilliseconds+30000;
                }
                long remaining = searchClock == null ? RetryMs : limit - searchClock.ElapsedMilliseconds;
                if (remaining <= 0) break;
                token.WaitHandle.WaitOne((int)Math.Min(RetryMs, remaining));
            }
            token.ThrowIfCancellationRequested();
            if (FullScreen!=null && FullScreen.Transferring)
                throw new InvalidOperationException("等待全屏第 2 步图片超时，已停止接续。");
            if (noFrame) unavailable++;
            skipped++;
            timedOut++;
            Log("找图超时（" + limit + " 毫秒）" + (noFrame ? "，无法取得画面。" : "。"));
            lastTimeout = stepNumber;
            return StepOutcome.SearchTimeout;
        }

        private bool? Visible(IconRule rule)
        {
            var result = Inspect(rule, Mode.Probe, null);
            if (result == Attempt.Found) return true;
            if (result == Attempt.Missing) return false;
            return null;
        }

        private bool? Confirmed(IconRule rule)
        {
            var flow = rule.Flow;
            return flow.Check == CheckKind.Appears ? Visible(flow.Expected) : !Visible(rule);
        }

        private bool Verify(IconRule rule, Action<Phase> report)
        {
            var flow = rule.Flow;
            for (int retry = 0; ; retry++)
            {
                report(Phase.Checking);
                Log((flow.Check == CheckKind.Appears ? "验证指定图片出现" : "验证原图消失") +
                    "，时限 " + flow.TimeoutMs + " 毫秒。");
                var clock = Stopwatch.StartNew();
                bool? confirmed;
                do
                {
                    token.ThrowIfCancellationRequested();
                    confirmed = Confirmed(rule);
                    if (confirmed == true) { Log("点击验证成功。"); return true; }
                    int left = flow.TimeoutMs - (int)clock.ElapsedMilliseconds;
                    if (left <= 0) break;
                    token.WaitHandle.WaitOne(Math.Min(150, left));
                } while (true);

                // Never repeat an input when the current screen cannot be read.
                Log(confirmed.HasValue ? "验证超时。" : "验证画面不可用，取消重试。");
                if (!confirmed.HasValue || retry >= flow.Retries) return false;
                Log("重试 " + (retry + 1) + " / " + flow.Retries + "，重新查找图片。");
                report(Phase.Retrying);
                var result = Inspect(rule, Mode.Retry, report);
                if (result == Attempt.Confirmed) { Log("重试前验证已成功。"); return true; }
                if (result != Attempt.Clicked)
                {
                    bool success = Confirmed(rule) == true;
                    Log(success ? "复查成功。" : "无法重新点击，验证失败。");
                    return success;
                }
                clicked++;
                retries++;
            }
        }

        private Attempt Inspect(IconRule rule, Mode mode, Action<Phase> report, Stopwatch searchClock = null)
        {
            problem=null;
            token.ThrowIfCancellationRequested();
            if (FullScreen!=null && !FullScreen.ReadyForImage()) return Attempt.NoFrame;
            if (background != null)
            {
                Rectangle client;
                if (!background.Available || !WindowPlayback.GetClientRect(background.Target.Handle, out client))
                    return Attempt.NoFrame;
                return Search(rule, new Rectangle(background.Target.ClientOrigin(), client.Size), mode, report, searchClock);
            }

            // Virtual-screen coordinates can be negative. Search once across monitor edges
            // where possible, falling back to separate captures for very large desktops.
            var desktop = FullScreen==null ? Forms.SystemInformation.VirtualScreen : FullScreen.Bounds;
            if (rule.Region != null)
            {
                desktop.Intersect(rule.Region.Bounds);
                if (TooSmall(desktop,rule))
                    return Attempt.Skip;
            }
            if ((long)desktop.Width * desktop.Height <= MaxFramePixels) return Search(rule, desktop, mode, report, searchClock);
            Attempt fallback = Attempt.Missing;
            foreach (var screen in Forms.Screen.AllScreens)
            {
                token.ThrowIfCancellationRequested();
                var tile = Rectangle.Intersect(desktop,screen.Bounds);
                if (TooSmall(tile,rule)) continue;
                var result = Search(rule, tile, mode, report, searchClock);
                if (result == Attempt.Clicked || result == Attempt.Found || result == Attempt.Confirmed) return result;
                if (result != Attempt.Missing) fallback = result;
            }
            return fallback;
        }

        private bool TooSmall(Rectangle bounds,IconRule rule)
        {
            int w=rule.Preview.PixelWidth,h=rule.Preview.PixelHeight;
            if (Remote) { w=Math.Max(8,(w+1)/2); h=Math.Max(8,(h+1)/2); }
            return bounds.Width<w || bounds.Height<h;
        }

        private static bool IsBlack(int[] frame,int stride,Rectangle limits)
        {
            for(int y=limits.Top;y<limits.Bottom;y++)
                for(int i=y*stride+limits.Left,end=i+limits.Width;i<end;i++)
                    if ((frame[i]&0xFFFFFF)!=0) return false;
            return true;
        }

        private static bool HasVisiblePoint(int[] frame,Size size,Point point)
        {
            var rect=new Rectangle(Point.Empty,size);
            if(!rect.Contains(point)) return false;
            rect.Intersect(new Rectangle(point.X-3,point.Y-3,7,7));
            return !IsBlack(frame,size.Width,rect);
        }

        private Attempt Search(IconRule rule, Rectangle area, Mode mode, Action<Phase> report, Stopwatch searchClock)
        {
            if (area.Width <= 0 || area.Height <= 0) return Attempt.Skip;
            if ((long)area.Width * area.Height > MaxFramePixels) return Attempt.NoFrame;
            var limits = new Rectangle(Point.Empty,area.Size);
            // PrintWindow always returns a full client frame. Limit the matcher instead of
            // changing the origin of mouse coordinates or the size of its backing bitmap.
            if (background != null && rule.Region != null)
            {
                limits.Intersect(rule.Region.Bounds);
                if (TooSmall(limits,rule))
                    return Attempt.Skip;
            }
            if (Remote && lastArea!=area)
            {
                lastArea=area;
                Log(string.Format("当前取图范围 ({0}, {1})  {2} × {3}，启用多比例识图。",area.X,area.Y,area.Width,area.Height));
            }
            long remaining = searchClock == null ? 800 : rule.Flow.SearchTimeoutMs - searchClock.ElapsedMilliseconds;
            if (remaining <= 0) return Attempt.Missing;
            int[] frame = Capture(area, (int)Math.Min(800, remaining));
            if (frame == null) return Attempt.NoFrame;
            if ((Remote || FullScreen!=null) && IsBlack(frame,area.Width,limits))
            {
                problem=FullScreen==null ? "识图区域全黑，未执行操作。请确认被控端画面可见，或切到窗口化再试。" :
                    "全屏取图区域全黑，未执行操作。请检查目标程序画面，或改用无边框窗口。";
                if(lastProblem!=problem) Log(problem);
                lastProblem=problem;
                return Attempt.NoFrame;
            }
            lastProblem=null;
            bool probe = mode == Mode.Probe || (mode == Mode.Test && rule.IsDecision);
            bool outOfBounds = false;
            Func<Point, bool> allowed = point => {
                if (!limits.Contains(point))
                {
                    outOfBounds = true;
                    return false;
                }
                if (probe && background != null) return true;
                point.Offset(area.Location);
                if (!Native.OnScreen(point)) { outOfBounds = true; return false; }
                if (FullScreen!=null) return FullScreen.Accepts(point);
                return background != null || TargetWindow.IsExternal(Native.WindowFromPoint(point));
            };
            double score;
            Func<IconRule,Point,bool> eligible = (candidate,point) => {
                if (!allowed(point)) return false;
                if (probe) return true;
                point.Offset(candidate.OffsetX, candidate.OffsetY);
                if(FullScreen!=null && FullScreen.Masked && !HasVisiblePoint(frame,area.Size,point)) return false;
                return allowed(point);
            };
            IconRule matched=rule;
            Point? found;
            if (Remote)
                found=variants.Find(rule,frame,area.Size,limits,token,eligible,
                    ()=>searchClock!=null && searchClock.ElapsedMilliseconds>=rule.Flow.SearchTimeoutMs,out matched,out score);
            else
                found=rule.Matcher.FindScored(frame,area.Width,area.Height,token,out score,p=>eligible(rule,p),limits:limits);
            if (background != null && !background.Available) return Attempt.NoFrame;
            if (FullScreen!=null) FullScreen.EnsureActive();
            if (matched==null && mode==Mode.Probe) return Attempt.NoFrame;
            // A blacked-out area cannot establish that a previous image disappeared.
            if(!found.HasValue && mode==Mode.Probe && FullScreen!=null && FullScreen.Masked) return Attempt.NoFrame;
            if (!found.HasValue) return outOfBounds && !probe ? Attempt.Skip : Attempt.Missing;
            string scale=RemoteTemplates.Label(rule,matched);
            if (Remote && (mode!=Mode.Probe || rule.IsDecision)) Log("匹配缩放 "+scale+"。");
            // Retain the selected size and offset through preview, delay, pixel recheck and click.
            rule=matched;
            var origin = background == null ? area.Location : Point.Empty;
            var center = found.Value;
            center.Offset(origin);
            if (mode == Mode.Test)
            {
                preview = MatchPreview.Render(rule, frame, area.Size, limits, found.Value, origin, score);
                preview.ScaleText=scale;
                return Attempt.Found;
            }
            if (mode == Mode.Probe)
            {
                if (rule.IsDecision) Log(string.Format("匹配度 {0:0.00}%，中心 ({1}, {2})。", score,center.X,center.Y));
                return Attempt.Found;
            }
            // Finding a match in time allows the full pre-click delay. If it vanishes
            // during that delay, a new scan still uses the original step deadline.
            if (searchClock != null && searchClock.ElapsedMilliseconds >= rule.Flow.SearchTimeoutMs)
                return Attempt.Missing;
            Log(string.Format("匹配度 {0:0.00}%，点击位置 ({1}, {2})，等待 {3} 毫秒。",
                score, center.X + rule.OffsetX, center.Y + rule.OffsetY, rule.BeforeClickMs));
            if (rule.BeforeClickMs > 0)
            {
                report(mode == Mode.Retry ? Phase.Retrying : Phase.BeforeClick);
                token.WaitHandle.WaitOne(rule.BeforeClickMs);
                token.ThrowIfCancellationRequested();
            }
            if (mode == Mode.Retry && rule.Flow.Check == CheckKind.Appears)
            {
                var late = Confirmed(rule);
                if (late == true) return Attempt.Confirmed;
                if (!late.HasValue) return Attempt.NoFrame;
            }
            var position = found.Value;
            position.Offset(rule.OffsetX, rule.OffsetY);
            if (background == null)
            {
                // The visible window may have changed during the desktop scan.
                // Recheck the actual pixels immediately before clicking.
                token.ThrowIfCancellationRequested();
                int width = rule.Preview.PixelWidth, height = rule.Preview.PixelHeight;
                var patch = new Rectangle(area.Left + found.Value.X - width / 2,
                    area.Top + found.Value.Y - height / 2, width, height);
                var latest = Capture(patch);
                if (latest == null) return Attempt.NoFrame;
                if(FullScreen!=null && FullScreen.Masked && !HasVisiblePoint(latest,patch.Size,
                    new Point(width/2+rule.OffsetX,height/2+rule.OffsetY))) return Attempt.NoFrame;
                if (!rule.Matcher.Find(latest, width, height, token).HasValue || !allowed(found.Value) || !allowed(position))
                {
                    if (Remote) Log("点击前复查时图片已变化或被遮挡，取消本次点击。");
                    return Attempt.Missing;
                }
                position.Offset(area.Location);
            }
            else
            {
                Rectangle current;
                if (!background.Available || !WindowPlayback.GetClientRect(background.Target.Handle, out current) ||
                    current.Size != area.Size) return Attempt.NoFrame;
                if (rule.BeforeClickMs > 0 || mode == Mode.Retry)
                {
                    // PrintWindow returns the full client area. Verify only the original match.
                    var latest = Capture(area);
                    if (latest == null || !background.Available ||
                        !WindowPlayback.GetClientRect(background.Target.Handle, out current) || current.Size != area.Size)
                        return Attempt.NoFrame;
                    if (!rule.Matcher.Find(latest, area.Width, area.Height, token, requiredCenter: found.Value).HasValue)
                        return Attempt.Missing;
                }
            }
            token.ThrowIfCancellationRequested();
            if (!send(new MouseStep("leftDown", position.X, position.Y), true)) return Attempt.Skip;
            try { token.WaitHandle.WaitOne(35); }
            finally { send(new MouseStep("leftUp", position.X, position.Y), false); }
            Log("已发送点击。");
            return Attempt.Clicked;
        }

        private int[] Capture(Rectangle area, int maxWaitMs = 800)
        {
            if (FullScreen!=null) return FullScreen.Capture(area,token,maxWaitMs);
            if (background == null) return ReadFrame(area, IntPtr.Zero);
            if (Interlocked.CompareExchange(ref printing, 1, 0) != 0) return null;
            var capture = Task.Run(() => {
                try { return ReadFrame(area, background.Target.Handle); }
                finally { Volatile.Write(ref printing, 0); }
            });
            return capture.Wait(maxWaitMs, token) ? capture.Result : null;
        }

        private int[] ReadFrame(Rectangle area, IntPtr handle)
        {
            try
            {
                using (var bitmap = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb))
                {
                    using (var graphics = Graphics.FromImage(bitmap))
                    {
                        if (handle == IntPtr.Zero)
                            graphics.CopyFromScreen(area.Location, Point.Empty, area.Size);
                        else
                        {
                            var dc = graphics.GetHdc();
                            try { if (!PrintWindow(handle, dc, ClientOnly | RenderFullContent)) return null; }
                            finally { graphics.ReleaseHdc(dc); }
                        }
                    }
                    var bits = bitmap.LockBits(new Rectangle(Point.Empty, area.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                    try
                    {
                        // Background captures are serialized by printing, including after a timeout.
                        int length = area.Width * area.Height;
                        if (frameBuffer == null || frameBuffer.Length < length) frameBuffer = new int[length];
                        Marshal.Copy(bits.Scan0, frameBuffer, 0, length);
                        return frameBuffer;
                    }
                    finally { bitmap.UnlockBits(bits); }
                }
            }
            catch (ExternalException) { return null; }
            catch (ArgumentException) { return null; }
        }
    }
}
