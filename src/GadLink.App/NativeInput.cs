using System.Runtime.InteropServices;

namespace GadLink.App;

/// <summary>Win32 low-level hooks (capture) and SendInput (replay). Windows only.</summary>
internal static class Native
{
    public const int WhMouseLl = 14;
    public const int WhKeyboardLl = 13;
    public const int WmMouseMove = 0x0200;
    public const int WmLButtonDown = 0x0201;
    public const int WmLButtonUp = 0x0202;
    public const int WmRButtonDown = 0x0204;
    public const int WmRButtonUp = 0x0205;
    public const int WmMButtonDown = 0x0207;
    public const int WmMButtonUp = 0x0208;
    public const int WmMouseWheel = 0x020A;
    public const int WmXButtonDown = 0x020B;
    public const int WmXButtonUp = 0x020C;
    public const int WmMouseHWheel = 0x020E;
    public const int WmKeyDown = 0x0100;
    public const int WmKeyUp = 0x0101;
    public const int WmSysKeyDown = 0x0104;
    public const int WmSysKeyUp = 0x0105;

    public delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int hookId, HookProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    public static extern int ShowCursor(bool show);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint count, Input[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MouseHookStruct
    {
        public Point Pt;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KeyboardHookStruct
    {
        public uint VkCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    public struct Input
    {
        [FieldOffset(0)] public uint Type;
        // Mouse
        [FieldOffset(8)] public int MouseDx;
        [FieldOffset(12)] public int MouseDy;
        [FieldOffset(16)] public uint MouseData;
        [FieldOffset(20)] public uint MouseFlags;
        [FieldOffset(24)] public uint MouseTime;
        [FieldOffset(32)] public IntPtr MouseExtraInfo;
        // Keyboard
        [FieldOffset(8)] public ushort KeyVk;
        [FieldOffset(10)] public ushort KeyScan;
        [FieldOffset(12)] public uint KeyFlags;
        [FieldOffset(16)] public uint KeyTime;
        [FieldOffset(24)] public IntPtr KeyExtraInfo;
    }
}

public sealed class MouseHookEvent
{
    public int Message { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int WheelDelta { get; init; }
    public int XButton { get; init; } // 1 or 2 for X buttons
    public bool Injected { get; init; }
}

public sealed class KeyboardHookEvent
{
    public int VirtualKey { get; init; }
    public int ScanCode { get; init; }
    public bool Down { get; init; }
    public bool Extended { get; init; }
    public bool Injected { get; init; }
}

/// <summary>Installs WH_MOUSE_LL + WH_KEYBOARD_LL. Handlers return true to swallow.</summary>
public sealed class InputHooks : IDisposable
{
    private IntPtr _mouseHook;
    private IntPtr _keyboardHook;
    private Native.HookProc? _mouseProc;     // keep delegates alive
    private Native.HookProc? _keyboardProc;

    public Func<MouseHookEvent, bool>? OnMouse { get; set; }
    public Func<KeyboardHookEvent, bool>? OnKeyboard { get; set; }
    public bool Installed => _mouseHook != IntPtr.Zero;

    public void Install()
    {
        if (Installed) return;
        var module = Native.GetModuleHandle(null);
        _mouseProc = MouseProc;
        _keyboardProc = KeyboardProc;
        _mouseHook = Native.SetWindowsHookEx(Native.WhMouseLl, _mouseProc, module, 0);
        _keyboardHook = Native.SetWindowsHookEx(Native.WhKeyboardLl, _keyboardProc, module, 0);
        if (_mouseHook == IntPtr.Zero || _keyboardHook == IntPtr.Zero)
        {
            Uninstall();
            throw new InvalidOperationException(
                "Gagal memasang hook mouse/keyboard Windows. Coba jalankan GadLink sebagai administrator.");
        }
    }

    public void Uninstall()
    {
        if (_mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_mouseHook);
        if (_keyboardHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_keyboardHook);
        _mouseHook = IntPtr.Zero;
        _keyboardHook = IntPtr.Zero;
    }

    private IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && OnMouse is not null)
        {
            var data = Marshal.PtrToStructure<Native.MouseHookStruct>(lParam);
            var message = wParam.ToInt32();
            var evt = new MouseHookEvent
            {
                Message = message,
                X = data.Pt.X,
                Y = data.Pt.Y,
                WheelDelta = message is Native.WmMouseWheel or Native.WmMouseHWheel
                    ? (short)(data.MouseData >> 16)
                    : 0,
                XButton = message is Native.WmXButtonDown or Native.WmXButtonUp
                    ? (int)(data.MouseData >> 16)
                    : 0,
                Injected = (data.Flags & 0x1) != 0, // LLMHF_INJECTED
            };
            try
            {
                if (OnMouse(evt)) return 1; // swallow
            }
            catch
            {
                // Never let a handler exception break the system hook chain.
            }
        }
        return Native.CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    private IntPtr KeyboardProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && OnKeyboard is not null)
        {
            var data = Marshal.PtrToStructure<Native.KeyboardHookStruct>(lParam);
            var message = wParam.ToInt32();
            var evt = new KeyboardHookEvent
            {
                VirtualKey = (int)data.VkCode,
                ScanCode = (int)data.ScanCode,
                Down = message is Native.WmKeyDown or Native.WmSysKeyDown,
                Extended = (data.Flags & 0x1) != 0,  // LLKHF_EXTENDED
                Injected = (data.Flags & 0x10) != 0, // LLKHF_INJECTED
            };
            try
            {
                if (OnKeyboard(evt)) return 1;
            }
            catch
            {
            }
        }
        return Native.CallNextHookEx(_keyboardHook, code, wParam, lParam);
    }

    public void Dispose() => Uninstall();
}

/// <summary>Replays remote input on this PC via SendInput.</summary>
public static class InputSender
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseMove = 0x0001;
    private const uint MouseAbsolute = 0x8000;
    private const uint MouseVirtualDesk = 0x4000;
    private const uint KeyExtended = 0x0001;
    private const uint KeyUp = 0x0002;

