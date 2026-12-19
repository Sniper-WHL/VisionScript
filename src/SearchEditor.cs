using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Rectangle=System.Drawing.Rectangle;
using Forms=System.Windows.Forms;

namespace MouseStudio
{
    internal sealed class SearchEditor
    {
        private readonly Window window;
        private readonly IconEntry entry;
        private readonly bool background;
        private readonly bool remote;
        private readonly bool full;
        private readonly RunJournal log;
        private readonly ComboBox kind;
        private readonly RadioButton custom;
        private readonly TextBlock result;
        private readonly IconRule[] images;
        private int selected;
        private bool changing, busy;

        public SearchEditor(Window owner, IconEntry entry, bool background, RunJournal log)
            : this(owner,entry,background,log,false) { }

        public SearchEditor(Window owner, IconEntry entry, bool background, RunJournal log,bool remote)
            :this(owner,entry,background,log,remote,false) { }

        public SearchEditor(Window owner, IconEntry entry, bool background, RunJournal log,bool remote,bool full)
        {
            this.full=full;
            this.remote=remote;
            this.entry=entry;
            this.background=background;
            this.log=log;
            images=new[]{entry.Build(),entry.Flow.Expected};
            window=Program.LoadWindow("SearchEditor.xaml");
            window.Owner=owner;
            Find<ScrollViewer>("Body").MaxHeight=Math.Max(250,SystemParameters.WorkArea.Height-76);
            Find<TextBlock>("TitleText").Text="第 "+entry.Number+" 步  ·  识图区域与测试";
            kind=Find<ComboBox>("Kind");
            custom=Find<RadioButton>("Custom");
            result=Find<TextBlock>("Result");
            kind.Items.Add(entry.IsDecision?"判断图片":"点击图片");
            if (images[1]!=null) kind.Items.Add("点击后的验证图");
            kind.IsEnabled=images[1]!=null;
            kind.SelectedIndex=0;
            kind.SelectionChanged+=delegate {
                if (changing) return;
                try { Commit(); selected=kind.SelectedIndex; Display(); }
                catch(Exception ex) { changing=true; kind.SelectedIndex=selected; changing=false; Error(ex.Message); }
            };
            if (background) Find<TextBlock>("TestHint").Text="点测试或框选后，3 秒内切到目标窗口。只识图，不点击。";
            if (remote && !background) Find<TextBlock>("TestHint").Text="3 秒后测试当前画面，只识图，不发送输入。";
            Find<TextBlock>("Coords").Text=background?
                "后台模式以目标窗口内容区左上角为原点，框选时请让窗口完整可见。":
                full?"自动识别全屏画面，坐标以主屏左上角为原点。":
                "全局模式以主屏左上角为原点，副屏可用负坐标。";
            custom.Checked+=delegate { Changed(); };
            custom.Unchecked+=delegate { Changed(); };
            foreach(string id in new[]{"X","Y","W","H"})
                Find<TextBox>(id).TextChanged+=delegate { Changed(); };
            Find<Button>("Draw").Click+=async delegate { await Perform(true); };
            Find<Button>("Test").Click+=async delegate { await Perform(false); };
            Find<Button>("Apply").Click+=delegate {
                if (busy) return;
                try {
                    Commit();
                    entry.Region=images[0].Region;
                    if (images[1]!=null) entry.Flow.Expected=images[1];
                    window.DialogResult=true;
                } catch(Exception ex) { Error(ex.Message); }
            };
            window.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs args){ if(busy) args.Cancel=true; };
            Display();
        }

