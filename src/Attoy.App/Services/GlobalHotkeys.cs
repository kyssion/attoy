using System.Runtime.InteropServices;

namespace Attoy.App.Services;

public sealed record HotkeySpec(bool Ctrl, bool Alt, bool Shift, bool Meta, string Key);

/// <summary>
/// Registers a process-wide show/hide hotkey through native platform APIs:
/// Carbon RegisterEventHotKey (macOS), RegisterHotKey (Windows) and XGrabKey (X11).
/// Unsupported/invalid gestures simply return false; they never crash the app.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private Action? _callback;
    private string? _registeredGesture;
    private HotkeyRegistration? _registration;

    public string? RegisteredGesture => _registeredGesture;

    public static bool TryParse(string? text, out HotkeySpec spec)
    {
        spec = new HotkeySpec(false, false, false, false, string.Empty);
        if (string.IsNullOrWhiteSpace(text)) return false;
        var tokens = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return false;
        bool ctrl = false, alt = false, shift = false, meta = false;
        for (var i = 0; i < tokens.Length - 1; i++)
        {
            switch (tokens[i].ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                case "cmdorctrl":
                case "commandorcontrol":
                    ctrl = true;
                    break;
                case "cmd":
                case "command":
                case "meta":
                case "super":
                case "win":
                    meta = true;
                    break;
                case "alt":
                case "option":
                    alt = true;
                    break;
                case "shift":
                    shift = true;
                    break;
                default:
                    return false;
            }
        }
        var key = NormalizeKey(tokens[^1]);
        if (key is null) return false;
        spec = new HotkeySpec(ctrl, alt, shift, meta, key);
        return true;
    }

    private static string? NormalizeKey(string raw)
    {
        var key = raw.Trim().ToUpperInvariant();
        if (key.Length == 1 && (key[0] is >= 'A' and <= 'Z' || key[0] is >= '0' and <= '9')) return key;
        if (key is "SPACE" or "TAB" or "ENTER" or "RETURN" or "ESC" or "ESCAPE") return key;
        if (key is "PLUS" or "MINUS" or "F1" or "F2" or "F3" or "F4" or "F5" or "F6" or "F7" or "F8" or "F9" or "F10" or "F11" or "F12"
            or "F13" or "F14" or "F15" or "F16" or "F17" or "F18" or "F19" or "F20" or "F21" or "F22" or "F23" or "F24") return key;
        if (key == "ESC") return "ESCAPE";
        return null;
    }

    public bool Register(string? gesture, Action callback)
    {
        Unregister();
        if (!TryParse(gesture, out var spec)) return false;
        _callback = callback;
        HotkeyRegistration? registration = null;
        try
        {
            if (OperatingSystem.IsMacOS()) registration = MacHotkeyRegistration.TryCreate(spec, callback);
            else if (OperatingSystem.IsWindows()) registration = WindowsHotkeyRegistration.TryCreate(spec, callback);
            else if (OperatingSystem.IsLinux()) registration = X11HotkeyRegistration.TryCreate(spec, callback);
        }
        catch (Exception)
        {
            registration?.Dispose();
            registration = null;
        }
        if (registration is null)
        {
            _callback = null;
            return false;
        }
        _registration = registration;
        _registeredGesture = gesture;
        return true;
    }

    public void Unregister()
    {
        try { _registration?.Dispose(); } catch (Exception) { }
        _registration = null;
        _registeredGesture = null;
        _callback = null;
    }

    public void Dispose() => Unregister();
}

internal abstract class HotkeyRegistration : IDisposable
{
    public abstract void Dispose();
}

internal sealed class MacHotkeyRegistration : HotkeyRegistration
{
    private const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
    private const uint EventClassKeyboard = 0x6B657962; // 'keyb'
    private const uint EventHotKeyPressed = 5;
    private const uint ParamDirectObject = 0x2D2D2D2D; // '----'
    private const uint TypeEventHotKeyId = 0x686B6964; // 'hkid'
    private const uint Signature = 0x41546F59; // 'AToY'

    private delegate int EventHandlerProc(IntPtr nextHandler, IntPtr eventRef, IntPtr userData);

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTypeSpec { public uint EventClass; public uint EventKind; }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventHotKeyId { public uint Signature; public uint Id; }

    private static readonly object Gate = new();
    private static readonly Dictionary<uint, Action> Callbacks = [];
    private static EventHandlerProc? _handler;
    private static IntPtr _handlerRef;
    private static uint _nextId = 1;