    private static readonly (uint Down, uint Up)[] ButtonFlags =
    {
        (0x0002, 0x0004), // left
        (0x0008, 0x0010), // right
        (0x0020, 0x0040), // middle
        (0x0080, 0x0100), // x1
        (0x0080, 0x0100), // x2
    };

    public static void MoveAbs(ushort xNorm, ushort yNorm)
    {
        Send(new Native.Input
        {
            Type = InputMouse,
            MouseDx = xNorm,
            MouseDy = yNorm,
            MouseFlags = MouseMove | MouseAbsolute | MouseVirtualDesk,
        });
    }

    public static void MoveRel(int dx, int dy)
    {
        Send(new Native.Input
        {
            Type = InputMouse,
            MouseDx = dx,
            MouseDy = dy,
            MouseFlags = MouseMove,
        });
    }

    public static void TypeText(string text)
    {
        // SendKeys is more reliable than KEYEVENTF_UNICODE for apps like
        // Notepad; escape its special characters first.
        var escaped = new System.Text.StringBuilder();
        foreach (var ch in text)
        {
            if ("+^%~(){}[]".Contains(ch)) escaped.Append('{').Append(ch).Append('}');
            else if (ch == '\n') escaped.Append("{ENTER}");
            else if (ch == '\t') escaped.Append("{TAB}");
            else escaped.Append(ch);
        }
        System.Windows.Forms.SendKeys.SendWait(escaped.ToString());
    }


    public static void Button(int button, bool down)
    {
        if (button is < 0 or > 4) return;
        var (downFlag, upFlag) = ButtonFlags[button];
        Send(new Native.Input
        {
            Type = InputMouse,
            MouseFlags = down ? downFlag : upFlag,
            MouseData = button switch { 3 => 1u, 4 => 2u, _ => 0u },
        });
    }

    public static void Wheel(int delta, bool horizontal)
    {
        Send(new Native.Input
        {
            Type = InputMouse,
            MouseFlags = horizontal ? 0x1000u : 0x0800u,
            MouseData = unchecked((uint)delta),
        });
    }

