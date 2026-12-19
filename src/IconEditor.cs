using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace MouseStudio
{
    internal sealed class IconEntry : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        private readonly IconRule source;
        public IconRule Source { get { return source; } }
        public StepFlow Flow { get; set; }
        public SearchRegion Region { get; set; }
        public string AreaText
        {
            get
            {
                string text=Region==null ? "" : "识图区域 " + Region;
                if (Flow.Expected != null && Flow.Expected.Region != null)
                    text += (text.Length>0 ? "    ·    " : "") + "验证图区域 " + Flow.Expected.Region;
                return text;
            }
        }
        public bool IsDecision { get { return Flow.IsDecision; } }
        public string BranchText { get { return "找到 → " + StepFlow.Destination(Flow.Yes) + "     没找到 → " + StepFlow.Destination(Flow.No); } }
        public string FlowSummary
        {
            get
            {
                if (IsDecision || Flow.Empty) return "";
                if (IsKey) return "按键后 → " + StepFlow.Destination(Flow.Yes);
                string search = Flow.SearchTimeoutMs > 0 ? string.Format("找图超时 {0} 毫秒 → {1}",
                    Flow.SearchTimeoutMs, Flow.TimeoutAction) : "";
                if (Flow.Check == CheckKind.None && Flow.Yes == 0 && Flow.No == 0) return search;
                string check = Flow.Verifies ? string.Format("{0}   ·   验证超时 {1} 毫秒   ·   重试 {2} 次     |     ",
                    Flow.Check == CheckKind.Appears ? "等待指定图片出现" : "等待原图消失", Flow.TimeoutMs, Flow.Retries) : "";
                return (search.Length > 0 ? search + "     |     " : "") + check +
                    (Flow.Verifies ? "成功" : "已点击") + " → " + StepFlow.Destination(Flow.Yes) +
                    (Flow.Verifies ? "     失败" : "     未点击") + " → " + StepFlow.Destination(Flow.No);
            }
        }
        public int Number { get; set; }
        public BitmapSource Image { get { return source.Preview; } }
        public BitmapSource Thumbnail { get { return source.Thumbnail; } }
        public string Wait { get; set; }
        public string BeforeClick { get; set; }
        public string Similarity { get; set; }
        public int OffsetX { get; set; }
        public int OffsetY { get; set; }
        public string Hold { get; set; }
        public int Code { get; set; }
        public bool RequiresMatch { get; set; }
        public bool WaitForIcon { get; set; }
        public int MissingAction
        {
            get { return !WaitForIcon ? 1 : Flow.SearchTimeoutMs > 0 ? 2 : 0; }
            set
            {
                if (value < 0 || value > 2 || value == MissingAction || IsKey || IsDecision) return;
                WaitForIcon = value != 1;
                Flow.SearchTimeoutMs = value == 2 ? StepFlow.DefaultSearchTimeoutMs : 0;
                Flow.OnSearchTimeout = 0;
                var changed = PropertyChanged;
                if (changed != null) changed(this, new PropertyChangedEventArgs("FlowSummary"));
            }
        }
        public string MatchText { get; set; }
        public List<KeyChoice> Choices { get { return KeyChoice.All; } }
        public bool IsKey { get { return source.IsKey; } }
        public string Size { get { return Image == null ? "" : Image.PixelWidth + " × " + Image.PixelHeight; } }
        public string ClickText
        {
            get
            {
                if (Image == null) return "";
                return string.Format("选点  ({0}, {1})", Image.PixelWidth / 2 + OffsetX, Image.PixelHeight / 2 + OffsetY);
            }
        }

        public IconEntry(IconRule rule)
        {
            source = rule;
            Region = rule.Region;
            Flow = rule.Flow == null ? new StepFlow() : rule.Flow.Copy();
            Wait = rule.WaitMs.ToString();
            BeforeClick = rule.BeforeClickMs.ToString();
            Similarity = rule.Similarity.ToString();
            OffsetX = rule.OffsetX;
            OffsetY = rule.OffsetY;
            Code = rule.KeyCode;
            Hold = rule.HoldMs.ToString();
            RequiresMatch = rule.RequiresMatch;
            WaitForIcon = rule.WaitForIcon;
        }

        public IconEntry Copy()
        {
            var copy = (IconEntry)MemberwiseClone();
            copy.PropertyChanged = null;
            copy.Flow = Flow.Copy();
            return copy;
        }

        public IconRule Build()
        {
            int wait, similarity, hold;
            if (!int.TryParse(Wait, out wait) || wait < 0 || wait > MouseScript.MaxDuration)
                throw new InvalidDataException("执行后等待须为 0 至 86400000 之间的整数。");
            if (IsKey)
            {
                if (!int.TryParse(Hold, out hold) || hold < 0 || hold > MouseScript.MaxDuration)
                    throw new InvalidDataException("按住时间须为 0 至 86400000 之间的整数。");
                return IconRule.KeyStroke(Code, hold, wait, RequiresMatch).WithFlow(Flow);
            }
            if (!int.TryParse(Similarity, out similarity) || similarity < 85 || similarity > 100)
                throw new InvalidDataException("相似度须为 85 至 100 之间的整数。");
            int beforeClick;
            if (!int.TryParse(BeforeClick, out beforeClick) || beforeClick < 0 || beforeClick > MouseScript.MaxDuration)
                throw new InvalidDataException("点击前等待须为 0 至 86400000 之间的整数。");
            return source.Configure(similarity, wait, OffsetX, OffsetY, WaitForIcon, beforeClick).WithFlow(Flow).WithRegion(Region);
        }
    }

    internal sealed class IconEditor
    {
        private readonly Window window;
        private readonly ListBox list;
        private readonly TextBlock hint;
        private readonly List<IconEntry> rows = new List<IconEntry>();
        private readonly bool hadSteps;
        public List<IconRule> Rules { get; private set; }
        public bool BackgroundMode { get; set; }
        public bool Remote { get; set; }
        public bool FullScreen { get; set; }
        public RunJournal Journal { get; set; }

        public IconEditor(Window owner, MouseScript script)
        {
            window = Program.LoadWindow("IconEditor.xaml");
            window.Owner = owner;
            window.MaxHeight = Math.Max(window.MinHeight, SystemParameters.WorkArea.Height - 45);
            list = Find<ListBox>("Steps");
            hint = Find<TextBlock>("Hint");
            hadSteps = script != null;
            if (hadSteps)
                foreach (var rule in script.Icons) rows.Add(new IconEntry(rule));
            list.ItemsSource = rows;
            list.AddHandler(Button.ClickEvent, new RoutedEventHandler(RowAction));
            Find<Button>("Select").Click += Select;
            Find<Button>("Import").Click += delegate { Import(); };
            Find<Button>("AddDecision").Click += delegate { if (CanAdd(null)) EditFlow(null); };
            Find<Button>("Apply").Click += delegate { Apply(); };
            Find<Button>("AddKey").Click += delegate {
                if (CanAdd(null)) Insert(new IconEntry(IconRule.KeyStroke(32, 60, 0, false)));
            };
            Refresh(null);
        }

        public bool Show()
        {
            if(FullScreen) Find<Button>("Select").Content="＋ 框选图片（3 秒）";
            return window.ShowDialog()==true;
        }
        private T Find<T>(string name) where T : class { return (T)window.FindName(name); }

        private void Refresh(IconEntry selected)
        {
            int preceding = 0;
            for (int index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                row.Number = index + 1;
                if (!row.IsKey && !row.IsDecision) preceding = row.Number;
                if (row.IsKey) row.MatchText = preceding == 0 ? "仅上图点中后按" : "仅第 " + preceding + " 步点中后按";
            }
            list.Items.Refresh();
            if (selected != null)
            {
                list.SelectedItem = selected;
                list.ScrollIntoView(selected);
            }
            Find<StackPanel>("Empty").Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Find<TextBlock>("Total").Text = "共 " + rows.Count + " 步";
            Find<Button>("Apply").IsEnabled = rows.Count > 0 || hadSteps;
            hint.Foreground = Brushes.SlateGray;
            hint.Text = rows.Count == 0 && hadSteps ? "应用后清空当前步骤，已保存的文件不会被删除。" :
                "条件按键只跟随上方最近的识图点击。启用验证时，验证成功后才按键。";
        }

        private void Error(string message)
        {
            hint.Foreground = Brushes.Crimson;
            hint.Text = message;
        }

        private void Apply()
        {
            var rules = new List<IconRule>();
            bool hasImage = false;
            foreach (var row in rows)
            {
                try
                {
                    if (row.RequiresMatch && !hasImage)
                        throw new InvalidDataException("请把条件按键移到对应的图片下方，或取消勾选条件。");
                    if (!row.IsKey && !row.IsDecision) hasImage = true;
                    var rule = row.Build();
                    row.Flow.Validate(rule, rows.Count);
                    rules.Add(rule);
                }
                catch (Exception ex)
                {
                    list.SelectedItem = row;
                    list.ScrollIntoView(row);
                    Error("第 " + row.Number + " 步：" + ex.Message);
                    return;
                }
            }
            if (rules.Count > 0)
            {
                try { new MouseScript { Icons = rules }.Validate(); }
                catch (Exception ex) { Error(ex.Message); return; }
            }
            Rules = rules;
            window.DialogResult = true;
        }

        private void RowAction(object sender, RoutedEventArgs args)
        {
            var button = args.OriginalSource as Button;
            var row = button == null ? null : button.DataContext as IconEntry;
            int index = rows.IndexOf(row);
            if (index < 0) return;
            var previous = rows.ToArray();
            switch (button.Tag as string)
            {
                case "Region":
                    try
                    {
                        var editor = new SearchEditor(window,row,BackgroundMode,Journal,Remote,FullScreen);
                        if (editor.Show()) Refresh(row);
                    }
                    catch (Exception ex) { Error(ex.Message); }
                    return;
                case "Flow":
                    EditFlow(row);
                    return;
                case "Point":
                    if (row.IsDecision) EditFlow(row);
                    else ShowPoint(row);
                    return;
                case "Up":
                    if (index == 0) return;
                    rows.RemoveAt(index);
                    rows.Insert(index - 1, row);
                    break;
                case "Down":
                    if (index == rows.Count - 1) return;
                    rows.RemoveAt(index);
                    rows.Insert(index + 1, row);
                    break;
                case "Copy":
                    if (!CanAdd(row.Image)) return;
                    row = row.Copy();
                    rows.Insert(index + 1, row);
                    break;
                case "Remove":
                    var referrer = rows.Find(item => item != row && (item.Flow.Yes == row.Number ||
                        item.Flow.No == row.Number || item.Flow.OnSearchTimeout == row.Number));
                    if (referrer != null)
                    {
                        Error("第 " + referrer.Number + " 步仍会跳到这里，请先修改它的规则。");
                        return;
                    }
                    rows.RemoveAt(index);
                    row = rows.Count == 0 ? null : rows[Math.Min(index, rows.Count - 1)];
                    break;
                default: return;
            }
            // Resolve numeric destinations against the previous order before renumbering.
            foreach (var item in rows)
            {
                if (item.Flow.Yes > 0) item.Flow.Yes = rows.IndexOf(previous[item.Flow.Yes - 1]) + 1;
                if (item.Flow.No > 0) item.Flow.No = rows.IndexOf(previous[item.Flow.No - 1]) + 1;
                if (item.Flow.OnSearchTimeout > 0)
                    item.Flow.OnSearchTimeout = rows.IndexOf(previous[item.Flow.OnSearchTimeout - 1]) + 1;
            }
            Refresh(row);
        }

        private void EditFlow(IconEntry row)
        {
            try
            {
                var editor = new FlowEditor(window, rows, row) { FullScreen=FullScreen };
                if (!editor.Show()) return;
                if (row == null) Insert(new IconEntry(editor.DecisionRule));
                else if (row.IsDecision)
                {
                    var replacement = new IconEntry(editor.DecisionRule) { Wait = row.Wait };
                    rows[rows.IndexOf(row)] = replacement;
                    Refresh(replacement);
                }
                else
                {
                    row.Flow = editor.Result;
                    row.WaitForIcon = editor.WaitsForImage;
                    Refresh(row);
                }
            }
            catch (Exception ex) { Error(ex.Message); }
        }

        private void ShowPoint(IconEntry row)
        {
            if (row.Image == null) return;
            var picker = new ImagePointEditor(window, row);
            if (picker.Show()) Refresh(row);
        }

        private bool CanAdd(BitmapSource image)
        {
            if (rows.Count >= MouseScript.MaxIcons)
            {
                Error("每个脚本最多可设置 " + MouseScript.MaxIcons + " 个编排步骤。");
                return false;
            }
            if (image == null) return true;
            long pixels = image.PixelWidth * image.PixelHeight;
            foreach (var entry in rows)
                if (entry.Image != null) pixels += entry.Image.PixelWidth * entry.Image.PixelHeight;
            if (pixels <= IconRule.MaxTotalPixels) return true;
            Error("图片总像素超过 67108864，请缩小选区后再试。");
            return false;
        }

        private void Insert(IconEntry row)
        {
            rows.Add(row);
            Refresh(row);
        }

        private void SetImage(BitmapSource picture)
        {
            if (CanAdd(picture)) Insert(new IconEntry(new IconRule(picture, 95, waitForIcon: true)));
        }

        private void Import()
        {
            var picker = new OpenFileDialog { Title = "添加识图图片", Multiselect = true, Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.ico" };
            if (picker.ShowDialog(window) != true) return;
            var errors = new List<string>();
            foreach (string path in picker.FileNames)
            {
                if (!CanAdd(null)) return;
                try { using (var input = File.OpenRead(path)) SetImage(IconRule.ReadImage(input)); }
                catch (Exception ex) { errors.Add(Path.GetFileName(path) + "：" + ex.Message); }
            }
            if (errors.Count > 0) Error("未添加 " + errors.Count + " 张。" + errors[0]);
        }

        private async void Select(object sender, RoutedEventArgs args)
        {
            if (!CanAdd(null)) return;
            try
            {
                var picture = await RegionPicker.PickTemplate(window,FullScreen);
                if (picture != null) SetImage(picture);
            }
            catch (Exception ex) { Error(ex.Message); }
        }
    }
}