    [DllImport(Carbon)] private static extern int RegisterEventHotKey(uint keyCode, uint modifiers, EventHotKeyId id, IntPtr target, uint options, out IntPtr refCon);
    [DllImport(Carbon)] private static extern int UnregisterEventHotKey(IntPtr hotKeyRef);
    [DllImport(Carbon)] private static extern IntPtr GetApplicationEventTarget();
    [DllImport(Carbon)] private static extern int InstallEventHandler(IntPtr target, EventHandlerProc handler, uint count, ref EventTypeSpec types, IntPtr userData, out IntPtr handlerRef);
    [DllImport(Carbon)] private static extern int RemoveEventHandler(IntPtr handlerRef);
    [DllImport(Carbon)] private static extern int GetEventParameter(IntPtr eventRef, uint name, uint desiredType, IntPtr actualType, nuint bufferSize, IntPtr actualSize, out EventHotKeyId data);

    private readonly uint _id;
    private readonly IntPtr _hotKeyRef;

    private MacHotkeyRegistration(uint id, IntPtr hotKeyRef)
    {
        _id = id;
        _hotKeyRef = hotKeyRef;
    }

    private static uint MacKeyCode(string key) => key switch
    {
        "A" => 0, "S" => 1, "D" => 2, "F" => 3, "H" => 4, "G" => 5, "Z" => 6, "X" => 7, "C" => 8, "V" => 9,
        "B" => 11, "Q" => 12, "W" => 13, "E" => 14, "R" => 15, "Y" => 16, "T" => 17, "1" => 18, "2" => 19,
        "3" => 20, "4" => 21, "6" => 22, "5" => 23, "9" => 25, "7" => 26, "8" => 28, "0" => 29, "O" => 31,
        "U" => 32, "I" => 34, "P" => 35, "L" => 37, "J" => 38, "K" => 40, "N" => 45, "M" => 46,
        "SPACE" => 49, "TAB" => 48, "ENTER" => 36, "RETURN" => 36, "ESC" => 53, "ESCAPE" => 53,
        "F1" => 122, "F2" => 120, "F3" => 99, "F4" => 118, "F5" => 96, "F6" => 97, "F7" => 98, "F8" => 100,
        "F9" => 101, "F10" => 109, "F11" => 103, "F12" => 111, "F13" => 105, "F14" => 107, "F15" => 113,
        "F16" => 106, "F17" => 64, "F18" => 79, "F19" => 80, "F20" => 90, "F21" => 0, "F22" => 0, "F23" => 0, "F24" => 0,
        _ => 0,
    };

    public static MacHotkeyRegistration? TryCreate(HotkeySpec spec, Action callback)
    {
        if (spec.Key is "PLUS" or "MINUS" or "F21" or "F22" or "F23" or "F24") return null;
        EnsureHandler();
        uint modifiers = 0;
        if (spec.Ctrl) modifiers |= 0x1000; // controlKey
        if (spec.Alt) modifiers |= 0x0800; // optionKey
        if (spec.Shift) modifiers |= 0x0200; // shiftKey
        if (spec.Meta) modifiers |= 0x0100; // cmdKey
        uint id;
        lock (Gate)
        {
            id = _nextId++;
            Callbacks[id] = callback;
        }
        var status = RegisterEventHotKey(MacKeyCode(spec.Key), modifiers, new EventHotKeyId { Signature = Signature, Id = id },
            GetApplicationEventTarget(), 0, out var hotKeyRef);
        if (status != 0 || hotKeyRef == IntPtr.Zero)
        {
            lock (Gate) Callbacks.Remove(id);
            return null;
        }
        return new MacHotkeyRegistration(id, hotKeyRef);
    }

    private static void EnsureHandler()
    {
        lock (Gate)
        {
            if (_handlerRef != IntPtr.Zero) return;
            _handler = OnCarbonEvent;
            var type = new EventTypeSpec { EventClass = EventClassKeyboard, EventKind = EventHotKeyPressed };
            InstallEventHandler(GetApplicationEventTarget(), _handler, 1, ref type, IntPtr.Zero, out _handlerRef);
        }
    }

    private static int OnCarbonEvent(IntPtr nextHandler, IntPtr eventRef, IntPtr userData)
    {
        var status = GetEventParameter(eventRef, ParamDirectObject, TypeEventHotKeyId, IntPtr.Zero,
            (nuint)Marshal.SizeOf<EventHotKeyId>(), IntPtr.Zero, out var id);
        if (status == 0)
        {
            Action? callback;
            lock (Gate) Callbacks.TryGetValue(id.Id, out callback);
            try { callback?.Invoke(); } catch (Exception) { }
        }
        return 0;
    }

