using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

namespace MouseStudio
{
    internal sealed class FullScreenChanged : InvalidOperationException
    {
        public FullScreenChanged(string reason) : base(reason) { }
    }

    // Normally keep the original window. Explicit launcher mode permits exactly one
    // transition, gated by a new foreground full-screen window and the second image.
    internal sealed class FullScreenSession : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size,Left,Top,Right,Bottom,WorkLeft,WorkTop,WorkRight,WorkBottom,Flags;
        }
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
        [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        public Rectangle Bounds {get; private set;}
        private TargetWindow target;
        private IntPtr monitor;
        private IntPtr launcher;
        public bool LauncherArmed;
        private volatile bool seeking;
        public bool Seeking { get { return seeking; } }
        private volatile bool transferring;
        public bool Transferring {get {return transferring;} }
        public string AppName { get { return target==null ? "等待目标画面" : target.App; } }
        public string LossReason
        {
            get
            {
                if(target==null || !target.Available) return "目标窗口已关闭或最小化，已停止回放。";
                if(TargetWindow.GetForegroundWindow()!=target.Handle) return "已切出全屏目标，回放已停止。";
                return "全屏显示器或分辨率发生变化，已停止回放。";
            }
        }
        private DxgiScreen dx;
        private bool fallback;
        private bool reportedMask;
        public bool Masked {get {return dx!=null && dx.Masked;} }
        private int[] pixels;
        public Action<string> Trace;
        public string Source { get { return fallback ? "桌面截图" : "DXGI"; } }

        private static Rectangle ReadBounds(IntPtr monitor)
        {
            var info=new MonitorInfo { Size=Marshal.SizeOf(typeof(MonitorInfo)) };
            if(monitor==IntPtr.Zero || !GetMonitorInfo(monitor,ref info)) return Rectangle.Empty;
            return Rectangle.FromLTRB(info.Left,info.Top,info.Right,info.Bottom);
        }
        public FullScreenSession() : this(false) {}
        internal FullScreenSession(bool defer)
        {
            seeking=true;
            if(defer) return;
            if(!TryObserve()) throw new FullScreenChanged("当前没有可用的前台窗口。");
            seeking=false;
        }
        public static FullScreenSession IfFullScreen()
        {
            var f=new FullScreenSession(true);
            if(!f.TryObserve() || !Covers(f.target,f.Bounds)) {f.Dispose();return null;}
            f.seeking=false;
            return f;
        }
        public bool TryObserve()
        {
            if(!seeking) return Active;
            if(Active) return true;
            CloseDx();
            pixels=null;
            fallback=false;
            target=null;
            var handle=TargetWindow.GetForegroundWindow();
            if(handle==IntPtr.Zero || handle==GetShellWindow()) return false;
            var next=TargetWindow.Read(handle,true);
            if(next==null || !next.Available) return false;
            monitor=MonitorFromWindow(handle,0);
            Bounds=ReadBounds(monitor);
            if(Bounds.Width<=0 || Bounds.Height<=0 || (long)Bounds.Width*Bounds.Height>32L*1024*1024)
                return false;
            target=next;
            if(!Active) return false;
            Log("检查前台画面，"+Bounds.Width+" × "+Bounds.Height+"。");
            return true;
        }
        public void ConfirmEntry(FullEntryMode mode)
        {
            if(!seeking || (mode!=FullEntryMode.Launcher && mode!=FullEntryMode.InGame))
                throw new InvalidOperationException("起点尚未确认。");
            EnsureActive();
            LauncherArmed=mode==FullEntryMode.Launcher;
            seeking=false;
        }
        public bool Active
        {
            get
            {
                return target!=null && TargetWindow.GetForegroundWindow()==target.Handle && target.Available &&
                       MonitorFromWindow(target.Handle,0)==monitor && ReadBounds(monitor)==Bounds;
            }
        }
        public void EnsureActive()
        {
            if(!Active) throw new FullScreenChanged(LossReason);
        }
        private static bool Covers(TargetWindow window,Rectangle screen)
        {
            Rectangle client;
            if(!WindowPlayback.GetClientRect(window.Handle,out client)) return false;
            Point origin;
            try { origin=window.ClientOrigin(); } catch (InvalidOperationException) { return false; }
            client.Location=origin;
            client.Inflate(2,2);
            return client.Contains(screen);
        }

        // Only the playback worker binds or disposes the duplication device.
        internal bool ReadyForImage()
        {
            if(!transferring) return true;
            var handle=TargetWindow.GetForegroundWindow();
            if(handle==launcher || handle==IntPtr.Zero || handle==GetShellWindow()) return false;
            if(handle==target.Handle && Active) return Covers(target,Bounds);
            var next=TargetWindow.Read(handle,true);
            if(next==null || !next.Available) return false;
            var nextMonitor=MonitorFromWindow(handle,0);
            var rect=ReadBounds(nextMonitor);
            if(rect.Width<=0 || rect.Height<=0 || (long)rect.Width*rect.Height>32L*1024*1024 ||
               !Covers(next,rect) || TargetWindow.GetForegroundWindow()!=handle) return false;
            CloseDx();
            pixels=null;
            fallback=false;
            monitor=nextMonitor;
            Bounds=rect;
            target=next;
            Log("检测到全屏窗口 "+AppName+"（"+rect.Width+" × "+rect.Height+"），仅查找第 2 步图片。");
            return true;
        }
        public bool Accepts(Point p)
        {
            return Bounds.Contains(p) && target.Contains(Native.WindowFromPoint(p));
        }
        public bool Send(DesktopMouse mouse,MouseStep step,bool down,CancellationToken token)
        {
            if(down)
            {
                token.ThrowIfCancellationRequested();
                if(seeking) throw new InvalidOperationException("等待画面时禁止发送输入。");
                EnsureActive();
                if(!step.IsKey && !Accepts(new Point(step.X,step.Y))) return false;
                if(transferring)
                {
                    if(step.IsKey || target.Handle==launcher || !Covers(target,Bounds))
                        throw new InvalidOperationException("接续期间未确认全屏图片，已停止发送输入。");
                    transferring=false;
                    EnsureActive();
                    Log("第 2 步图片已复查，固定全屏窗口 "+AppName+"。");
                }
                else if(LauncherArmed)
                {
                    if(step.IsKey) throw new InvalidOperationException("启动器接续的第 1 步必须为识图点击。");
                    LauncherArmed=false;
                    launcher=target.Handle;
                    transferring=true;
                    Log("准备点击启动器，接下来等待全屏窗口，期间不发送按键。");
                }
            }
            // Always pair an already dispatched key/button with its release, even on cancel.
            return mouse.TrySend(step,down);
        }
        private void Log(string text) { if(Trace!=null) Trace(text); }
        private void CloseDx() { if(dx!=null) { dx.Dispose(); dx=null; } }
        public void Dispose() { CloseDx(); pixels=null; }

        public int[] Capture(Rectangle area,CancellationToken token,int waitMs)
        {
            token.ThrowIfCancellationRequested();
            EnsureActive();
            if(area.Width<=0 || area.Height<=0 || !Bounds.Contains(area)) return null;
            int length=area.Width*area.Height;
            if(pixels==null || pixels.Length<length) pixels=new int[length];
            if(!fallback)
            {
                try
                {
                    if(dx==null)
                    {
                        dx=new DxgiScreen(Bounds);
                        Log("已使用 DXGI 全屏取图。");
                    }
                    if(!dx.Read(area,pixels,token,waitMs)) return null;
                    if(dx.Masked && !reportedMask)
                        Log("系统已将部分画面遮黑，仅检查可见区域。");
                    reportedMask=dx.Masked;
                    EnsureActive();
                    return pixels;
                }
                catch(COMException ex)
                {
                    bool masked=Masked;
                    CloseDx();
                    if(ex.ErrorCode==unchecked((int)0x80070005) || ex.ErrorCode==unchecked((int)0x887A002B))
                        throw new InvalidOperationException("当前桌面不允许取图，已停止回放。");
                    if(masked || ex.ErrorCode==unchecked((int)0x887A0026))
                    {
                        Log("全屏显示模式已切换，下一次取图将重建 DXGI 会话。");
                        return null;
                    }
                    Log("DXGI 不可用（0x"+ex.ErrorCode.ToString("X8")+"），本次改用桌面截图。");
                    fallback=true;
                }
                catch(NotSupportedException ex)
                {
                    bool masked=Masked;
                    CloseDx();
                    if(masked) return null;
                    Log(ex.Message+" 本次改用桌面截图。");
                    fallback=true;
                }
            }
            EnsureActive();
            try
            {
                using(var image=new Bitmap(area.Width,area.Height,PixelFormat.Format32bppRgb))
                {
                    using(var g=Graphics.FromImage(image)) g.CopyFromScreen(area.Location,Point.Empty,area.Size);
                    var bits=image.LockBits(new Rectangle(Point.Empty,area.Size),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
                    try { Marshal.Copy(bits.Scan0,pixels,0,length); }
                    finally { image.UnlockBits(bits); }
                }
            }
            catch(System.ComponentModel.Win32Exception) { return null; }
            catch(ExternalException) { return null; }
            EnsureActive();
            return pixels;
        }
        public Bitmap Snapshot()
        {
            var data=Capture(Bounds,CancellationToken.None,800);
            if(data==null || Array.TrueForAll(data,p=>(p&0xFFFFFF)==0))
                throw new InvalidOperationException("全屏画面不可用或全黑，请试用无边框窗口。");
            var image=new Bitmap(Bounds.Width,Bounds.Height,PixelFormat.Format32bppRgb);
            try
            {
                var bits=image.LockBits(new Rectangle(Point.Empty,Bounds.Size),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
                try { Marshal.Copy(data,0,bits.Scan0,Bounds.Width*Bounds.Height); }
                finally { image.UnlockBits(bits); }
                return image;
            }
            catch { image.Dispose(); throw; }
        }
    }
}
