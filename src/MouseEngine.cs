using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using Forms = System.Windows.Forms;

namespace MouseStudio
{
    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct MouseInput { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct KeyInput { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Explicit)]
        internal struct InputData {
            [FieldOffset(0)] public MouseInput Mouse;
            [FieldOffset(0)] public KeyInput Key;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct Input { public uint Type; public InputData Data; }
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern uint SendInput(uint count, ref Input input, int size);
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool RegisterHotKey(IntPtr window, int id, uint mods, uint key);
        [DllImport("user32.dll")]
        internal static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("user32.dll")]
        internal static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")]
        internal static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")]
        internal static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(Point point, uint flags);
        internal static bool OnScreen(Point point) { return MonitorFromPoint(point, 0) != IntPtr.Zero; }
        [DllImport("user32.dll")]
        internal static extern IntPtr GetAncestor(IntPtr hwnd, uint mode);
        [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr hwnd, int command);
    }

    internal sealed class DesktopMouse
    {
        private static readonly int InputSize = Marshal.SizeOf(typeof(Native.Input));
        private readonly bool remote;
        public DesktopMouse() : this(false) { }
        public DesktopMouse(bool remote)
        {
            this.remote=remote;
        }

        // Do not let the modifiers of the alternate shortcut change the next action.
        // Only inspect their current pressed state. Never synthesize a release for the user.
        internal static void WaitForModifiers(Func<int,short> state,CancellationToken token)
        {
            var watch=System.Diagnostics.Stopwatch.StartNew();
            while (state(0x11)<0 || state(0x12)<0 || state(0x10)<0 || state(0x5B)<0 || state(0x5C)<0)
            {
                token.ThrowIfCancellationRequested();
                if(watch.ElapsedMilliseconds>=2000)
                    throw new InvalidOperationException("修饰键仍按着，已停止。请松开 Ctrl、Alt、Shift 和 Win 后再试。");
                token.WaitHandle.WaitOne(20);
            }
            token.ThrowIfCancellationRequested();
        }
        internal static int Normalize(int value, int origin, int extent)
        {
            return (int)Math.Min(65535L, (((long)value - origin) * 65536 + 32768) / extent);
        }

        internal Native.Input BuildInput(MouseStep step, bool position)
        {
            var input = new Native.Input();
            if (step.IsKey)
            {
                input.Type = 1;
                bool useScan = !remote && step.Scan != 0;
                input.Data.Key.Key = useScan ? (ushort)0 : (ushort)step.Key;
                input.Data.Key.Scan = (ushort)step.Scan;
                input.Data.Key.Flags = (step.Extended ? 1U : 0U) | (step.Action == "keyUp" ? 2U : 0U) | (useScan ? 8U : 0U);
                return input;
            }
            input.Data.Mouse.Flags = step.Action == "leftDown" ? 2U : 4U;
            if (position)
            {
                var bounds = Forms.SystemInformation.VirtualScreen;
                input.Data.Mouse.X = Normalize(step.X, bounds.Left, bounds.Width);
                input.Data.Mouse.Y = Normalize(step.Y, bounds.Top, bounds.Height);
                input.Data.Mouse.Flags |= 0xC001; // MOVE | VIRTUALDESK | ABSOLUTE
            }
            return input;
        }

        public bool TrySend(MouseStep step, bool position)
        {
            if (position && step.IsKey && !TargetWindow.IsExternal(TargetWindow.GetForegroundWindow()))
                throw new InvalidOperationException("没有可接收按键的前台软件。请切换到要输入的软件后开始回放。");
            if (position && !step.IsKey)
            {
                var point = new Point(step.X, step.Y);
                if (!Native.OnScreen(point) || !TargetWindow.IsExternal(Native.WindowFromPoint(point))) return false;
            }
            var input = BuildInput(step, position);
            if (Native.SendInput(1, ref input, InputSize) != 1)
            {
                int error=Marshal.GetLastWin32Error();
                throw new InvalidOperationException("Windows 未能发送"+(step.IsKey?"按键":"点击")+"（错误码 "+error+"）。请检查目标软件与视觉脚本的权限是否一致。");
            }
            return true;
        }
    }

    internal enum StepOutcome { Success, Failure, SearchTimeout }
    internal enum FullEntryMode { Current, InGame, Launcher, Automatic }

    internal sealed class StepCursor
    {
        public int Index;
        public int LastHit=-1;
        public bool Ended;
        public string Result;
        public StepCursor(int index) { Index=index; }
    }

    internal static class Player
    {
        internal static string Label(IconRule rule)
        {
            if (rule.IsKey) return (rule.RequiresMatch ? "条件按键 " : "按键 ") +
                KeyChoice.All.Find(k=>k.Code==rule.KeyCode).Label + "  ·  按住 " + rule.HoldMs + " 毫秒";
            string kind=rule.IsDecision ? "图片判断" : "识图点击";
            return kind + "  ·  " + rule.Preview.PixelWidth + " × " + rule.Preview.PixelHeight +
                "  ·  " + rule.Similarity + "%" + (rule.Region==null ? "" : "  ·  限定区域");
        }

        public static int Run(MouseScript script, int repeats, int intervalMs, CancellationToken token,
                               Func<MouseStep, bool, bool> send, Action<int, bool> reportRound, Func<IconRule, StepOutcome> clickIcon = null,
                               StepCursor single = null, PlaybackLog log = null, FullEntryMode entry=FullEntryMode.Current)
        {
            if(entry==FullEntryMode.Automatic) throw new InvalidOperationException("请先识别启动画面。");
            if (entry!=FullEntryMode.Current && (single!=null || script.Icons.Count<2 || !script.Icons[1].IsClick))
                throw new InvalidOperationException("从第 2 步开始需要第 2 步为识图点击。");
            if(entry==FullEntryMode.Launcher && !CanTransfer(script))
                throw new InvalidOperationException("启动器接续需要第 1 步为普通识图点击，第 2 步为等待图片出现。");
            if(single!=null && (single.Index<0 || single.Index>=script.Icons.Count || single.Ended))
                throw new InvalidOperationException("请先选择要调试的步骤。");
            if (clickIcon == null && script.Icons.Exists(rule => !rule.IsKey))
                throw new InvalidOperationException("未初始化识图点击。");
            int[] linkedClick = new int[script.Icons.Count];
            int preceding = -1;
            for (int index = 0; index < script.Icons.Count; index++)
            {
                if (script.Icons[index].IsClick) preceding = index;
                linkedClick[index] = preceding;
            }
            Wait(350, token);
            for (int round = 1; round <= repeats; round++)
            {
                reportRound(round, false);
                if(log!=null) { log.Round=round; log.Step=0; if(single==null) log.Write("开始回放。"); }
                int lastHit = single==null ? -1 : single.LastHit;
                int start=single!=null ? single.Index :
                    entry==FullEntryMode.InGame || (entry==FullEntryMode.Launcher && round>1) ? 1 : 0;
                for (int index = start; index < script.Icons.Count; )
                {
                    token.ThrowIfCancellationRequested();
                    var rule = script.Icons[index];
                    var outcome = StepOutcome.Success;
                    bool skipped=false;
                    if(log!=null)
                    {
                        log.Step=index+1;
                        log.Write(Label(rule)+(rule.Region==null ? "" : " "+rule.Region) +
                            (rule.IsClick ? rule.Flow!=null && rule.Flow.SearchTimeoutMs>0 ? "，限时 "+rule.Flow.SearchTimeoutMs+" 毫秒" :
                                rule.WaitForIcon ? "，等待出现" : "，查找一次" : ""));
                    }
                    if (rule.IsKey)
                    {
                        if (rule.RequiresMatch && (lastHit < 0 || lastHit != linkedClick[index]))
                        {
                            skipped=true;
                            if(log!=null) log.Write("关联图片没有成功点击，跳过按键。");
                        }
                        else
                        {
                            var down = KeyChoice.Press(rule.KeyCode);
                            if (!send(down, true))
                            {
                                skipped=true;
                                if(log!=null) log.Write("无法发送按键，跳过。");
                            }
                            else
                            {
                                try { Wait(rule.HoldMs, token); }
                                finally { send(down.KeyRelease(), false); }
                            }
                        }
                    }
                    else
                    {
                        outcome = clickIcon(rule);
                        if(entry==FullEntryMode.Launcher && round==1 && index==0 && outcome!=StepOutcome.Success)
                            throw new InvalidOperationException("未成功点击启动器，未进入全屏接续。");
                        if (rule.IsClick) lastHit = outcome == StepOutcome.Success ? index : -1;
                    }
                    if(!skipped && (outcome==StepOutcome.Success || rule.IsDecision))
                    {
                        if(log!=null && rule.WaitMs>0) log.Write("执行后等待 "+rule.WaitMs+" 毫秒。");
                        Wait(rule.WaitMs, token);
                    }
                    int destination = skipped || rule.Flow == null ? 0 :
                        outcome == StepOutcome.SearchTimeout ? rule.Flow.OnSearchTimeout :
                        outcome == StepOutcome.Success ? rule.Flow.Yes : rule.Flow.No;
                    int next = destination > 0 ? destination - 1 : index + (destination == StepFlow.SkipNext ? 2 : 1);
                    bool end=destination==StepFlow.EndRound || destination==StepFlow.Stop || next>=script.Icons.Count;
                    if(log!=null || single!=null)
                    {
                        string result=skipped?"已跳过按键":rule.IsDecision ? (outcome==StepOutcome.Success?"找到图片":"未找到图片") :
                            outcome==StepOutcome.SearchTimeout ? "找图超时" : outcome==StepOutcome.Failure ? "点击未成功" :
                            rule.IsKey ? "已发送按键" : rule.Flow!=null && rule.Flow.Verifies ? "点击验证成功" : "已发送点击";
                        if(single!=null) single.Result=result;
                        if(log!=null) log.Write(result+"  →  "+(destination==StepFlow.Stop?"结束脚本":end?"本轮结束":
                            (next==index+1 ? "第 " : "跳到第 ")+(next+1)+" 步"));
                    }
                    if (single!=null)
                    {
                        single.Ended=end;
                        single.Index=end?0:next;
                        single.LastHit=end || next<=index ? -1 : lastHit;
                        return destination==StepFlow.Stop ? index+1 : 0;
                    }
                    if (destination == StepFlow.Stop) return index + 1;
                    if (destination == StepFlow.EndRound) break;
                    // A backward branch can poll the same image indefinitely. Keep it interruptible.
                    if (next <= index)
                    {
                        lastHit = -1;
                        Wait(250, token);
                    }
                    index = next;
                }
                if (round < repeats && intervalMs > 0)
                {
                    reportRound(round, true);
                    if(log!=null) { log.Step=0; log.Write("轮间等待 "+intervalMs+" 毫秒。"); }
                    Wait(intervalMs, token);
                }
            }
            return 0;
        }

        internal static bool CanTransfer(MouseScript script)
        {
            return script!=null && script.Icons.Count>=2 && script.Icons[0].IsClick && script.Icons[0].Flow==null &&
                script.Icons[1].IsClick && script.Icons[1].WaitForIcon;
        }
        internal static bool CanDetectEntry(MouseScript script)
        {
            return CanTransfer(script) && script.Icons[0].WaitForIcon && script.Icons[1].Flow==null;
        }
        private static void Wait(int milliseconds, CancellationToken token)
        {
            if (milliseconds > 0) token.WaitHandle.WaitOne(milliseconds);
            token.ThrowIfCancellationRequested();
        }
    }
}