    public override void Dispose()
    {
        UnregisterEventHotKey(_hotKeyRef);
        lock (Gate) Callbacks.Remove(_id);
    }
}

internal sealed class WindowsHotkeyRegistration : HotkeyRegistration
{
    private readonly int _id;
    private readonly Action _callback;

    private WindowsHotkeyRegistration(int id, Action callback)
    {
        _id = id;
        _callback = callback;
    }

    public static WindowsHotkeyRegistration? TryCreate(HotkeySpec spec, Action callback)
    {
        var host = WindowsMessageHost.Instance;
        if (!host.EnsureStarted()) return null;
        uint modifiers = 0;
        if (spec.Alt) modifiers |= 1;
        if (spec.Ctrl) modifiers |= 2;
        if (spec.Shift) modifiers |= 4;
        if (spec.Meta) modifiers |= 8;
        uint vk = spec.Key switch
        {
            "SPACE" => 0x20u,
            "TAB" => 0x09u,
            "ENTER" or "RETURN" => 0x0Du,
            "ESC" or "ESCAPE" => 0x1Bu,
            _ when spec.Key.StartsWith("F", StringComparison.Ordinal) && int.TryParse(spec.Key[1..], out var n) && n is >= 1 and <= 24 => (uint)(0x70 + n - 1),
            _ when spec.Key.Length == 1 => (uint)spec.Key[0],
            _ => 0u,
        };
        if (vk == 0) return null;
        var id = host.NextId();
        var registration = new WindowsHotkeyRegistration((int)id, callback);
        host.Callbacks[(int)id] = callback;
        if (!RegisterHotKey(host.Handle, id, modifiers, vk))
        {
            host.Callbacks.TryRemove((int)id, out _);
            return null;
        }
        return registration;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public override void Dispose()
    {
        var host = WindowsMessageHost.Instance;
        if (host.Handle == IntPtr.Zero) return;
        UnregisterHotKey(host.Handle, _id);
        host.Callbacks.TryRemove(_id, out _);
        GC.KeepAlive(_callback);
    }

    private sealed class WindowsMessageHost
    {
        public static WindowsMessageHost Instance { get; } = new();
        public readonly System.Collections.Concurrent.ConcurrentDictionary<int, Action> Callbacks = new();
        private int _ids;
        public IntPtr Handle { get; private set; }
        private Thread? _thread;
        private readonly ManualResetEventSlim _ready = new(false);

        private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        private static WndProc? _wndProc;
        private const uint WmHotkey = 0x0312;
        private const uint WmClose = 0x0010;
        private const uint WmDestroy = 0x0002;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WndClassEx
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string? lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Msg { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public int ptX; public int ptY; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WndClassEx wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowEx(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int GetMessage(out Msg msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref Msg msg);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClass(string className, IntPtr instance);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        public int NextId() => Interlocked.Increment(ref _ids);

        public bool EnsureStarted()
        {
            if (Handle != IntPtr.Zero) return true;
            _thread = new Thread(ThreadMain) { IsBackground = true, Name = "AttoyHotkey" };
            _thread.Start();
            _ready.Wait(TimeSpan.FromSeconds(2));
            return Handle != IntPtr.Zero;
        }

        private void ThreadMain()
        {
            _wndProc = Proc;
            var wc = new WndClassEx
            {
                cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = GetModuleHandle(null),
                lpszClassName = "AttoyHotkeyWindow",
            };
            RegisterClassEx(ref wc);
            Handle = CreateWindowEx(0, wc.lpszClassName, "AttoyHotkey", 0, 0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, wc.hInstance, IntPtr.Zero);
            _ready.Set();
            if (Handle == IntPtr.Zero) return;
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
            DestroyWindow(Handle);
            UnregisterClass(wc.lpszClassName, wc.hInstance);
            Handle = IntPtr.Zero;
        }

        private IntPtr Proc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WmHotkey)
            {
                if (Callbacks.TryGetValue(wParam.ToInt32(), out var callback))
                    ThreadPool.QueueUserWorkItem(_ => { try { callback(); } catch (Exception) { } });
                return IntPtr.Zero;
            }
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }
    }
}

internal sealed class X11HotkeyRegistration : HotkeyRegistration
{
    private const string LibX11 = "libX11.so.6";
    private readonly IntPtr _display;
    private readonly IntPtr _root;
    private readonly byte _keyCode;
    private readonly uint _modifiers;
    private readonly Thread _thread;
    private volatile bool _stopping;

