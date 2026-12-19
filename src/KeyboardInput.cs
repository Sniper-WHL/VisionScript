using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace MouseStudio
{
    internal sealed class TargetWindow
    {
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref System.Drawing.Point point);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
        private static readonly uint OwnPid = (uint)Process.GetCurrentProcess().Id;

        public IntPtr Handle { get; private set; }
        public uint ThreadId { get; private set; }
        public string App { get; private set; }
        private uint pid;
        public static bool IsExternal(IntPtr hwnd)
        {
            uint id;
            return hwnd != IntPtr.Zero && GetWindowThreadProcessId(hwnd, out id) != 0 && id != OwnPid;
        }

        public static TargetWindow Read(IntPtr hwnd, bool allowUntitled=false)
        {
            uint id;
            uint thread = GetWindowThreadProcessId(hwnd, out id);
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || thread == 0 || id == OwnPid) return null;
            var caption = new StringBuilder(256);
            GetWindowText(hwnd, caption, caption.Capacity);
            if (caption.Length == 0 && !allowUntitled) return null;
            // Process names are optional display labels. Identity is checked with the
            // original HWND, window thread and process id on every use.
            var item=new TargetWindow { Handle=hwnd, ThreadId=thread, pid=id, App="前台窗口" };
            try { using (var process = Process.GetProcessById((int)id)) item.App=process.ProcessName; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (Win32Exception) { }
            return item.Exists ? item : null;
        }

        public bool Exists
        {
            get
            {
                uint id;
                return GetWindowThreadProcessId(Handle, out id) == ThreadId && id == pid;
            }
        }
        public bool Available { get { return Exists && IsWindowVisible(Handle) && !Native.IsIconic(Handle); } }
        public bool Contains(IntPtr receiver)
        {
            if (receiver == IntPtr.Zero || !Exists) return false;
            if (receiver == Handle) return true;
            uint id;
            return Native.GetAncestor(receiver, 2) == Handle && GetWindowThreadProcessId(receiver, out id) != 0 && id == pid;
        }
        public System.Drawing.Point ClientOrigin()
        {
            var origin = new System.Drawing.Point();
            if (!Exists || !ClientToScreen(Handle, ref origin))
                throw new InvalidOperationException("无法获取目标窗口的位置。");
            return origin;
        }
    }

    internal sealed class KeyChoice
    {
        public int Code { get; private set; }
        public string Label { get; private set; }
        public static readonly List<KeyChoice> All = Create();

        private static List<KeyChoice> Create()
        {
            var choices = new List<KeyChoice>();
            foreach (int code in new[] { 32, 13, 27, 9, 8, 37, 38, 39, 40, 16, 17, 18, 45, 46, 36, 35, 33, 34 })
                choices.Add(new KeyChoice(code));
            for (int code = 48; code <= 222; code++)
            {
                if ((code <= 57 || (code >= 65 && code <= 90) || (code >= 96 && code <= 135) ||
                    (code >= 186 && code <= 192) || (code >= 219 && code <= 222)) && code != 0x78 && code != 0x7B)
                    choices.Add(new KeyChoice(code));
            }
            return choices;
        }

        private KeyChoice(int code)
        {
            Code = code;
            Label = DisplayName(code);
        }
        public static bool Supported(int code) { return All.Exists(item => item.Code == code); }
        [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint key, uint type);
        public static MouseStep Press(int code)
        {
            uint scan = MapVirtualKey((uint)code, 4);
            // Some layouts return only the shared low byte (e.g. Left and NumPad4).
            // Navigation keys in the editor refer to the dedicated extended cluster.
            bool extended=(code>=0x21 && code<=0x28) || code==0x2D || code==0x2E ||
                          code==0x6F || (scan & 0xFF00)==0xE000;
            return new MouseStep("keyDown") { Key = code, Scan = (int)(scan & 255), Extended = extended };
        }

        private static string DisplayName(int code)
        {
            if (code >= 0x30 && code <= 0x39) return ((char)code).ToString();
            if (code >= 0x60 && code <= 0x69) return "小键盘 " + (code - 0x60);
            switch (code)
            {
                case 0x08: return "退格 Backspace";
                case 0x0D: return "回车 Enter";
                case 0x10: return "左 Shift";
                case 0x11: return "左 Ctrl";
                case 0x12: return "左 Alt";
                case 0x1B: return "Esc";
                case 0x20: return "空格 Space";
                case 0x25: return "← 左方向键";
                case 0x26: return "↑ 上方向键";
                case 0x27: return "→ 右方向键";
                case 0x28: return "↓ 下方向键";
                default: return ((System.Windows.Forms.Keys)code).ToString();
            }
        }
    }
}