    public static void Key(int virtualKey, int scanCode, bool down, bool extended)
    {
        Send(new Native.Input
        {
            Type = InputKeyboard,
            KeyVk = (ushort)virtualKey,
            KeyScan = (ushort)scanCode,
            KeyFlags = (extended ? KeyExtended : 0) | (down ? 0 : KeyUp),
        });
    }

    /// <summary>Release everything that could stay stuck after a disconnect.</summary>
    public static void ReleaseAll()
    {
        for (var button = 0; button <= 4; button++) Button(button, false);
        foreach (var vk in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5 })
            Key(vk, 0, false, false);
    }

    private static void Send(Native.Input input)
    {
        var inputs = new[] { input };
        Native.SendInput(1, inputs, Marshal.SizeOf<Native.Input>());
    }
}

/// <summary>
/// Raw Input mouse deltas. While the cursor is on the remote PC, the local
/// cursor is pinned to the screen center and hidden, and movement comes from
/// raw relative deltas instead of absolute cursor positions. Deriving deltas
/// from the low-level hook position either collapses to zero (when moves are
/// swallowed) or mirrors the cursor on both screens (when they are not).
/// </summary>
public static class RawMouseInput
{
    public const int WmInput = 0x00FF;
    private const uint RidevInputSink = 0x00000100;
    private const uint RidInput = 0x10000003;
    private const uint RimTypeMouse = 0;
    private const ushort MouseMoveAbsolute = 0x0001;

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public IntPtr Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type;
        public uint Size;
        public IntPtr Device;
        public IntPtr WParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawMouse
    {
        public ushort Flags;
        public ushort ButtonFlags;
        public ushort ButtonData;
        public uint RawButtons;
        public int LastX;
        public int LastY;
        public uint ExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInput
    {
        public RawInputHeader Header;
        public RawMouse Mouse;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(
        RawInputDevice[] devices, uint count, uint size);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(
        IntPtr rawInput, uint command, IntPtr data, ref uint size, uint headerSize);

    public static void Register(IntPtr windowHandle)
    {
        var devices = new[]
        {
            new RawInputDevice
            {
                UsagePage = 0x01, // generic desktop
                Usage = 0x02,     // mouse
                Flags = RidevInputSink,
                Target = windowHandle,
            },
        };
        RegisterRawInputDevices(devices, 1,
            (uint)Marshal.SizeOf<RawInputDevice>());
    }

    private static int _lastAbsoluteX;
    private static int _lastAbsoluteY;
    private static bool _hasAbsolute;

    /// <summary>Extract a relative delta from a WM_INPUT message, if any.</summary>
    public static bool TryGetDelta(IntPtr lParam, int screenWidth, int screenHeight,
        out int dx, out int dy)
    {
        dx = 0;
        dy = 0;
        var size = (uint)Marshal.SizeOf<RawInput>();
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            var copied = GetRawInputData(lParam, RidInput, buffer, ref size,
                (uint)Marshal.SizeOf<RawInputHeader>());
            if (copied == uint.MaxValue || copied == 0) return false;
            var input = Marshal.PtrToStructure<RawInput>(buffer);
            if (input.Header.Type != RimTypeMouse) return false;

            if ((input.Mouse.Flags & MouseMoveAbsolute) != 0)
            {
                // Absolute devices (tablet/RDP): coordinates are 0..65535.
                var x = input.Mouse.LastX * Math.Max(1, screenWidth) / 65535;
                var y = input.Mouse.LastY * Math.Max(1, screenHeight) / 65535;
                if (_hasAbsolute)
                {
                    dx = x - _lastAbsoluteX;
                    dy = y - _lastAbsoluteY;
                }
                _lastAbsoluteX = x;
                _lastAbsoluteY = y;
                _hasAbsolute = true;
            }
            else
            {
                dx = input.Mouse.LastX;
                dy = input.Mouse.LastY;
                _hasAbsolute = false;
            }
            return dx != 0 || dy != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