        public bool Show() { return window.ShowDialog()==true; }
        private T Find<T>(string id) where T : class { return (T)window.FindName(id); }
        private void Error(string message) { result.Foreground=Brushes.Crimson; result.Text=message; }
        private void Changed()
        {
            Find<FrameworkElement>("Fields").IsEnabled=custom.IsChecked==true;
            Find<Image>("Preview").Source=null;
            Find<TextBlock>("Empty").Visibility=Visibility.Visible;
            result.Foreground=Brushes.SlateGray;
            result.Text=custom.IsChecked==true ? "只检查指定范围内的完整图片。" : background ? "查找整个目标窗口内容区。" :
                full ? "全屏时查找目标显示器，窗口模式查找桌面可见画面。" : "查找所有显示器的可见画面。";
        }
        private void Display()
        {
            var rule=images[selected];
            Find<Image>("Picture").Source=rule.Thumbnail;
            Find<TextBlock>("ImageInfo").Text=string.Format("{0}  ·  模板 {1} × {2}  ·  相似度 {3}%",
                background?"单窗口后台":"全局回放",rule.Preview.PixelWidth,rule.Preview.PixelHeight,rule.Similarity);
            Find<RadioButton>(rule.Region==null?"All":"Custom").IsChecked=true;
            var rect=rule.Region==null ? new Rectangle(0,0,rule.Preview.PixelWidth,rule.Preview.PixelHeight) : rule.Region.Bounds;
            Find<TextBox>("X").Text=rect.X.ToString();
            Find<TextBox>("Y").Text=rect.Y.ToString();
            Find<TextBox>("W").Text=rect.Width.ToString();
            Find<TextBox>("H").Text=rect.Height.ToString();
            Changed();
        }
        private int Number(string field)
        {
            int n;
            if(!int.TryParse(Find<TextBox>(field).Text,out n)) throw new InvalidDataException("坐标、宽度和高度须为整数。");
            return n;
        }
        private void Commit()
        {
            var region=custom.IsChecked==true ? new SearchRegion(Number("X"),Number("Y"),Number("W"),Number("H")) : null;
            if (background && region!=null && (region.X<0 || region.Y<0)) throw new InvalidDataException("窗口内坐标不能为负数。");
            images[selected]=images[selected].WithRegion(region);
        }
        private async Task<WindowPlayback> Target()
        {
            if(!background && !remote && !full) return null;
            await Task.Delay(3000);
            if(!background) return null;
            var target=TargetWindow.Read(TargetWindow.GetForegroundWindow());
            if(target==null) throw new InvalidOperationException("未选到可用的目标窗口，请在 3 秒内切换到目标软件。");
            return new WindowPlayback(target);
        }
        private async Task Perform(bool draw)
        {
            if (busy) return;
            busy=true;
            try
            {
                Changed();
                if(draw)
                {
                    Rectangle? selectedArea=await RegionPicker.HiddenAsync<Rectangle?>(window,async delegate {
                        var target=await Target();
                        if(full) using(var session=FullScreenSession.IfFullScreen())
                            if(session!=null) return RegionPicker.PickRegion(session.Bounds,false,session);
                        var bounds=Forms.SystemInformation.VirtualScreen;
                        if (target!=null)
                        {
                            Rectangle client;
                            if (!WindowPlayback.GetClientRect(target.Target.Handle,out client)) throw new InvalidOperationException(WindowPlayback.Unavailable);
                            bounds=new Rectangle(target.Target.ClientOrigin(),client.Size);
                        }
                        return RegionPicker.PickRegion(bounds,background);
                    });
                    if(!selectedArea.HasValue) return;
                    var r=selectedArea.Value;
                    images[selected]=images[selected].WithRegion(new SearchRegion(r.X,r.Y,r.Width,r.Height));
                    Display();
                    return;
                }
                Commit();
                var rule=images[selected];
                var match=await RegionPicker.HiddenAsync<MatchPreview>(window,async delegate {
                    var target=await Target();
                    return await Task.Run(()=>{
                        using(var session=full ? FullScreenSession.IfFullScreen() : null)
                        {
                            if(session!=null && log!=null) session.Trace=log.Write;
                            return new IconPlayback(target,null,CancellationToken.None){Remote=remote,FullScreen=session}.Test(rule);
                        }
                    });
                });
                if(match.Found)
                {
                    Find<TextBlock>("Empty").Visibility=Visibility.Collapsed;
                    Find<Image>("Preview").Source=match.Image;
                    result.Foreground=new SolidColorBrush(Color.FromRgb(0,112,95));
                    result.Text=(remote?"缩放 "+match.ScaleText+"  ·  ":"")+string.Format("匹配度 {0:0.00}%  ·  {1} 毫秒  ·  绿框左上角 ({2}, {3})\n橙点为{4} ({5}, {6})，未发送输入。",
                        match.Score,match.ElapsedMs,match.Bounds.X,match.Bounds.Y,
                        selected==0 && rule.IsClick?"预定点击位置":"图片中心",match.Target.X,match.Target.Y);
                }
                else Error((remote?"多比例测试":"测试")+"未找到符合 "+rule.Similarity+"% 相似度的图片。耗时 "+match.ElapsedMs+
                    (remote?" 毫秒。请检查画面和限定区域，必要时在被控端重新框选。":" 毫秒。请检查范围、遮挡和缩放。"));
                Record(result.Text);
            }
            catch(Exception ex) { Error(ex.Message); if(!draw) Record("测试失败，"+ex.Message); }
            finally { busy=false; }
        }
        private void Record(string message)
        {
            if(log!=null) log.Write("识图测试  ·  第 "+entry.Number+" 步  ·  "+kind.SelectedItem+"  "+message.Replace("\n"," "));
        }
    }
}
