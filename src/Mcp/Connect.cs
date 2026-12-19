using System;
using System.IO;
using System.Diagnostics;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;

namespace MouseStudio
{
    internal static class Connect
    {
        // These are examples for manual copying. No settings are read or written.
        internal static string[] Formats(string exe)
        {
            string path = new JavaScriptSerializer().Serialize(exe);
            const string body = "    \"visionscript\": {\r\n";
            string args = "      \"command\": " + path + ",\r\n      \"args\": [\"--mcp\"]\r\n    }\r\n  }\r\n}";
            return new[] {
                exe,
                "{\r\n  \"mcpServers\": {\r\n" + body + args,
                "{\r\n  \"servers\": {\r\n" + body + "      \"type\": \"stdio\",\r\n" + args,
                "[mcp_servers.visionscript]\r\ncommand = " + path + "\r\nargs = [\"--mcp\"]"
            };
        }

        internal static Window CreateWindow()
        {
            var assembly = typeof(Connect).Assembly;
            var window = Program.LoadWindow("Connect.xaml");
            var formats = (ComboBox)window.FindName("Formats");
            var hint = (TextBlock)window.FindName("Hint");
            var status = (TextBlock)window.FindName("Status");
            var config = (TextBox)window.FindName("Config");
            var prompt = (TextBox)window.FindName("Prompt");
            var copy = (Button)window.FindName("Copy");
            var copyPrompt = (Button)window.FindName("CopyPrompt");
            var argRow = (FrameworkElement)window.FindName("ArgRow");
            var arg = (TextBox)window.FindName("Arg");
            using (var reader = new StreamReader(assembly.GetManifestResourceStream("Prompt.txt")))
                prompt.Text = reader.ReadToEnd().Trim();
            string exe = assembly.Location;
            string[] versions = Formats(exe);
            string[] tips = {
                "名称填 visionscript，类型选 stdio。将下方程序路径和参数分别粘贴到对应栏。",
                "适用于使用 mcpServers 的客户端。已有配置时，只添加 visionscript 这一项。",
                "适用于使用 servers 的客户端。已有配置时，只添加 visionscript 这一项。",
                "适用于 Codex 的 TOML 配置。请核对路径，避免重复添加同名服务。"
            };
            formats.SelectionChanged += delegate {
                int i = formats.SelectedIndex;
                if (i < 0) return;
                config.Text = versions[i];
                config.ScrollToHome();
                hint.Text = tips[i];
                argRow.Visibility = i==0 ? Visibility.Visible : Visibility.Collapsed;
                copy.Content = i==0 ? "复制程序路径" : "复制配置";
                status.Text = "仅提供接入配置，不会修改 AI 客户端设置。";
            };
            formats.SelectedIndex=0;
            copy.Click += delegate { Copy(config,status,formats.SelectedIndex==0 ? "已复制路径。请在参数栏填写 --mcp。" : "已复制接入配置。"); };
            ((Button)window.FindName("CopyArg")).Click += delegate { Copy(arg,status,"已复制参数 --mcp。"); };
            copyPrompt.Click += delegate { Copy(prompt,status,"已复制提示词，请替换最后一行的需求。"); };
            ((Button)window.FindName("OpenScript")).Click += delegate { window.DialogResult = true; };
            ((Button)window.FindName("OpenPictures")).Click += delegate {
                try
                {
                    Directory.CreateDirectory(Workspace.Pictures);
                    Process.Start(new ProcessStartInfo(Workspace.Pictures) { UseShellExecute = true });
                }
                catch (Exception) { status.Text = "无法打开图片素材文件夹，请检查程序目录权限。"; }
            };
            window.MaxHeight = Math.Max(360,SystemParameters.WorkArea.Height-24);
            window.MaxWidth = Math.Max(400,SystemParameters.WorkArea.Width-24);
            return window;
        }

        private static void Copy(TextBox field, TextBlock status, string message)
        {
            try { Clipboard.SetText(field.Text); status.Text=message; }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                field.Focus();
                field.SelectAll();
                status.Text="剪贴板正忙，可按 Ctrl+C 手动复制。";
            }
        }
    }
}
