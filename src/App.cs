using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MouseStudio
{
    internal static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            // A client can start the service while the editor is open, without a second UI or hotkeys.
            if (args.Length > 0 && String.Equals(args[0], "--mcp", StringComparison.OrdinalIgnoreCase))
            {
                Protocol.Run();
                return;
            }
            var app = new Application();
            var window = LoadWindow();
            new Studio(window);
            app.Run(window);
        }

        public const string Product = "VisionScript · 视觉脚本";
        private static ResourceDictionary theme;
        private static System.Windows.Media.Imaging.BitmapFrame logo;
        internal static Window LoadWindow(string resource = "MainWindow.xaml")
        {
            var assembly = Assembly.GetExecutingAssembly();
            if (theme == null)
                using (var input = assembly.GetManifestResourceStream("Theme.xaml"))
                    theme = (ResourceDictionary)XamlReader.Load(input);
            if (logo == null)
                using (var input = assembly.GetManifestResourceStream("VisionScript.ico"))
                {
                    var decoder = new System.Windows.Media.Imaging.IconBitmapDecoder(input,
                        System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                        System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                    logo = decoder.Frames[decoder.Frames.Count - 1];
                    logo.Freeze();
                }
            Window window;
            using (var stream = assembly.GetManifestResourceStream(resource))
                window = (Window)XamlReader.Load(stream);
            window.Resources.MergedDictionaries.Add(theme);
            window.Icon = logo;
            var mark = window.FindName("BrandMark") as Image;
            if (mark != null) mark.Source = logo;
            return window;
        }
    }

    internal sealed class Studio
    {
        private readonly Window window;
        private readonly Button playButton, saveButton, openButton, minus, plus;
        private readonly Button iconButton, mcpButton;
        private readonly RunJournal journal=new RunJournal();
        private LogViewer logViewer;
        private readonly ComboBox stepSelect;
        private readonly Button debugButton;
        private bool updatingStep;
        private StepCursor cursor;
        private WindowPlayback debugWindow;
        private string regularKeys;
        private readonly TextBox repeats, loopInterval;
        private readonly RadioButton globalPlay, backgroundPlay;
        private readonly ComboBox fullEntry;
        private bool EntryAvailable { get { return backgroundPlay.IsChecked!=true && cursor==null && script!=null && script.Icons.Count>1 && script.Icons[1].IsClick; } }
        private FullEntryMode Entry { get { return EntryAvailable && fullEntry.SelectedIndex>0 ?
            (FullEntryMode)fullEntry.SelectedIndex : FullEntryMode.Current; } }
        private FullScreenSession fullSession;
        private readonly TextBlock scopeHint;
        private readonly TextBlock name, status, notice, keys;
        private readonly DispatcherTimer timer;
        private readonly HashSet<int> hotkeys = new HashSet<int>();
        private IntPtr handle;
        private HwndSource source;
        private MouseScript script;
        private string path;
        private bool dirty, dialog, restoreAfterRun, closeAfterRun;
        private WindowPlayback background;
        private CancellationTokenSource playback;
        private int total, intervalMs;
        private Stopwatch countdown;
        private string playbackStatus;
        private sealed class IconProgress
        {
            public IconRule Rule;
            public IconPlayback.Phase Phase;
        }
        private volatile IconProgress waitingIcon;
        private IconProgress displayedWait;
        private string stopReason;
        private const int PlayKey = 9, StopKey = 12, RemotePlay = 109, RemoteStop = 110;
        private bool Idle { get { return playback == null; } }

        public Studio(Window window)
        {
            this.window = window;
            playButton = Find<Button>("PlayButton");
            saveButton = Find<Button>("SaveButton"); openButton = Find<Button>("OpenButton");
            iconButton = Find<Button>("IconButton");
            mcpButton = Find<Button>("McpButton");
            stepSelect=Find<ComboBox>("StepSelect");
            debugButton=Find<Button>("DebugMode");
            debugButton.Click+=delegate { SetDebug(cursor==null); };
            Find<Button>("ResetDebug").Click+=delegate { SetDebug(true); };
            stepSelect.SelectionChanged+=delegate {
                if(updatingStep || cursor==null || !Idle || stepSelect.SelectedIndex<0) return;
                cursor=new StepCursor(stepSelect.SelectedIndex);
                notice.Text="已选择第 "+(cursor.Index+1)+" 步。手动换步会清除上次点击结果。";
                Refresh();
            };
            Find<Button>("ShowLog").Click+=delegate {
                if(logViewer==null)
                {
                    logViewer=new LogViewer(window,journal);
                    logViewer.Window.Closed+=delegate { logViewer=null; };
                    logViewer.Window.Show();
                }
                else { logViewer.Window.WindowState=WindowState.Normal; logViewer.Window.Activate(); }
            };
            minus = Find<Button>("Minus"); plus = Find<Button>("Plus");
            repeats = Find<TextBox>("Repeats");
            loopInterval = Find<TextBox>("LoopInterval");
            globalPlay = Find<RadioButton>("GlobalPlay");
            backgroundPlay = Find<RadioButton>("BackgroundPlay");
            fullEntry=Find<ComboBox>("FullEntry");
            fullEntry.SelectionChanged+=delegate { if (Idle) Refresh(); };
            scopeHint = Find<TextBlock>("ScopeHint");
            globalPlay.Checked += ModeChanged;
            backgroundPlay.Checked += ModeChanged;
            name = Find<TextBlock>("ScriptName");
            status = Find<TextBlock>("StatusText");
            notice = Find<TextBlock>("Notice"); keys = Find<TextBlock>("Keys");
            Find<ScrollViewer>("Body").MaxHeight = Math.Max(220, SystemParameters.WorkArea.Height - 80);
            playButton.Click += delegate { Play(); };
            saveButton.Click += delegate { Save(); };
            openButton.Click += delegate { Open(); };
            iconButton.Click += delegate { EditIcon(); };
            mcpButton.Click += delegate { ShowMcp(); };
            minus.Click += delegate { StepRepeat(-1); };
            plus.Click += delegate { StepRepeat(1); };
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(125) };
            timer.Tick += delegate {
                if (playback == null) return;
                if (countdown != null)
                {
                    int left = 3 - (int)(countdown.ElapsedMilliseconds / 1000);
                    if (playback.IsCancellationRequested || left <= 0)
                    {
                        countdown = null;
                        if (playback.IsCancellationRequested) PlaybackEnded(null, null);
                        else StartPlayback();
                    }
                    else status.Text = left + " 秒后开始";
                    return;
                }
                if (playback.IsCancellationRequested) return;
                if (fullSession!=null && !fullSession.Seeking && !fullSession.Transferring && !fullSession.Active) Stop(fullSession.LossReason);
                else if (background != null && !background.Available) Stop(WindowPlayback.Unavailable);
                else
                {
                    status.Text = Volatile.Read(ref playbackStatus);
                    var waiting = waitingIcon;
                    if (displayedWait != waiting) RefreshPreview(waiting);
                }
            };
            window.SourceInitialized += delegate { RegisterKeys(); };
            window.Closing += Closing;
            window.Closed += delegate {
                timer.Stop();
                foreach (int id in hotkeys) Native.UnregisterHotKey(handle, id);
                if (source != null) source.RemoveHook(WindowMessage);
            };
            notice.Text = "点击「编排步骤」添加识图点击、图片判断或手动按键。";
            Refresh();
        }

        private T Find<T>(string id) where T : class { return (T)window.FindName(id); }

        private void SetDebug(bool enabled)
        {
            if (!Idle) return;
            updatingStep=true;
            cursor=null;
            debugWindow=null;
            stepSelect.Items.Clear();
            if(enabled && script!=null)
            {
                for(int i=0;i<script.Icons.Count;i++)
                    stepSelect.Items.Add("第 "+(i+1)+" 步  ·  "+Player.Label(script.Icons[i]));
                stepSelect.SelectedIndex=0;
                cursor=new StepCursor(0);
                notice.Text="已进入单步调试。请选择起始步骤，再点击执行或按可用快捷键。";
            }
            else notice.Text="已退出调试，恢复正常回放。";
            updatingStep=false;
            Refresh();
        }

        private void ModeChanged(object sender, RoutedEventArgs args)
        {
            if(cursor!=null) { SetDebug(true); return; }
            notice.Text = script == null ? "点击「编排步骤」添加识图点击和手动按键。" : "脚本已就绪。";
            Refresh();
        }

        private void RegisterKeys()
        {
            handle = new WindowInteropHelper(window).Handle;
            source = HwndSource.FromHwnd(handle);
            source.AddHook(WindowMessage);
            if (Native.RegisterHotKey(handle, PlayKey, 0x4000, 0x78))
                hotkeys.Add(PlayKey);
            else journal.Write("F9 注册失败，请检查是否打开了另一个视觉脚本窗口。可用回放按钮或远程兼容快捷键。");
            if (Native.RegisterHotKey(handle, StopKey, 0x4000, 0x7B))
                hotkeys.Add(StopKey);
            UpdateKeys();
            Refresh();
        }

        private void UpdateKeys()
        {
            var hints = new List<string>();
            hints.Add(hotkeys.Contains(PlayKey) ? "F9  开始 / 停止回放" : "F9 不可用，请使用回放按钮");
            if (hotkeys.Contains(StopKey)) hints.Add("F12  随时停止");
            foreach (int id in new[] { RemotePlay, RemoteStop })
            {
                if (handle!=IntPtr.Zero && !hotkeys.Contains(id))
                {
                    uint key = id == RemotePlay ? 0x39U : 0x30U;
                    if (Native.RegisterHotKey(handle,id,0x4003,key)) hotkeys.Add(id);
                    else journal.Write((id==RemotePlay ? "Ctrl+Alt+9" : "Ctrl+Alt+0")+
                        " 注册失败，Windows 错误码 "+System.Runtime.InteropServices.Marshal.GetLastWin32Error()+"。");
                }
            }
            hints.Add(hotkeys.Contains(RemotePlay) ? "Ctrl+Alt+9 启停" : "Ctrl+Alt+9 不可用");
            hints.Add(hotkeys.Contains(RemoteStop) ? "Ctrl+Alt+0 停止" : "Ctrl+Alt+0 不可用");
            regularKeys=string.Join("  ·  ",hints);
        }

        private IntPtr WindowMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0312 && !dialog)
            {
                int id = wParam.ToInt32();
                if (!hotkeys.Contains(id)) return IntPtr.Zero;
                if (id == StopKey || id == RemoteStop) Stop(id==RemoteStop ? "已用 Ctrl+Alt+0 停止回放。" : "已用 F12 停止回放。");
                else if ((id == PlayKey || id == RemotePlay) && (!Idle || logViewer==null || !logViewer.Window.IsActive))
                {
                    if (Idle && script==null) notice.Text="已收到快捷键，请先打开或编排脚本。";
                    else Play(true,id==RemotePlay);
                }
                else return IntPtr.Zero;
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void StepRepeat(int delta)
        {
            int n;
            if (!int.TryParse(repeats.Text, out n)) n = 1;
            repeats.Text = Math.Max(1L, Math.Min(999L, (long)n + delta)).ToString();
        }

        private void RefreshPreview(IconProgress progress)
        {
            displayedWait = progress;
            var waiting = progress == null ? null : progress.Rule;
            Find<Border>("IconRow").Visibility = script == null ? Visibility.Collapsed : Visibility.Visible;
            var icon = waiting ?? (script == null ? null : Entry==FullEntryMode.InGame ? script.Icons[1] : script.Icons.Find(rule => !rule.IsKey));
            if (progress != null && progress.Phase == IconPlayback.Phase.Checking && waiting.Flow.Expected != null)
                icon = waiting.Flow.Expected;
            var preview = Find<Image>("IconPreview");
            preview.Source = icon == null ? null : icon.Thumbnail;
            preview.Visibility = icon == null ? Visibility.Collapsed : Visibility.Visible;
            if (script == null) return;
            var summary = Find<TextBlock>("IconSummary");
            if (waiting != null)
            {
                if (progress.Phase == IconPlayback.Phase.Deciding) { summary.Text = "正在判断图片是否出现"; return; }
                if ((progress.Phase == IconPlayback.Phase.Searching || progress.Phase == IconPlayback.Phase.NoFrame) &&
                    waiting.Flow != null && waiting.Flow.SearchTimeoutMs > 0)
                {
                    summary.Text = string.Format("限时找图 {0} 毫秒    ·    超时后{1}", waiting.Flow.SearchTimeoutMs,
                        waiting.Flow.OnSearchTimeout > 0 ? "跳到" + waiting.Flow.TimeoutAction : waiting.Flow.TimeoutAction);
                    return;
                }
                if (progress.Phase == IconPlayback.Phase.Checking || progress.Phase == IconPlayback.Phase.Retrying)
                {
                    var flow = waiting.Flow;
                    summary.Text = progress.Phase == IconPlayback.Phase.Retrying ? "验证超时，正在重新找图并点击" :
                        (flow.Expected == null ? "等待原图消失" : "等待成功图片出现") + "    ·    超时 " + flow.TimeoutMs + " 毫秒";
                    return;
                }
                summary.Text = progress.Phase == IconPlayback.Phase.BeforeClick
                    ? string.Format("已找到图片    ·    点击前等待 {0} 毫秒", waiting.BeforeClickMs)
                    : string.Format("正在查找这张图    ·    {0} × {1} 像素    ·    相似度 {2}%",
                        waiting.Preview.PixelWidth, waiting.Preview.PixelHeight, waiting.Similarity);
                return;
            }
            int keyCount = script.Icons.FindAll(rule => rule.IsKey).Count;
            int decisions = script.Icons.FindAll(rule => rule.IsDecision).Count;
            summary.Text = string.Format("共 {0} 步  ·  识图点击 {1} 步  ·  手动按键 {2} 步",
                script.Icons.Count, script.Icons.Count - keyCount - decisions, keyCount);
            if (decisions > 0) summary.Text += "  ·  图片判断 " + decisions + " 步";
        }

        private void Refresh()
        {
            status.Text = Idle ? cursor==null ? "就绪" : "单步待命" : Volatile.Read(ref playbackStatus);
            debugButton.IsEnabled=Idle && script!=null;
            debugButton.Content=cursor==null?"单步调试":"退出调试";
            Find<Border>("LoopPanel").Visibility=cursor==null?Visibility.Visible:Visibility.Collapsed;
            Find<Border>("DebugPanel").Visibility=cursor==null?Visibility.Collapsed:Visibility.Visible;
            stepSelect.IsEnabled=Find<Button>("ResetDebug").IsEnabled=Idle;
            if(regularKeys!=null) keys.Text=cursor==null ? regularKeys : regularKeys.Replace("开始 / 停止回放","执行一步 / 停止");
            name.Text = path != null ? Path.GetFileName(path) : script == null ? "尚未添加步骤" : "未命名脚本";
            if (dirty) name.Text += "  ·  未保存";
            name.ToolTip = path ?? name.Text;
            openButton.IsEnabled = iconButton.IsEnabled = Idle;
            mcpButton.Visibility = Idle ? Visibility.Visible : Visibility.Collapsed;
            saveButton.IsEnabled = Idle && script != null;
            iconButton.Content = script == null ? "编排步骤" : "编辑步骤";
            RefreshPreview(waitingIcon);
            playButton.IsEnabled = script != null;
            minus.IsEnabled = plus.IsEnabled = repeats.IsEnabled = loopInterval.IsEnabled = Idle;
            globalPlay.IsEnabled = backgroundPlay.IsEnabled = Idle;
            bool singleWindow = backgroundPlay.IsChecked == true;
            Find<DockPanel>("EntryPanel").Visibility=EntryAvailable ? Visibility.Visible : Visibility.Collapsed;
            fullEntry.IsEnabled=Idle;
            ((ComboBoxItem)fullEntry.Items[2]).IsEnabled=Player.CanTransfer(script);
            ((ComboBoxItem)fullEntry.Items[3]).IsEnabled=Player.CanDetectEntry(script);
            scopeHint.Text = singleWindow
                ? (hotkeys.Contains(PlayKey) ? "在要操作的软件里按 F9，或点击下方按钮后 3 秒内切到该软件。" :
                    "点击下方按钮后，在 3 秒内切换到要操作的软件。")
                : "自动适配全屏和远程画面。按键发送给前台软件。";
            if (Entry==FullEntryMode.InGame) scopeHint.Text="每轮从第 2 步开始。请让游戏画面在前台显示。";
            if (Entry==FullEntryMode.Launcher) scopeHint.Text="先点启动器，再等全屏第 2 步图片出现，匹配后锁定游戏窗口。";
            if (Entry==FullEntryMode.Automatic) scopeHint.Text="点开始后自动收起窗口。显示游戏画面从第 2 步开始，显示启动器从第 1 步开始。";
            Find<TextBlock>("Subtitle").Visibility = Idle ? Visibility.Visible : Visibility.Collapsed;
            playButton.Tag = Idle ? "Start" : "Stop";
            string playLabel = singleWindow ? "开始后台回放" : "开始回放";
            if (cursor!=null)
            {
                playLabel="执行第 "+(stepSelect.SelectedIndex+1)+" 步";
                if(Idle) playButton.Tag="Debug";
                if(singleWindow && debugWindow!=null)
                    scopeHint.Text="调试已固定 "+debugWindow.Target.App+"。点「重置」可重新选择窗口。";
                if(Idle && stepSelect.SelectedIndex>=0)
                {
                    var rule=script.Icons[stepSelect.SelectedIndex];
                    var img=Find<Image>("IconPreview");
                    img.Source=rule.Thumbnail;
                    img.Visibility=rule.IsKey?Visibility.Collapsed:Visibility.Visible;
                    Find<TextBlock>("IconSummary").Text="待执行  ·  "+stepSelect.SelectedItem;
                    Find<TextBlock>("DebugHint").Text=rule.IsDecision ?
                        "本步只判断一次，不点击。根据找到或未找到的结果选中下一步。" :
                        rule.RequiresMatch && cursor.LastHit<0 ?
                        "这是条件按键。没有对应的成功点击时，本步会跳过。" :
                        "会实际点击或按键，包含本步等待和重试。执行后暂停，不自动循环。";
                }
            }
            playButton.Content = (Idle ? playLabel : "停止回放") + (hotkeys.Contains(PlayKey) ? "   F9" :
                hotkeys.Contains(RemotePlay) ? "   Ctrl+Alt+9" : "");
            if (Idle) timer.Stop(); else timer.Start();
        }

        private void MinimizeForRun()
        {
            restoreAfterRun = handle!=IntPtr.Zero && window.WindowState != WindowState.Minimized;
            if (restoreAfterRun) Native.ShowWindow(handle, window.IsActive ? 6 : 7);
        }

        private void Restore()
        {
            if (restoreAfterRun) { window.WindowState = WindowState.Normal; window.Activate(); }
            restoreAfterRun = false;
        }

        private void Stop(string reason)
        {
            if (playback == null) return;
            stopReason = reason ?? "回放已停止。";
            playback.Cancel();
        }

        private void ShowInputError(TextBox field, string message)
        {
            notice.Text = message;
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
            field.Focus();
            field.SelectAll();
        }

        private bool ReadLoopSettings()
        {
            if (!int.TryParse(repeats.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out total) || total < 1 || total > 999)
            {
                ShowInputError(repeats, "循环次数须为 1 至 999 之间的整数。");
                return false;
            }
            decimal seconds;
            string text = loopInterval.Text.Trim();
            const NumberStyles style = NumberStyles.AllowDecimalPoint;
            if ((!decimal.TryParse(text, style, CultureInfo.CurrentCulture, out seconds) &&
                 !decimal.TryParse(text, style, CultureInfo.InvariantCulture, out seconds)) ||
                seconds < 0 || seconds > 86400 || seconds != decimal.Round(seconds, 3))
            {
                ShowInputError(loopInterval, "循环间隔须为 0 至 86400 秒，最小单位为 0.001 秒。");
                return false;
            }
            intervalMs = (int)(seconds * 1000);
            return true;
        }

        private void Play(bool fromHotkey = false, bool alternate = false)
        {
            if (playback != null) { Stop(alternate?"已用 Ctrl+Alt+9 停止回放。":fromHotkey?"已用 F9 停止回放。":null); return; }
            if (script == null) return;
            if(cursor!=null) { total=1; intervalMs=0; }
            else if (!ReadLoopSettings()) return;
            bool useBackground = backgroundPlay.IsChecked == true;
            journal.Write((cursor==null?"开始回放  ·  "+total+" 轮":"单步调试  ·  第 "+(cursor.Index+1)+" 步")+
                (useBackground?"  ·  单窗口后台":"  ·  全局")+
                (alternate?"  ·  Ctrl+Alt+9":fromHotkey?"  ·  F9":"  ·  按钮")+"  ·  "+(path==null?"未命名脚本":Path.GetFileName(path)));
            playback = new CancellationTokenSource();
            stopReason = null;
            if (!useBackground) MinimizeForRun();
            bool needsSwitch = useBackground
                ? debugWindow==null && (!fromHotkey || !TargetWindow.IsExternal(TargetWindow.GetForegroundWindow()))
                : script.Icons[cursor==null ? 0 : cursor.Index].IsKey && Entry==FullEntryMode.Current &&
                    (!fromHotkey || !TargetWindow.IsExternal(TargetWindow.GetForegroundWindow()));
            if (!needsSwitch) { StartPlayback(); return; }

            notice.Text = useBackground ? "请切换到要在后台操作的软件，倒计时结束后会固定该窗口。" :
                "请在 3 秒内切换到目标软件，并保持要识别的图片可见。";
            countdown = Stopwatch.StartNew();
            playbackStatus = "3 秒后开始";
            Refresh();
        }

        private void StartPlayback()
        {
            bool useBackground = backgroundPlay.IsChecked == true;
            try
            {
                var current = script;
                int times = total;
                var token = playback.Token;
                var entry=Entry;
                bool findEntry=entry!=FullEntryMode.Current && Player.CanDetectEntry(current);
                var full=useBackground ? null : findEntry ? new FullScreenSession(true) :
                    entry==FullEntryMode.Launcher ? new FullScreenSession() : FullScreenSession.IfFullScreen();
                fullSession=full;
                Func<MouseStep, bool, bool> send;
                if (useBackground)
                {
                    var destination = debugWindow==null ? TargetWindow.Read(TargetWindow.GetForegroundWindow()) : debugWindow.Target;
                    if (destination == null)
                        throw new InvalidOperationException("没有切换到可操作的软件，后台回放未启动。");
                    if(!destination.Available) throw new InvalidOperationException(WindowPlayback.Unavailable);
                    background = debugWindow ?? new WindowPlayback(destination);
                    if(cursor!=null) debugWindow=background;
                    send = background.TrySend;
                    notice.Text = "正在后台操作 " + destination.App + "，可以切换到其他软件。请勿最小化该窗口。";
                }
                else if (full!=null)
                {
                    // Activating or restoring our WPF window can minimize an exclusive full-screen app.
                    var mouse=new DesktopMouse(true);
                    send=(step,down)=>full.Send(mouse,step,down,token);
                    if(!findEntry)
                    {
                        full.LauncherArmed=entry==FullEntryMode.Launcher;
                        journal.Write("目标 "+full.AppName+"，"+full.Bounds.Width+" × "+full.Bounds.Height+"。");
                    }
                    notice.Text=findEntry ? "正在等待起始画面，可随时停止。" : "已识别前台窗口，切出目标将停止回放。";
                }
                else
                {
                    send = new DesktopMouse(true).TrySend;
                    notice.Text = "全局回放中。请保持图标可见，按键会发给当前前台窗口。";
                }
                var icon = current.Icons.Exists(step => !step.IsKey) ? new IconPlayback(background, send, token) : null;
                if (icon!=null) { icon.Remote=true; icon.FullScreen=full; }
                journal.Write("已启用多比例识图，"+(useBackground ? "按键发往后台窗口。" :
                    "按键使用虚拟键，发送到前台软件。"));
                var single=cursor;
                var trace=new PlaybackLog(journal,single!=null);
                if(full!=null) full.Trace=trace.Write;
                if(icon!=null) icon.Trace=trace.Write;
                playbackStatus = findEntry ? "等待起始画面" : "准备回放";
                Refresh();
                var worker = new Thread(delegate() {
                    int endedAt = 0;
                    Exception error = null;
                    try
                    {
                        DesktopMouse.WaitForModifiers(Native.GetAsyncKeyState,token);
                        if(findEntry) entry=icon.WaitForEntry(current,entry);
                        Func<IconRule, StepOutcome> click = null;
                        if (icon != null) click = rule => {
                            string roundStatus = Volatile.Read(ref playbackStatus);
                            int step = trace.Step;
                            var outcome = icon.RunOnce(rule, phase => {
                                string state = phase == IconPlayback.Phase.Deciding ? "判断图片" :
                                    full!=null && full.Transferring && phase==IconPlayback.Phase.NoFrame ? "等待全屏窗口" :
                                    phase == IconPlayback.Phase.Checking ? "验证点击" :
                                    phase == IconPlayback.Phase.Retrying ? "重新点击" :
                                    phase == IconPlayback.Phase.BeforeClick ? "等待点击" :
                                    phase == IconPlayback.Phase.NoFrame ? (useBackground ? "等待窗口画面" : "等待屏幕画面") : "等待图标出现";
                                waitingIcon = new IconProgress { Rule = rule, Phase = phase };
                                Volatile.Write(ref playbackStatus, string.Format("{0}  ·  第 {1} 步{2}", roundStatus, step, state));
                            }, step);
                            waitingIcon = null;
                            Volatile.Write(ref playbackStatus, roundStatus);
                            return outcome;
                        };
                        endedAt = Player.Run(current, times, intervalMs, token, send, (round, waiting) => {
                            string label = waiting ? "轮间等待" : useBackground ? "后台回放" : full!=null ? "全屏回放" : "全局回放";
                            Volatile.Write(ref playbackStatus, single==null ? string.Format("{0}  {1} / {2}", label, round, times) :
                                "单步调试");
                        }, click, single, trace, entry);
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { error = ex; trace.Write("执行出错，"+ex.Message); }
                    finally { if(full!=null) full.Dispose(); }
                    window.Dispatcher.BeginInvoke(new Action(() => PlaybackEnded(error, icon, endedAt)));
                });
                worker.IsBackground = true;
                worker.Start();
            }
            catch (Exception ex)
            {
                if (playback != null) { playback.Dispose(); playback = null; }
                if(fullSession!=null) { fullSession.Dispose(); fullSession=null; }
                background = null;
                debugWindow = null;
                Restore(); Refresh();
                notice.Text = ex.Message;
                journal.Write("启动失败，"+ex.Message);
                if (closeAfterRun) { closeAfterRun = false; window.Close(); }
            }
        }

        private void PlaybackEnded(Exception error, IconPlayback icon, int endedAt = 0)
        {
            waitingIcon = null;
            bool wasBackground = background != null;
            bool wasFull=fullSession!=null;
            fullSession=null;
            background = null;
            playback.Dispose(); playback = null;
            if(wasFull && error==null && stopReason==null) restoreAfterRun=false;
            Restore();
            string completed = wasBackground ? "已完成 {0} 轮后台回放。" : wasFull ? "已完成 {0} 轮全屏回放。" : "已完成 {0} 次回放。";
            string result = endedAt > 0 ? "已按第 " + endedAt + " 步的规则结束脚本。" : string.Format(completed, total);
            if(cursor!=null)
            {
                int executed=stepSelect.SelectedIndex+1;
                string outcome="第 "+executed+" 步"+cursor.Result+"。";
                if(stopReason!=null || error!=null)
                {
                    cursor=new StepCursor(executed-1);
                    if(error!=null || (debugWindow!=null && !debugWindow.Available)) debugWindow=null;
                }
                else if(cursor.Ended)
                {
                    result=outcome+"本轮已结束。已选中第 1 步，等待手动执行。";
                    cursor=new StepCursor(0);
                    debugWindow=null;
                }
                else result=outcome+"暂停在第 "+(cursor.Index+1)+" 步。";
                updatingStep=true;
                stepSelect.SelectedIndex=cursor.Index;
                updatingStep=false;
            }
            notice.Text = error == null ? stopReason ?? result : error.Message;
            if (error == null && icon != null && cursor==null) notice.Text += icon.Summary();
            journal.Write(notice.Text);
            Refresh();
            if (error != null && !wasBackground && !wasFull) ShowError(error);
            if (closeAfterRun) { closeAfterRun = false; window.Close(); }
        }

        private void Closing(object sender, CancelEventArgs e)
        {
            if (dialog) { e.Cancel = true; return; }
            if (playback != null) { closeAfterRun = true; Stop(null); e.Cancel = true; return; }
            if (!CanReplace()) e.Cancel = true;
        }

        private bool CanReplace()
        {
            if (!dirty) return true;
            dialog = true;
            try
            {
                var answer = MessageBox.Show(window, "当前脚本尚未保存。要先保存吗？", "保存当前脚本",
                    MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
                if (answer == MessageBoxResult.Yes) return Save();
                return answer == MessageBoxResult.No;
            }
            finally { dialog = false; }
        }

        private string ScriptFolder()
        {
            return Directory.CreateDirectory(Workspace.Scripts).FullName;
        }

        private void ShowMcp()
        {
            if (!Idle || dialog) return;
            bool open = false;
            dialog = true;
            try
            {
                var helper = Connect.CreateWindow();
                helper.Owner = window;
                open = helper.ShowDialog() == true;
            }
            catch (Exception ex) { ShowError(ex); }
            finally { dialog = false; }
            if (open) Open(true);
        }

        private void EditIcon()
        {
            if (!Idle || dialog) return;
            dialog = true;
            try
            {
                var editor = new IconEditor(window, script) { BackgroundMode=backgroundPlay.IsChecked==true, Journal=journal, Remote=true, FullScreen=backgroundPlay.IsChecked!=true };
                if (!editor.Show()) return;
                if(cursor!=null) SetDebug(false);
                bool detect=script!=null && script.DetectEntry;
                script = editor.Rules.Count == 0 ? null : new MouseScript { Icons = editor.Rules };
                if (script!=null) script.DetectEntry=detect && Player.CanDetectEntry(script);
                fullEntry.SelectedIndex=script!=null && script.DetectEntry ? (int)FullEntryMode.Automatic : 0;
                if (script == null) path = null;
                dirty = script != null;
                notice.Text = script == null ? "已清空编排步骤。" :
                    "已应用 " + editor.Rules.Count + " 个步骤，可以开始回放。";
                Refresh();
            }
            catch (Exception ex) { ShowError(ex); }
            finally { dialog = false; }
        }

        private bool Save()
        {
            bool wasDialog = dialog;
            dialog = true;
            try
            {
                var picker = new SaveFileDialog { Title = "保存操作脚本", DefaultExt = ".json",
                    Filter = "操作脚本 (*.json)|*.json", AddExtension = true, OverwritePrompt = true,
                    FileName = path == null ? "识图与按键-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json" : Path.GetFileName(path),
                    InitialDirectory = path == null ? ScriptFolder() : Path.GetDirectoryName(path) };
                if (picker.ShowDialog(window) != true) return false;
                script.Save(picker.FileName);
                path = picker.FileName; dirty = false;
                notice.Text = "脚本已保存。"; Refresh(); return true;
            }
            catch (Exception ex) { ShowError(ex); return false; }
            finally { dialog = wasDialog; }
        }

        private void ApplyOpenedScript(MouseScript loaded,string filename)
        {
            if(cursor!=null) SetDebug(false);
            script=loaded;
            path=loaded.SkippedLegacyEvents ? null : filename;
            dirty=loaded.SkippedLegacyEvents;
            bool automatic=loaded.DetectEntry && Player.CanDetectEntry(loaded);
            fullEntry.SelectedIndex=automatic ? (int)FullEntryMode.Automatic : 0;
            notice.Text=loaded.SkippedLegacyEvents ? "已保留识图和手动按键，跳过旧版录制内容。请另存为新脚本。" :
                automatic && EntryAvailable ? "已启用自动识别，点击「开始回放」即可。" : "脚本已打开，可以开始回放。";
            Refresh();
        }

        private void Open(bool fromMcp = false)
        {
            dialog = true;
            try
            {
                var picker = new OpenFileDialog { Title = "打开操作脚本", Filter = "操作脚本 (*.json)|*.json",
                    InitialDirectory = fromMcp || path == null ? ScriptFolder() : Path.GetDirectoryName(path) };
                if (picker.ShowDialog(window) != true) return;
                var loaded = MouseScript.Load(picker.FileName);
                if (!CanReplace()) return;
                ApplyOpenedScript(loaded,picker.FileName);
            }
            catch (Exception ex) { ShowError(ex); }
            finally { dialog = false; }
        }

        private void ShowError(Exception ex)
        {
            bool wasDialog = dialog;
            dialog = true;
            try { MessageBox.Show(window, ex.Message, Program.Product, MessageBoxButton.OK, MessageBoxImage.Information); }
            finally { dialog = wasDialog; }
        }
    }
}
