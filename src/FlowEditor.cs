using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace MouseStudio
{
    internal sealed class FlowEditor
    {
        internal bool FullScreen;
        private sealed class Choice
        {
            public int Value { get; set; }
            public string Label { get; set; }
            public BitmapSource Image { get; set; }
        }

        private readonly Window window;
        private readonly bool decision, key;
        private readonly ComboBox check, yes, no, reuse, searchMode, timeoutAction;
        private readonly List<IconEntry> rows;
        private readonly IconEntry row;
        private BitmapSource picture;
        public StepFlow Result { get; private set; }
        public bool WaitsForImage { get { return !key && !decision && searchMode.SelectedIndex != 1; } }
        public IconRule DecisionRule { get; private set; }

        public FlowEditor(Window owner, List<IconEntry> steps, IconEntry edit)
        {
            rows = steps;
            row = edit;
            decision = edit == null || edit.IsDecision;
            key = edit != null && edit.IsKey;
            var flow = edit == null ? new StepFlow { Check = CheckKind.Decision, No = StepFlow.SkipNext } : edit.Flow;
            window = Program.LoadWindow("FlowEditor.xaml");
            window.Owner = owner;
            Find<ScrollViewer>("Body").MaxHeight = Math.Max(220, SystemParameters.WorkArea.Height - 80);
            string title = decision ? "图片判断" : key ? "按键后跳转" : "找图、点击验证与跳转";
            window.Title = title + "  |  VisionScript";
            Find<TextBlock>("Heading").Text = (edit == null ? "添加" : "第 " + edit.Number + " 步   ·   ") + title;
            Find<TextBlock>("Intro").Text = decision ? "只检查一次画面，不点击图片。分别设置找到和没找到时执行哪一步。" :
                key ? "按键执行完并等待后，前往指定步骤。条件不满足时直接继续下一步。" :
                "找图超时决定图片没出现时怎么办。验证超时从点击后开始计算。";
            searchMode = Find<ComboBox>("SearchMode");
            timeoutAction = Find<ComboBox>("TimeoutAction");
            Visible("SearchBlock", !decision && !key);
            searchMode.SelectedIndex = decision || key ? 1 : edit.MissingAction;
            var searchTimeout = Find<TextBox>("SearchTimeout");
            searchTimeout.TextChanged += delegate {
                int ms;
                Find<TextBlock>("SearchSeconds").Text = int.TryParse(searchTimeout.Text, out ms) &&
                    ms > 0 && ms <= MouseScript.MaxDuration ? string.Format("= {0:0.###} 秒", ms / 1000m) : "";
            };
            searchTimeout.Text = (flow.SearchTimeoutMs > 0 ?
                flow.SearchTimeoutMs : StepFlow.DefaultSearchTimeoutMs).ToString();
            check = Find<ComboBox>("Check");
            yes = Find<ComboBox>("Yes");
            no = Find<ComboBox>("No");
            reuse = Find<ComboBox>("Reuse");
            Visible("CheckBlock", !decision && !key);
            Visible("NoRow", !key);
            check.SelectedIndex = flow.Verifies ? (int)flow.Check : 0;
            if (flow.Verifies)
            {
                Find<TextBox>("Retries").Text = flow.Retries.ToString();
                Find<TextBox>("Timeout").Text = flow.TimeoutMs.ToString();
            }
            var options = new List<Choice>();
            foreach (int id in new[] { 0, StepFlow.SkipNext, StepFlow.EndRound, StepFlow.Stop })
                options.Add(new Choice { Value = id, Label = id == 0 ? "继续下一步" : StepFlow.Destination(id) });
            reuse.Items.Add(new Choice { Label = "从脚本选图…" });
            foreach (var step in rows)
            {
                var item = new Choice {
                    Label = "第 " + step.Number + " 步  ·  " + (step.IsDecision ? "图片判断" : step.IsKey ?
                        "按键 " + KeyChoice.All.Find(k => k.Code == step.Code).Label : "识图点击"),
                    Value = step.Number, Image = step.Image
                };
                options.Add(item);
                if (item.Image != null) reuse.Items.Add(item);
            }
            yes.ItemsSource = options;
            no.ItemsSource = options;
            yes.SelectedValue = flow.Yes;
            no.SelectedValue = flow.No;
            var timeoutOptions = options.FindAll(item => item.Value != StepFlow.SkipNext);
            timeoutOptions[0] = new Choice { Value = 0, Label = "跳过本步，继续下一步" };
            timeoutAction.ItemsSource = timeoutOptions;
            timeoutAction.SelectedValue = flow.OnSearchTimeout;
            reuse.SelectedIndex = 0;
            reuse.IsEnabled = reuse.Items.Count > 1;
            reuse.SelectionChanged += delegate {
                if (reuse.SelectedIndex <= 0) return;
                var item = (Choice)reuse.SelectedItem;
                SetPicture(item.Image);
                Find<TextBox>("Similarity").Text = rows[item.Value - 1].Similarity;
                reuse.SelectedIndex = 0;
            };
            if (decision && edit != null)
            {
                SetPicture(edit.Image);
                Find<TextBox>("Similarity").Text = edit.Similarity;
            }
            else if (flow.Expected != null)
            {
                SetPicture(flow.Expected.Preview);
                Find<TextBox>("Similarity").Text = flow.Expected.Similarity.ToString();
            }
            check.SelectionChanged += delegate { Refresh(); };
            searchMode.SelectionChanged += delegate { Refresh(); };
            Find<Button>("Import").Click += delegate { Import(); };
            Find<Button>("Capture").Click += Capture;
            Find<Button>("Apply").Click += delegate { Apply(); };
            Refresh();
        }

        private T Find<T>(string name) where T : class { return (T)window.FindName(name); }
        private void Visible(string name, bool show) { Find<FrameworkElement>(name).Visibility = show ? Visibility.Visible : Visibility.Collapsed; }
        public bool Show()
        {
            if(FullScreen) Find<Button>("Capture").Content="框选图片（3 秒）";
            return window.ShowDialog()==true;
        }

        private void Refresh()
        {
            bool verify = check.SelectedIndex > 0;
            Visible("SearchTiming", searchMode.SelectedIndex == 2);
            Visible("Timing", verify);
            Visible("PictureBlock", decision || check.SelectedIndex == 2);
            Find<TextBlock>("PictureTitle").Text = decision ? "要判断的图片" : "点击成功后应出现的图片";
            Find<TextBlock>("YesLabel").Text = decision ? "找到图片" : key ? "执行后" : verify ? "验证成功" : "已点击";
            Find<TextBlock>("NoLabel").Text = decision ? "没找到图片" : verify ? "最终失败" : "未点击";
            Find<TextBlock>("RouteHint").Text = decision || key ?
                "跳到前面的步骤会重复执行。可随时停止回放。" :
                searchMode.SelectedIndex == 2 ? "等图超时只走「找图超时后」的去向，不点击、不重试，也不执行关联按键。" :
                searchMode.SelectedIndex == 1 ? "找不到原图时也会走下方分支。验证失败不会执行关联按键。" :
                "等待出现不限时。如需超时后跳转，请选「限时等待」。";
        }

        private void SetPicture(BitmapSource image)
        {
            picture = image;
            Find<Image>("Preview").Source = image;
            Visible("Placeholder", false);
            Visible("Error", false);
        }

        private void Error(string message)
        {
            Find<TextBlock>("Error").Text = message;
            Visible("Error", true);
        }

        private void Import()
        {
            var dialog = new OpenFileDialog { Title = "选择图片", Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.ico" };
            if (dialog.ShowDialog(window) != true) return;
            try { using (var stream = File.OpenRead(dialog.FileName)) SetPicture(IconRule.ReadImage(stream)); }
            catch (Exception ex) { Error(ex.Message); }
        }

        private async void Capture(object sender, RoutedEventArgs args)
        {
            try
            {
                var image = await RegionPicker.PickTemplate(window,FullScreen);
                if (image != null) SetPicture(image);
            }
            catch (Exception ex) { Error(ex.Message); }
        }

        private void Apply()
        {
            try
            {
                if (yes.SelectedIndex < 0 || no.SelectedIndex < 0) throw new InvalidDataException("请重新选择跳转步骤。");
                var flow = new StepFlow {
                    Check = decision ? CheckKind.Decision : (CheckKind)check.SelectedIndex,
                    Yes = (int)yes.SelectedValue, No = key ? 0 : (int)no.SelectedValue
                };
                if (searchMode.SelectedIndex == 2)
                {
                    if (!int.TryParse(Find<TextBox>("SearchTimeout").Text, out flow.SearchTimeoutMs) ||
                        flow.SearchTimeoutMs < 1 || flow.SearchTimeoutMs > MouseScript.MaxDuration)
                        throw new InvalidDataException("找图超时须为 1 至 86400000 之间的整数，单位为毫秒。");
                    if (timeoutAction.SelectedIndex < 0) throw new InvalidDataException("请选择找图超时后的去向。");
                    flow.OnSearchTimeout = (int)timeoutAction.SelectedValue;
                }
                if (flow.Verifies)
                {
                    if (!int.TryParse(Find<TextBox>("Timeout").Text, out flow.TimeoutMs) ||
                        !int.TryParse(Find<TextBox>("Retries").Text, out flow.Retries))
                        throw new InvalidDataException("超时和重试次数须为整数。");
                }
                if (decision || flow.Check == CheckKind.Appears)
                {
                    if (picture == null) throw new InvalidDataException("请先框选、导入或从脚本选择一张图片。");
                    int score;
                    if (!int.TryParse(Find<TextBox>("Similarity").Text, out score) || score < 85 || score > 100)
                        throw new InvalidDataException("相似度须为 85 至 100 之间的整数。");
                    var template = new IconRule(picture, score, beforeClickMs: 0);
                    // A rule edit must not expand a previous search region silently.
                    if (row != null)
                    {
                        var region=decision ? row.Region : row.Flow.Expected == null ? null : row.Flow.Expected.Region;
                        if (region != null) template = template.WithRegion(region);
                    }
                    if (decision) DecisionRule = template.WithFlow(flow);
                    else flow.Expected = template;
                }
                flow.Validate(decision ? DecisionRule : row.Source, rows.Count, WaitsForImage);
                Result = flow;
                window.DialogResult = true;
            }
            catch (Exception ex) { Error(ex.Message); }
        }
    }
}
