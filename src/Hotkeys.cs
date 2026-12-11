using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace NvidiaDeck
{
    internal static class Hotkeys
    {
        const string SettingsPath = @"Software\NVIDIA Corporation\Global\ShadowPlay\NVSPCAPS";
        const int Alt = 0x12;

        internal static int[] Configured(string action)
        {
            string prefix;
            int defaultKey;
            switch (action)
            {
                case Controls.Overlay: prefix = "GFEOverlayHKeyV2"; defaultKey = 'Z'; break;
                case Controls.Screenshot: prefix = "ScreenshotHKey"; defaultKey = 0x70; break;
                case Controls.Record: prefix = "ManualHKey"; defaultKey = 0x78; break;
                default: throw new ArgumentOutOfRangeException("action");
            }
            using (var settings = Registry.CurrentUser.OpenSubKey(SettingsPath))
                return Decode(name => settings == null ? null : settings.GetValue(name), prefix, defaultKey);
        }

        static int Number(object value)
        {
            if (value is int) return (int)value;
            var bytes = value as byte[];
            return bytes != null && bytes.Length == 4 ? BitConverter.ToInt32(bytes, 0) : -1;
        }

        internal static int[] Decode(Func<string, object> get, string prefix, int defaultKey)
        {
            object rawCount = get(prefix + "Count");
            if (rawCount == null) return new[] { Alt, defaultKey };
            int count = Number(rawCount);
            if (count < 1 || count > 6) throw new InvalidOperationException("NVIDIA 快捷键未绑定或配置无效。");
            var keys = new List<int>(count);
            for (int i = 0; i < count; i++)
            {
                int vk = Number(get(prefix + i));
                if (vk < 8 || vk > 254 || keys.Contains(vk)) throw new InvalidOperationException("NVIDIA 快捷键配置无效。");
                keys.Add(vk);
            }
            return keys.ToArray();
        }

        // The INPUT union must have room for MOUSEINPUT even for keyboard-only calls.
        [StructLayout(LayoutKind.Sequential)]
        struct KeyboardInput { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct MouseInput { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Explicit)]
        struct InputData
        {
            [FieldOffset(0)] public KeyboardInput Keyboard;
            [FieldOffset(0)] public MouseInput Mouse;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Input { public uint Type; public InputData Data; }

        [DllImport("user32.dll", SetLastError = true)]
        static extern uint SendInput(uint count, Input[] input, int size);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint key, uint mapType);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

        static Input Stroke(int key, bool release)
        {
            uint scan = MapVirtualKey((uint)key, 4); // MAPVK_VK_TO_VSC_EX
            var keyboard = new KeyboardInput { Key = (ushort)key, Scan = (ushort)(scan & 255),
                Flags = ((scan >> 8) == 0xe0 ? 1u : 0u) | (release ? 2u : 0u) };
            return new Input { Type = 1, Data = new InputData { Keyboard = keyboard } };
        }

        static bool OverlayRunning()
        {
            using (var current = Process.GetCurrentProcess())
            {
                var overlays = Process.GetProcessesByName("NVIDIA Overlay");
                try
                {
                    foreach (var process in overlays)
                        if (process.SessionId == current.SessionId) return true;
                    return false;
                }
                finally { foreach (var process in overlays) process.Dispose(); }
            }
        }

        internal static void Send(string action)
        {
            if (!OverlayRunning()) throw new InvalidOperationException("请在 NVIDIA App 中启用游戏内覆盖。");
            var keys = Configured(action);
            // Avoid adding an unintended physical modifier or releasing a user's key.
            foreach (int key in new[] { 0x10, 0x11, Alt, 0x5b, 0x5c })
                if (GetAsyncKeyState(key) < 0) throw new InvalidOperationException("请松开键盘修饰键后重试。");
            var input = new Input[keys.Length * 2];
            for (int i = 0; i < keys.Length; i++)
            {
                if (GetAsyncKeyState(keys[i]) < 0) throw new InvalidOperationException("快捷键正在被按住。");
                input[i] = Stroke(keys[i], false);
                input[input.Length - 1 - i] = Stroke(keys[i], true);
            }
            int size = Marshal.SizeOf(typeof(Input));
            int sent = (int)SendInput((uint)input.Length, input, size);
            if (sent == input.Length) return;
            int outstanding = Math.Min(sent, input.Length - sent);
            if (outstanding > 0)
            {
                var releases = new Input[outstanding];
                Array.Copy(input, input.Length - outstanding, releases, 0, outstanding);
                SendInput((uint)outstanding, releases, size);
            }
            throw new InvalidOperationException("Windows 未完整发送 NVIDIA 快捷键。");
        }
    }
}
