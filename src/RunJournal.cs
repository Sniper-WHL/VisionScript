using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MouseStudio
{
    // Session only. The worker never queues a UI callback for each match or key.
    internal sealed class RunJournal
    {
        internal const int Limit=3000;
        private readonly Queue<string> rows=new Queue<string>();
        private long sequence;
        public void Write(string message)
        {
            lock(rows)
            {
                if(rows.Count>=Limit) rows.Dequeue();
                rows.Enqueue(DateTime.Now.ToString("HH:mm:ss.fff")+"   "+message);
                sequence++;
            }
        }
        public string[] Read(ref long cursor,out bool reset)
        {
            lock(rows)
            {
                reset=cursor<sequence-rows.Count || cursor>sequence;
                if(cursor==sequence) return new string[0];
                var all=rows.ToArray();
                int count=reset ? all.Length : (int)(sequence-cursor);
                cursor=sequence;
                if(count==all.Length) return all;
                var tail=new string[count];
                Array.Copy(all,all.Length-count,tail,0,count);
                return tail;
            }
        }
        public void Clear() { lock(rows) { rows.Clear(); sequence++; } }
        public string Text() { lock(rows) return string.Join(Environment.NewLine,rows.ToArray()); }
    }

    internal sealed class PlaybackLog
    {
        private readonly RunJournal journal;
        private readonly bool stepMode;
        public int Round, Step;
        public PlaybackLog(RunJournal journal, bool stepping) { this.journal=journal; stepMode=stepping; }
        public void Write(string text)
        {
            journal.Write((stepMode ? "单步" : "第 "+Round+" 轮")+(Step>0 ? "  ·  第 "+Step+" 步" : "")+"    "+text);
        }
    }

    internal sealed class LogViewer
    {
        private readonly RunJournal journal;
        private readonly ListBox list;
        private readonly TextBlock hint;
        private readonly CheckBox follow;
        private readonly ObservableCollection<string> lines=new ObservableCollection<string>();
        private readonly DispatcherTimer timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(250) };
        private long cursor;
        public readonly Window Window;
        public LogViewer(Window owner,RunJournal log)
        {
            Window=Program.LoadWindow("LogViewer.xaml");
            Window.Owner=owner;
            journal=log;
            list=(ListBox)Window.FindName("LogLines");
            list.ItemsSource=lines;
            hint=(TextBlock)Window.FindName("LogHint");
            follow=(CheckBox)Window.FindName("Follow");
            follow.Checked+=delegate { Last(); };
            ((Button)Window.FindName("ClearLog")).Click+=delegate { journal.Clear(); Update(); hint.Text="已清空本次会话的日志。"; };
            ((Button)Window.FindName("CopyLog")).Click+=delegate {
                try {
                    string text=journal.Text();
                    if(text.Length==0) { hint.Text="暂无可复制的日志。"; return; }
                    Clipboard.SetText(text);
                    hint.Text="已复制全部日志。";
                } catch(Exception) { hint.Text="剪贴板不可用，请稍后重试。"; }
            };
            ((Button)Window.FindName("Export")).Click+=delegate {
                var dialog=new SaveFileDialog { Title="导出运行日志", Filter="文本文件 (*.txt)|*.txt", DefaultExt=".txt",
                    FileName="VisionScript-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt" };
                try {
                    if(dialog.ShowDialog(Window)==true)
                    {
                        File.WriteAllText(dialog.FileName,journal.Text(),new UTF8Encoding(true));
                        hint.Text="日志已导出。";
                    }
                } catch(Exception ex) { hint.Text="导出失败，"+ex.Message; }
            };
            timer.Tick+=delegate { Update(); };
            Window.Closed+=delegate { timer.Stop(); };
            Window.Loaded+=delegate { Update(); Last(); timer.Start(); };
            Update();
        }
        private void Last() { if(lines.Count>0) list.ScrollIntoView(lines[lines.Count-1]); }
        private void Update()
        {
            bool reset;
            var batch=journal.Read(ref cursor,out reset);
            if(reset) lines.Clear();
            else if(batch.Length==0 && cursor>0) return;
            foreach(var line in batch) lines.Add(line);
            while(lines.Count>RunJournal.Limit) lines.RemoveAt(0);
            ((TextBlock)Window.FindName("EmptyLog")).Visibility=lines.Count==0 ? Visibility.Visible : Visibility.Collapsed;
            ((TextBlock)Window.FindName("LogCount")).Text=lines.Count+" 条";
            if(follow.IsChecked==true) Last();
        }
    }
}
