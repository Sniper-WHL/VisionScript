using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace MouseStudio
{
    internal sealed class WindowPlayback
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct ThreadInfo
        {
            public int Size, Flags;
            public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
            public int Left, Top, Right, Bottom;
        }

        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref ThreadInfo info);
        [DllImport("user32.dll")] private static extern IntPtr ChildWindowFromPointEx(IntPtr parent, Point point, uint flags);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref Point point);
        [DllImport("user32.dll")] internal static extern bool GetClientRect(IntPtr window, out Rectangle rect);
        [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
        private static extern bool PostMessage(IntPtr window, int message, IntPtr param, IntPtr data);

        public const string Unavailable = "目标窗口已关闭、隐藏或最小化，后台回放已停止。";
        public TargetWindow Target { get; private set; }
        private readonly Dictionary<int, IntPtr> keyRecipients = new Dictionary<int, IntPtr>();
        private readonly Dictionary<int, int> pressedKeys = new Dictionary<int, int>();
        private IntPtr keyboardWindow, clickWindow;
        private int lastPosition;

        public WindowPlayback(TargetWindow target)
        {
            Target = target;
            if (!Target.Available) throw new InvalidOperationException(Unavailable);
            keyboardWindow = KeyboardRecipient();
        }

        public bool Available { get { return Target.Available; } }

        internal bool TrySendClientMouse(MouseStep step, bool regular)
        {
            if (regular ? !Target.Available : !Target.Exists) return false;
            return TrySendMouse(step, regular);
        }

        public bool TrySend(MouseStep step, bool regular)
        {
            if (regular && !Target.Available) throw new InvalidOperationException(Unavailable);
            if (!regular && !Target.Exists) return false;
            if (!step.IsKey) return false;
            SendKey(step);
            return true;
        }

        private void Post(IntPtr receiver, int message, int param, int data)
        {
            if (!Target.Contains(receiver)) throw new InvalidOperationException("原窗口或控件已关闭，后台回放已停止。");
            if (!PostMessage(receiver, message, new IntPtr(param), new IntPtr(data)))
                throw new InvalidOperationException("向目标窗口发送消息失败，后台回放已停止。");
        }

        private IntPtr KeyboardRecipient()
        {
            var info = new ThreadInfo { Size = Marshal.SizeOf(typeof(ThreadInfo)) };
            if (GetGUIThreadInfo(Target.ThreadId, ref info) && Target.Contains(info.Focus)) return info.Focus;
            return Target.Contains(keyboardWindow) ? keyboardWindow : Target.Handle;
        }

        private bool Modifier(int key)
        {
            int left = 0xA0 + (key - 0x10) * 2;
            return pressedKeys.ContainsValue(key) || pressedKeys.ContainsValue(left) || pressedKeys.ContainsValue(left + 1);
        }

        private void SendKey(MouseStep step)
        {
            bool up = step.Action == "keyUp";
            IntPtr receiver;
            bool held = keyRecipients.TryGetValue(step.KeyId, out receiver);
            if (!held) receiver = KeyboardRecipient();
            bool alt = Modifier(0x12);
            bool system = (alt || step.Key == 0x12 || step.Key == 0xA4 || step.Key == 0xA5 || step.Key == 0x79) && !Modifier(0x11);
            int message = system ? 0x104 : 0x100;
            int data = 1 | (step.Scan << 16);
            if (step.Extended) data |= 1 << 24;
            if (system && alt) data |= 1 << 29;
            if (held || up) data |= 1 << 30;
            if (up) data |= 1 << 31;
            Post(receiver, up ? message + 1 : message, step.Key, data);
            if (up)
            {
                keyRecipients.Remove(step.KeyId);
                pressedKeys.Remove(step.KeyId);
            }
            else
            {
                keyboardWindow = receiver;
                keyRecipients[step.KeyId] = receiver;
                pressedKeys[step.KeyId] = step.Key;
            }
        }

        private IntPtr MouseRecipient(Point screen, Point client)
        {
            var receiver = Target.Handle;
            while (true)
            {
                var child = ChildWindowFromPointEx(receiver, client, 7);
                if (child == IntPtr.Zero || child == receiver || !Target.Contains(child)) return receiver;
                client = screen;
                if (!ScreenToClient(child, ref client)) throw new InvalidOperationException(Unavailable);
                receiver = child;
            }
        }

        private bool TrySendMouse(MouseStep step, bool regular)
        {
            if (!regular)
            {
                if (clickWindow == IntPtr.Zero) return false;
                Post(clickWindow, 0x202, 0, lastPosition);
                clickWindow = IntPtr.Zero;
                return true;
            }
            Rectangle rect;
            if (!GetClientRect(Target.Handle, out rect)) throw new InvalidOperationException(Unavailable);
            var client = new Point(step.X, step.Y);
            if (!rect.Contains(client)) return false;
            var screen = Target.ClientOrigin();
            screen.Offset(client);
            if (!Native.OnScreen(screen)) return false;
            var receiver = MouseRecipient(screen, client);
            var point = screen;
            if (!ScreenToClient(receiver, ref point)) throw new InvalidOperationException(Unavailable);
            if (point.X < short.MinValue || point.X > short.MaxValue || point.Y < short.MinValue || point.Y > short.MaxValue)
                return false;
            int position = (point.X & 0xFFFF) | (point.Y << 16);
            Post(receiver, 0x201, 1, position);
            clickWindow = keyboardWindow = receiver;
            lastPosition = position;
            return true;
        }
    }
}