    private delegate int XErrorHandler(IntPtr display, ref XErrorEvent error);
    [StructLayout(LayoutKind.Sequential)] private struct XErrorEvent { public int type; public IntPtr display; public byte resourceId; public byte serial; public byte errorCode; public byte requestCode; public byte minorCode; public int pad; }
    [DllImport(LibX11)] private static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport(LibX11)] private static extern IntPtr XDefaultRootWindow(IntPtr display);
    [DllImport(LibX11)] private static extern IntPtr XStringToKeysym(string name);
    [DllImport(LibX11)] private static extern byte XKeysymToKeycode(IntPtr display, IntPtr keysym);
    [DllImport(LibX11)] private static extern int XGrabKey(IntPtr display, int keycode, uint modifiers, IntPtr grabWindow, bool ownerEvents, int pointerMode, int keyboardMode);
    [DllImport(LibX11)] private static extern int XUngrabKey(IntPtr display, int keycode, uint modifiers, IntPtr grabWindow);
    [DllImport(LibX11)] private static extern int XSync(IntPtr display, bool discard);
    [DllImport(LibX11)] private static extern int XFlush(IntPtr display);
    [DllImport(LibX11)] private static extern int XPending(IntPtr display);
    [DllImport(LibX11)] private static extern int XNextEvent(IntPtr display, IntPtr evt);
    [DllImport(LibX11)] private static extern IntPtr XSetErrorHandler(XErrorHandler handler);
    [DllImport(LibX11)] private static extern int XCloseDisplay(IntPtr display);

    private static XErrorHandler? _errorHandler;
    private static int _lastError;
    private static Action? _callback;

    private X11HotkeyRegistration(IntPtr display, IntPtr root, byte keyCode, uint modifiers, Action callback)
    {
        _display = display;
        _root = root;
        _keyCode = keyCode;
        _modifiers = modifiers;
        _callback = callback;
        _thread = new Thread(EventLoop) { IsBackground = true, Name = "AttoyX11Hotkey" };
        _thread.Start();
    }

    public static X11HotkeyRegistration? TryCreate(HotkeySpec spec, Action callback)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) return null;
        var display = XOpenDisplay(IntPtr.Zero);
        if (display == IntPtr.Zero) return null;
        var keysymName = spec.Key switch
        {
            "ENTER" or "RETURN" => "Return",
            "ESC" or "ESCAPE" => "Escape",
            "SPACE" => "space",
            "TAB" => "Tab",
            _ => spec.Key.Length == 1 ? spec.Key.ToLowerInvariant() : spec.Key.ToLowerInvariant(),
        };
        var keysym = XStringToKeysym(keysymName);
        if (keysym == IntPtr.Zero) { XCloseDisplay(display); return null; }
        var keycode = XKeysymToKeycode(display, keysym);
        if (keycode == 0) { XCloseDisplay(display); return null; }
        uint modifiers = 0;
        if (spec.Shift) modifiers |= 1;
        if (spec.Ctrl) modifiers |= 4;
        if (spec.Alt) modifiers |= 8;
        if (spec.Meta) modifiers |= 64;
        var root = XDefaultRootWindow(display);
        _errorHandler = (IntPtr _, ref XErrorEvent err) => { _lastError = err.errorCode; return 0; };
        XSetErrorHandler(_errorHandler);
        _lastError = 0;
        foreach (var extra in new uint[] { 0, 2, 16, 18 })
        {
            XGrabKey(display, keycode, modifiers | extra, root, true, 1, 1);
        }
        XSync(display, false);
        if (_lastError != 0)
        {
            XCloseDisplay(display);
            return null;
        }
        return new X11HotkeyRegistration(display, root, keycode, modifiers, callback);
    }

    private void EventLoop()
    {
        var buffer = Marshal.AllocHGlobal(256);
        try
        {
            while (!_stopping)
            {
                while (!_stopping && XPending(_display) > 0)
                {
                    XNextEvent(_display, buffer);
                    var type = Marshal.ReadInt32(buffer, 0);
                    if (type == 2)
                    {
                        try { _callback?.Invoke(); } catch (Exception) { }
                    }
                }
                Thread.Sleep(40);
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public override void Dispose()
    {
        _stopping = true;
        try { _thread.Join(500); } catch (Exception) { }
        try
        {
            foreach (var extra in new uint[] { 0, 2, 16, 18 })
                XUngrabKey(_display, _keyCode, _modifiers | extra, _root);
            XFlush(_display);
            XCloseDisplay(_display);
        }
        catch (Exception) { }
        _callback = null;
    }
}
