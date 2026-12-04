using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace BackgroundWindows
{
    public sealed class ForegroundResult
    {
        public string message;
        public bool delivered, restored;
    }

    public static class ForegroundGesture
    {
        const uint mouse = 0, keyboard = 1, move = 0x0001, leftDown = 0x0002, leftUp = 0x0004;
        const uint rightDown = 0x0008, rightUp = 0x0010, wheel = 0x0800, noCoalesce = 0x2000, virtualDesktop = 0x4000, absolute = 0x8000;
        const uint keyUp = 0x0002, unicode = 0x0004;
        const int focusPollMs = 15, focusPollCount = 12, inputSettleMs = 60, dragSegments = 12;
        static readonly Dictionary<string, ushort> keys = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase) {
            { "Ctrl", 0x11 }, { "Alt", 0x12 }, { "Shift", 0x10 }, { "Enter", 0x0d }, { "Escape", 0x1b },
            { "Tab", 0x09 }, { "Space", 0x20 }, { "Backspace", 0x08 }, { "Delete", 0x2e }, { "Insert", 0x2d },
            { "Home", 0x24 }, { "End", 0x23 }, { "PageUp", 0x21 }, { "PageDown", 0x22 },
            { "Left", 0x25 }, { "Up", 0x26 }, { "Right", 0x27 }, { "Down", 0x28 }
        };

        public static ForegroundResult Run(string handle, string gesture, string value, int x, int y, int toX, int toY,
            int amount, int width, int height, int windowWidth, int windowHeight, string cancelPath, Desktop scope = null)
        {
            var target = new IntPtr(long.Parse(handle, CultureInfo.InvariantCulture));
            var previous = Native.GetForegroundWindow();
            var outcome = new ForegroundResult { restored = true };
            Point original;
            if (!GetCursorPos(out original)) throw new InvalidOperationException("Windows could not read the pointer position.");
            bool pointer = gesture != "key" && gesture != "text", attemptedInput = false;
            Point last = original;
            using (var activity = new UserActivity())
            {
                try
                {
                    EnsureRunning(cancelPath);
                    EnsureInputIdle();
                    EnsureCurrent(scope);
                    if (previous != target)
                    {
                        SetForegroundWindow(target);
                        if (!WaitForFocus(target))
                            throw new InvalidOperationException("Windows kept the approved window in the background. No input was sent. Bring it forward manually to try again.");
                    }
                    EnsureRunning(cancelPath);
                    Input[] input;
                    if (pointer)
                        input = PointerInputs(target, gesture, x, y, toX, toY, amount, width, height, windowWidth, windowHeight, out last);
                    else
                        input = KeyboardInputs(gesture, value);
                    EnsureRunning(cancelPath);
                    if (activity.Intervened || Native.GetForegroundWindow() != target) throw new InvalidOperationException("You took control or focus moved away. No input was sent.");
                    EnsureInputIdle();
                    EnsureCurrent(scope);

                    uint sent = SendInput((uint)input.Length, input, Marshal.SizeOf(typeof(Input)));
                    attemptedInput = sent != 0;
                    if (sent != input.Length)
                    {
                        ReleasePartialInput(input, (int)sent);
                        outcome.message = sent == 0 ? "Windows refused the foreground gesture. No input was delivered."
                            : "Windows accepted only part of the foreground gesture. Inspect the window before repeating it.";
                    }
                    else
                    {
                        outcome.delivered = true;
                        outcome.message = "Windows accepted the foreground gesture. Inspect the window to verify its effect.";
                    }
                    Thread.Sleep(inputSettleMs);
                }
                catch (InvalidOperationException error) { outcome.message = error.Message; }
                finally
                {
                    var current = Native.GetForegroundWindow();
                    bool targetOwnsFocus = current == target || (current != IntPtr.Zero && GetAncestor(current, 3) == target) ||
                        (scope != null && scope.IsActiveWindow(current));
                    bool newInput = activity.Intervened;
                    if (attemptedInput && pointer && !newInput && targetOwnsFocus)
                    {
                        Point currentPointer;
                        if (GetCursorPos(out currentPointer) && Math.Abs(currentPointer.X - last.X) <= 2 && Math.Abs(currentPointer.Y - last.Y) <= 2)
                            SetCursorPos(original.X, original.Y);
                    }
                    if (previous != target && targetOwnsFocus)
                    {
                        outcome.restored = !newInput && previous != IntPtr.Zero && Native.IsWindowVisible(previous) && !Native.IsIconic(previous);
                        if (outcome.restored)
                        {
                            SetForegroundWindow(previous);
                            outcome.restored = WaitForFocus(previous);
                        }
                        if (!outcome.restored) outcome.message += " Pi Third Hand could not safely return focus to the previous window.";
                    }
                }
            }
            return outcome;
        }

        static void EnsureRunning(string cancelPath)
        {
            if (!string.IsNullOrEmpty(cancelPath) && File.Exists(cancelPath))
                throw new InvalidOperationException("Foreground input was cancelled before delivery.");
        }

        static void EnsureCurrent(Desktop scope)
        {
            if (scope != null && !scope.IsCurrent())
                throw new InvalidOperationException("The active window changed. No input was sent. Inspect it before retrying.");
        }

        static void EnsureInputIdle()
        {
            foreach (int userControl in new[] { 1, 2, 4, 0x10, 0x11, 0x12, 0x5b, 0x5c })
                if ((GetAsyncKeyState(userControl) & 0x8000) != 0)
                    throw new InvalidOperationException("Release the mouse buttons or modifier keys before borrowing focus. No input was sent.");
        }

        static bool WaitForFocus(IntPtr target)
        {
            for (int attempt = 0; attempt < focusPollCount; attempt++)
            {
                if (Native.GetForegroundWindow() == target) return true;
                Thread.Sleep(focusPollMs);
            }
            return Native.GetForegroundWindow() == target;
        }

        static Input[] PointerInputs(IntPtr target, string gesture, int x, int y, int toX, int toY, int amount,
            int width, int height, int windowWidth, int windowHeight, out Point last)
        {
            Native.Rect rect;
            if (!Native.GetWindowRect(target, out rect) || rect.Right - rect.Left != windowWidth || rect.Bottom - rect.Top != windowHeight)
                throw new InvalidOperationException("The approved window changed size. Capture it again before pointing at it.");
            last = CapturePoint(rect, x, y, width, height, windowWidth, windowHeight);
            RequireTargetAt(target, last);
            var input = new List<Input> { Move(last) };
            switch (gesture)
            {
                case "click": input.Add(Mouse(leftDown)); input.Add(Mouse(leftUp)); break;
                case "double_click":
                    input.Add(Mouse(leftDown)); input.Add(Mouse(leftUp));
                    input.Add(Mouse(leftDown)); input.Add(Mouse(leftUp)); break;
                case "right_click": input.Add(Mouse(rightDown)); input.Add(Mouse(rightUp)); break;
                case "scroll":
                    if (amount < -5 || amount > 5 || amount == 0) throw new InvalidOperationException("Invalid scroll amount.");
                    input.Add(Mouse(wheel, unchecked((uint)(amount * 120)))); break;
                case "drag":
                    var end = CapturePoint(rect, toX, toY, width, height, windowWidth, windowHeight);
                    input.Add(Mouse(leftDown));
                    for (int step = 1; step <= dragSegments; step++)
                    {
                        var point = new Point { X = last.X + (end.X - last.X) * step / dragSegments, Y = last.Y + (end.Y - last.Y) * step / dragSegments };
                        RequireTargetAt(target, point);
                        input.Add(Move(point));
                    }
                    last = end;
                    input.Add(Mouse(leftUp));
                    break;
                default: throw new InvalidOperationException("Unsupported foreground gesture.");
            }
            return input.ToArray();
        }

        static Point CapturePoint(Native.Rect rect, int x, int y, int width, int height, int windowWidth, int windowHeight)
        {
            if (width <= 0 || height <= 0 || x < 0 || y < 0 || x >= width || y >= height)
                throw new InvalidOperationException("A gesture point is outside the window capture.");
            return new Point { X = rect.Left + (int)((x + 0.5) * windowWidth / width), Y = rect.Top + (int)((y + 0.5) * windowHeight / height) };
        }

        static void RequireTargetAt(IntPtr target, Point point)
        {
            var hit = WindowFromPoint(point);
            if (hit != target && !Native.IsChild(target, hit))
                throw new InvalidOperationException("A gesture point is covered by another window. No pointer input was sent.");
        }

        static Input Move(Point point)
        {
            int left = GetSystemMetrics(76), top = GetSystemMetrics(77), width = GetSystemMetrics(78), height = GetSystemMetrics(79);
            if (width < 2 || height < 2 || point.X < left || point.Y < top || point.X >= left + width || point.Y >= top + height)
                throw new InvalidOperationException("The gesture is outside the visible desktop.");
            return Mouse(move | noCoalesce | absolute | virtualDesktop, 0,
                (int)Math.Ceiling((point.X - left) * 65536.0 / width), (int)Math.Ceiling((point.Y - top) * 65536.0 / height));
        }

        static Input Mouse(uint flags, uint data = 0, int x = 0, int y = 0)
        {
            return new Input { Type = mouse, Data = new InputData { Mouse = new MouseInput { X = x, Y = y, Flags = flags, Data = data } } };
        }

        static Input Key(ushort code, ushort scan, uint flags)
        {
            return new Input { Type = keyboard, Data = new InputData { Key = new KeyInput { Code = code, Scan = scan, Flags = flags } } };
        }

        static Input[] KeyboardInputs(string gesture, string value)
        {
            var input = new List<Input>();
            if (string.IsNullOrEmpty(value)) throw new InvalidOperationException("The foreground keyboard action requires a value.");
            if (gesture == "text")
            {
                if (value.Length > 1024 || value.IndexOfAny(new[] { '\0', '\r', '\n', '\t' }) >= 0)
                    throw new InvalidOperationException("Provide up to 1024 characters of single-line text.");
                foreach (char character in value)
                {
                    input.Add(Key(0, character, unicode));
                    input.Add(Key(0, character, unicode | keyUp));
                }
            }
            else
            {
                var chord = value.Split('+');
                if (chord.Length > 4) throw new InvalidOperationException("Provide one in-app shortcut.");
                var pressed = new List<ushort>();
                foreach (string part in chord) pressed.Add(KeyCode(part));
                ushort last = pressed[pressed.Count - 1];
                if ((last == 0x09 || last == 0x1b) && (pressed.Contains(0x11) || pressed.Contains(0x12)))
                    throw new InvalidOperationException("That shortcut can leave the approved window.");
                if (new HashSet<ushort>(pressed).Count != pressed.Count) throw new InvalidOperationException("The shortcut repeats a key.");
                foreach (ushort code in pressed) input.Add(Key(code, 0, KeyFlags(code)));
                pressed.Reverse();
                foreach (ushort code in pressed) input.Add(Key(code, 0, KeyFlags(code) | keyUp));
            }
            return input.ToArray();
        }

        static uint KeyFlags(ushort code)
        {
            return (code >= 0x21 && code <= 0x28) || code == 0x2d || code == 0x2e ? 0x0001U : 0;
        }

        static ushort KeyCode(string part)
        {
            ushort code;
            if (keys.TryGetValue(part, out code)) return code;
            if (part.Length == 1)
            {
                char character = char.ToUpperInvariant(part[0]);
                if ((character >= 'A' && character <= 'Z') || (character >= '0' && character <= '9')) return character;
            }
            int function;
            if (part.Length >= 2 && char.ToUpperInvariant(part[0]) == 'F' && int.TryParse(part.Substring(1), out function) && function >= 1 && function <= 12)
                return (ushort)(0x6f + function);
            throw new InvalidOperationException("Unsupported key in the foreground shortcut.");
        }

        static void ReleasePartialInput(Input[] events, int sent)
        {
            if (sent <= 0) return;
            var held = new Dictionary<uint, Input>();
            for (int index = 0; index < sent; index++)
            {
                Input input = events[index];
                if (input.Type == keyboard)
                {
                    var key = input.Data.Key;
                    uint id = ((uint)key.Scan << 16) | key.Code;
                    if ((key.Flags & keyUp) == 0) held[id] = Key(key.Code, key.Scan, key.Flags | keyUp);
                    else held.Remove(id);
                }
                else
                {
                    switch (input.Data.Mouse.Flags)
                    {
                        case leftDown: held[0xffffffff] = Mouse(leftUp); break;
                        case leftUp: held.Remove(0xffffffff); break;
                        case rightDown: held[0xfffffffe] = Mouse(rightUp); break;
                        case rightUp: held.Remove(0xfffffffe); break;
                    }
                }
            }
            if (held.Count == 0) return;
            var releases = new List<Input>(held.Values).ToArray();
            SendInput((uint)releases.Length, releases, Marshal.SizeOf(typeof(Input)));
        }

        sealed class UserActivity : IDisposable
        {
            const int startTimeoutMs = 1000;
            const uint quitMessage = 0x0012;
            readonly Callback keyboardHook, mouseHook;
            readonly ManualResetEventSlim ready = new ManualResetEventSlim();
            readonly Thread thread;
            uint threadId;
            IntPtr keyboardHandle, mouseHandle;
            public volatile bool Intervened;

            public UserActivity()
            {
                // Inspect only the injected flag. No key, button, or pointer data is collected.
                keyboardHook = (code, w, l) => Observe(code, w, l, 8, 0x10);
                mouseHook = (code, w, l) => Observe(code, w, l, 12, 0x01);
                thread = new Thread(Watch) { IsBackground = true };
                thread.Start();
                if (!ready.Wait(startTimeoutMs) || keyboardHandle == IntPtr.Zero || mouseHandle == IntPtr.Zero)
                {
                    Dispose();
                    throw new InvalidOperationException("Windows could not detect user input during a foreground gesture. No input was sent.");
                }
            }

            IntPtr Observe(int code, IntPtr w, IntPtr l, int flagsOffset, int injectedFlag)
            {
                if (code == 0 && (Marshal.ReadInt32(l, flagsOffset) & injectedFlag) == 0) Intervened = true;
                return CallNextHookEx(IntPtr.Zero, code, w, l);
            }

            void Watch()
            {
                Native.Message message;
                threadId = Native.GetCurrentThreadId();
                Native.PeekMessage(out message, IntPtr.Zero, 0, 0, 0);
                var module = GetModuleHandle(null);
                keyboardHandle = SetWindowsHookEx(13, keyboardHook, module, 0);
                mouseHandle = SetWindowsHookEx(14, mouseHook, module, 0);
                ready.Set();
                try
                {
                    if (keyboardHandle != IntPtr.Zero && mouseHandle != IntPtr.Zero)
                        while (Native.GetMessage(out message, IntPtr.Zero, 0, 0) > 0) { }
                }
                finally
                {
                    if (keyboardHandle != IntPtr.Zero) UnhookWindowsHookEx(keyboardHandle);
                    if (mouseHandle != IntPtr.Zero) UnhookWindowsHookEx(mouseHandle);
                }
            }

            public void Dispose()
            {
                if (threadId != 0) Native.PostThreadMessage(threadId, quitMessage, UIntPtr.Zero, IntPtr.Zero);
                if (thread.Join(startTimeoutMs)) ready.Dispose();
            }

            delegate IntPtr Callback(int code, IntPtr w, IntPtr l);
            [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int type, Callback callback, IntPtr module, uint thread);
            [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr handle, int code, IntPtr w, IntPtr l);
            [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr handle);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        }

        [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct MouseInput { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)] struct KeyInput { public ushort Code, Scan; public uint Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Explicit)] struct InputData
        {
            [FieldOffset(0)] public MouseInput Mouse;
            [FieldOffset(0)] public KeyInput Key;
        }
        [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public InputData Data; }
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern uint SendInput(uint count, Input[] input, int size);
    }
}
