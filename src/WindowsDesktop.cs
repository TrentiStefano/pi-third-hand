using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace BackgroundWindows
{
    public sealed class Window
    {
        public string handle, title, app, started;
        public uint pid, thread;
    }

    public sealed class Control
    {
        public string id, automationId, role, name, value;
        public bool enabled, visible;
        public int depth;
        public List<string> actions = new List<string>();
    }

    public sealed class ActionResult
    {
        public string message;
        public bool foregroundChanged, verified, uncertain, refused;
    }

    public sealed class ControlCheck
    {
        public string message;
        public bool matched;
        public int count;
        public Control control;
    }

    public sealed class CaptureResult
    {
        public string image;
        public int width, height, windowWidth, windowHeight;
    }

    public sealed class ActiveWindowChangedException : InvalidOperationException { }

    public sealed class Desktop
    {
        const int maxControls = 180, maxDepth = 16, maxWindows = 80;
        const int maxCaptureSide = 4096, imageSide = 1200;
        const uint renderFullContent = 2;
        const uint messageTimeoutMs = 800, setTextMessage = 0x000C, getTextMessage = 0x000D, clickMessage = 0x00F5;
        const int launchWindowTimeoutMs = 10000, launchPollMs = 100;
        const int observationPollMs = 100;
        const uint ownerWindow = 4;
        static readonly TreeWalker Walker = TreeWalker.ControlViewWalker;
        readonly IntPtr handle;
        readonly AutomationElement root;
        readonly Window identity;
        Window approved;

        Desktop(IntPtr handle, Window identity)
        {
            this.handle = handle;
            this.identity = identity;
            root = AutomationElement.FromHandle(handle);
        }

        public static Window[] List()
        {
            var windows = new List<Window>();
            Native.EnumWindows(delegate(IntPtr handle, IntPtr ignored) {
                if (windows.Count >= maxWindows) return false;
                if (!Native.IsWindowVisible(handle) || Native.IsIconic(handle)) return true;
                try
                {
                    var item = Identify(handle);
                    if (item.title.Length > 0) windows.Add(item);
                }
                catch (InvalidOperationException) { }
                catch (ArgumentException) { }
                catch (System.ComponentModel.Win32Exception) { }
                return true;
            }, IntPtr.Zero);
            return windows.ToArray();
        }

        static Window Identify(IntPtr handle)
        {
            uint owner;
            uint thread = Native.GetWindowThreadProcessId(handle, out owner);
            if (thread == 0) throw new InvalidOperationException("The selected window has closed.");
            var name = new StringBuilder(240);
            Native.GetWindowText(handle, name, name.Capacity);
            using (var process = Process.GetProcessById((int)owner))
            {
                return new Window {
                    handle = handle.ToInt64().ToString(CultureInfo.InvariantCulture), pid = owner, thread = thread,
                    started = process.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
                    app = process.ProcessName, title = name.ToString()
                };
            }
        }

        public static Desktop Open(string handle, uint pid, string started, uint thread)
        {
            var pointer = new IntPtr(long.Parse(handle, CultureInfo.InvariantCulture));
            return new Desktop(pointer, VerifyWindow(pointer, pid, started, thread));
        }

        public static Window Resolve(string handle, uint pid, string started, uint thread)
        {
            var pointer = new IntPtr(long.Parse(handle, CultureInfo.InvariantCulture));
            var root = VerifyWindow(pointer, pid, started, thread);
            var active = ActiveWindow(pointer, pid);
            if (active == IntPtr.Zero) return null;
            var target = active == pointer ? root : Identify(active);
            return target.pid == pid && target.started == started ? target : null;
        }

        internal static IntPtr ActiveWindow(IntPtr root, uint pid)
        {
            if (Native.IsWindowEnabled(root)) return root;
            var foreground = Native.GetForegroundWindow();
            IntPtr candidate = IntPtr.Zero;
            int count = 0;
            Native.EnumWindows(delegate(IntPtr window, IntPtr ignored) {
                if (!Native.IsWindowEnabled(window) || !Native.IsWindowVisible(window) || Native.IsIconic(window) ||
                    !IsModalDescendant(window, root, pid)) return true;
                candidate = window;
                count++;
                if (window != foreground) return true;
                count = 1;
                return false;
            }, IntPtr.Zero);
            return count == 1 ? candidate : IntPtr.Zero;
        }

        internal static bool IsModalDescendant(IntPtr window, IntPtr root, uint pid, HashSet<IntPtr> path = null)
        {
            for (int depth = 0; depth < maxDepth && window != IntPtr.Zero && window != root; depth++)
            {
                uint process;
                if (Native.GetWindowThreadProcessId(window, out process) == 0 || process != pid) return false;
                if (path != null) path.Add(window);
                window = Native.GetWindow(window, ownerWindow);
                if (window == IntPtr.Zero || Native.IsWindowEnabled(window) || !Native.IsWindowVisible(window)) return false;
                if (window == root)
                {
                    if (path != null) path.Add(root);
                    return true;
                }
            }
            return false;
        }

        public static Desktop OpenScoped(string handle, uint pid, string started, uint thread, Window target)
        {
            var desktop = Open(target.handle, target.pid, target.started, target.thread);
            desktop.approved = new Window { handle = handle, pid = pid, started = started, thread = thread };
            return desktop;
        }

        public void VerifyCurrent()
        {
            if (!IsCurrent()) throw new ActiveWindowChangedException();
        }

        public bool IsCurrent()
        {
            if (approved == null) return true;
            var target = TryResolveApproved();
            return target != null && target.handle == identity.handle && target.thread == identity.thread;
        }

        internal bool IsActiveWindow(IntPtr window)
        {
            if (approved == null || window == IntPtr.Zero) return false;
            var target = TryResolveApproved();
            return target != null && target.handle == window.ToInt64().ToString(CultureInfo.InvariantCulture);
        }

        Window TryResolveApproved()
        {
            try
            {
                return Resolve(approved.handle, approved.pid, approved.started, approved.thread);
            }
            catch (InvalidOperationException) { return null; }
            catch (ArgumentException) { return null; }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }

        static Window VerifyWindow(IntPtr pointer, uint pid, string started, uint thread)
        {
            var target = Identify(pointer);
            if (target.pid != pid || target.started != started || target.thread != thread)
                throw new InvalidOperationException("The approved window changed. Ask the user to select it again.");
            if (!Native.IsWindowVisible(pointer) || Native.IsIconic(pointer))
                throw new InvalidOperationException("The approved window must be visible and unminimized. Restore it manually to continue.");
            return target;
        }

        public static Window LaunchExecutable(string path, string digest)
        {
            using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha256 = SHA256.Create())
            {
                string actual = BitConverter.ToString(sha256.ComputeHash(file)).Replace("-", "");
                if (!string.Equals(actual, digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The executable changed after approval. Request launch again for the current build.");
                return Launch(path, false, true);
            }
        }

        public static Window Launch(string target, bool packaged, bool exactExecutable = false)
        {
            long since = DateTime.UtcNow.Ticks;
            uint pid;
            if (packaged)
            {
                var manager = (Native.AppActivation) new Native.AppActivationManager();
                try { manager.ActivateApplication(target, null, 0, out pid); }
                finally { Marshal.ReleaseComObject(manager); }
            }
            else
            {
                var request = new Native.ShellExecuteInfo {
                    Size = Marshal.SizeOf(typeof(Native.ShellExecuteInfo)), Mask = 0x40 | 0x400 | 0x100,
                    File = target, Directory = Path.GetDirectoryName(target), Show = 4
                };
                if (!Native.ShellExecuteEx(ref request) || request.Process == IntPtr.Zero)
                    throw new InvalidOperationException("Windows did not return a newly launched app process.");
                try { pid = Native.GetProcessId(request.Process); }
                finally { Native.CloseHandle(request.Process); }
            }
            if (pid == 0) throw new InvalidOperationException("Windows did not identify a launched app process.");
            var elapsed = Stopwatch.StartNew();
            while (elapsed.ElapsedMilliseconds < launchWindowTimeoutMs)
            {
                Window match = null;
                foreach (var window in List())
                {
                    if (window.pid != pid) continue;
                    if (long.Parse(window.started, CultureInfo.InvariantCulture) < since)
                        throw new InvalidOperationException("The app reused an existing process. Ask the user to attach its existing window.");
                    if (match != null) throw new InvalidOperationException("The app opened multiple windows. Ask the user to attach the intended window.");
                    match = window;
                }
                if (match != null)
                {
                    if (exactExecutable)
                    {
                        using (var process = Process.GetProcessById((int)pid))
                            if (!string.Equals(process.MainModule.FileName, target, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException("The launched window belongs to a different executable. Attach it manually if intended.");
                    }
                    return match;
                }
                Thread.Sleep(launchPollMs);
            }
            throw new InvalidOperationException("The app may be open, but Windows did not identify a new controllable window. Ask the user to attach it.");
        }

        IEnumerable<Tuple<AutomationElement, int>> Controls()
        {
            var pending = new Queue<Tuple<AutomationElement, int>>();
            pending.Enqueue(Tuple.Create(root, 0));
            int seen = 0;
            while (pending.Count > 0 && seen++ < maxControls)
            {
                var item = pending.Dequeue();
                var element = item.Item1;
                int depth = item.Item2;
                yield return item;
                if (depth >= maxDepth) continue;
                for (var child = Walker.GetFirstChild(element); child != null && pending.Count + seen < maxControls; child = Walker.GetNextSibling(child))
                    pending.Enqueue(Tuple.Create(child, depth + 1));
            }
        }

        static string Id(AutomationElement element)
        {
            int[] id = element.GetRuntimeId();
            return id == null || id.Length == 0 ? null : string.Join(".", id);
        }

        static T Pattern<T>(AutomationElement element, AutomationPattern pattern) where T : class
        {
            object value;
            return element.TryGetCurrentPattern(pattern, out value) ? value as T : null;
        }

        static string Short(string text, int limit)
        {
            return text == null || text.Length <= limit ? text : text.Substring(0, limit) + "…";
        }

        Control Describe(AutomationElement element, int depth)
        {
            var info = element.Current;
            var control = new Control {
                id = Id(element), role = info.ControlType.ProgrammaticName.Replace("ControlType.", ""),
                automationId = Short(info.AutomationId, 512), name = Short(info.Name, 512), depth = depth,
                enabled = info.IsEnabled, visible = !info.IsOffscreen
            };
            if (info.IsPassword || info.ProcessId != identity.pid) return control;
            var value = Pattern<ValuePattern>(element, ValuePattern.Pattern);
            var edit = NativeControl(info, "Edit", "RichEdit");
            if (value != null) control.value = Short(value.Current.Value, 500);
            else if (edit != IntPtr.Zero) control.value = Short(ReadNativeText(edit, 501), 500);
            if (!info.IsEnabled || info.IsOffscreen) return control;
            if (NativeControl(info, "Button") != IntPtr.Zero || Pattern<InvokePattern>(element, InvokePattern.Pattern) != null)
                control.actions.Add("invoke");
            if (value == null ? edit != IntPtr.Zero : !value.Current.IsReadOnly) control.actions.Add("set_text");
            if (Pattern<SelectionItemPattern>(element, SelectionItemPattern.Pattern) != null) control.actions.Add("select");
            if (Pattern<TogglePattern>(element, TogglePattern.Pattern) != null) control.actions.Add("toggle");
            var expand = Pattern<ExpandCollapsePattern>(element, ExpandCollapsePattern.Pattern);
            if (expand != null && expand.Current.ExpandCollapseState != ExpandCollapseState.LeafNode)
            {
                control.actions.Add("expand");
                control.actions.Add("collapse");
            }
            var scroll = Pattern<ScrollPattern>(element, ScrollPattern.Pattern);
            if (scroll != null && scroll.Current.VerticallyScrollable)
            {
                control.actions.Add("scroll_up");
                control.actions.Add("scroll_down");
            }
            return control;
        }

        IntPtr NativeControl(AutomationElement.AutomationElementInformation info, params string[] classes)
        {
            var child = new IntPtr(info.NativeWindowHandle);
            if (child == IntPtr.Zero || !Native.IsChild(handle, child)) return IntPtr.Zero;
            uint owner;
            if (Native.GetWindowThreadProcessId(child, out owner) == 0 || owner != identity.pid) return IntPtr.Zero;
            var type = new StringBuilder(160);
            Native.GetClassName(child, type, type.Capacity);
            var className = type.ToString();
            const string formsPrefix = "WindowsForms10.";
            if (className.StartsWith(formsPrefix, StringComparison.OrdinalIgnoreCase)) className = className.Substring(formsPrefix.Length);
            foreach (string prefix in classes)
            {
                if (className.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return child;
            }
            return IntPtr.Zero;
        }

        static string ReadNativeText(IntPtr edit, int limit)
        {
            var buffer = new StringBuilder(limit + 1);
            UIntPtr result;
            return Native.SendTextBuffer(edit, getTextMessage, new UIntPtr((uint)buffer.Capacity), buffer, 2, messageTimeoutMs, out result) == IntPtr.Zero
                ? null : buffer.ToString();
        }

        public Control[] Inspect()
        {
            var result = new List<Control>();
            foreach (var item in Controls())
            {
                try { result.Add(Describe(item.Item1, item.Item2)); }
                catch (ElementNotAvailableException) { }
            }
            return result.ToArray();
        }

        AutomationElementCollection FindControls(string automationId, string name, string role)
        {
            var conditions = new List<Condition> { Automation.ControlViewCondition, new PropertyCondition(AutomationElement.ProcessIdProperty, (int)identity.pid) };
            if (!string.IsNullOrEmpty(automationId)) conditions.Add(new PropertyCondition(AutomationElement.AutomationIdProperty, automationId));
            if (!string.IsNullOrEmpty(name)) conditions.Add(new PropertyCondition(AutomationElement.NameProperty, name));
            if (!string.IsNullOrEmpty(role))
            {
                var field = typeof(ControlType).GetField(role, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                var type = field != null ? field.GetValue(null) as ControlType : null;
                if (type == null) throw new InvalidOperationException("Use an exact role from an inspection, such as Button or Edit.");
                conditions.Add(new PropertyCondition(AutomationElement.ControlTypeProperty, type));
            }
            if (conditions.Count == 2) throw new InvalidOperationException("Provide a control selector.");
            return root.FindAll(TreeScope.Subtree, new AndCondition(conditions.ToArray()));
        }

        public ControlCheck Check(string automationId, string name, string role, string expect, string value, int timeoutMs)
        {
            if (timeoutMs < 0 || timeoutMs > 10000) throw new InvalidOperationException("Invalid control wait timeout.");
            var elapsed = Stopwatch.StartNew();
            ControlCheck result;
            do
            {
                VerifyCurrent();
                try
                {
                    result = CheckOnce(automationId, name, role, expect, value);
                    VerifyCurrent();
                    if (result.matched || result.count > 1) return result;
                }
                catch (ElementNotAvailableException)
                {
                    VerifyCurrent();
                    if (!Native.IsWindowVisible(handle)) throw;
                    result = new ControlCheck { message = "The control changed while it was being observed." };
                }
                var remaining = timeoutMs - elapsed.ElapsedMilliseconds;
                if (remaining <= 0) break;
                Thread.Sleep((int)Math.Min(observationPollMs, remaining));
            } while (true);
            if (timeoutMs > 0) result.message = "Timed out waiting for the control. " + result.message;
            return result;
        }

        ControlCheck CheckOnce(string automationId, string name, string role, string expect, string value)
        {
            var matches = FindControls(automationId, name, role);
            VerifyCurrent();
            VerifyWindow(handle, identity.pid, identity.started, identity.thread);
            var result = new ControlCheck { count = matches.Count };
            if (matches.Count > 1)
            {
                result.message = "The selector matched multiple controls. Add another selector field.";
                return result;
            }
            if (matches.Count == 0)
            {
                result.matched = expect == "absent";
                result.message = result.matched ? "The control is absent." : "The selector matched no controls.";
                return result;
            }
            var element = matches[0];
            result.control = Describe(element, 0);
            switch (expect)
            {
                case "present": result.matched = true; break;
                case "absent": break;
                case "enabled": result.matched = result.control.enabled; break;
                case "disabled": result.matched = !result.control.enabled; break;
                case "visible": result.matched = result.control.visible; break;
                case "hidden": result.matched = !result.control.visible; break;
                case "value":
                    var info = element.Current;
                    if (info.IsPassword) break;
                    var pattern = Pattern<ValuePattern>(element, ValuePattern.Pattern);
                    var edit = NativeControl(info, "Edit", "RichEdit");
                    string actual = pattern != null ? pattern.Current.Value : edit != IntPtr.Zero ? ReadNativeText(edit, 8193) : null;
                    result.matched = actual != null && actual == value;
                    break;
                default: throw new InvalidOperationException("Unknown control expectation.");
            }
            result.message = result.matched ? "The control satisfied the expectation." : "The control did not satisfy the expectation.";
            return result;
        }

        public static void UsePhysicalPixels()
        {
            Native.SetThreadDpiAwarenessContext(new IntPtr(-4));
        }

        public CaptureResult Capture()
        {
            Native.Rect rect;
            if (!Native.GetWindowRect(handle, out rect)) throw new InvalidOperationException("The approved window is no longer available.");
            int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0 || width > maxCaptureSide || height > maxCaptureSide)
                throw new InvalidOperationException("The approved window is outside the supported screenshot size.");
            using (var bitmap = new Bitmap(width, height))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    var dc = graphics.GetHdc();
                    try
                    {
                        if (!Native.PrintWindow(handle, dc, renderFullContent))
                            throw new InvalidOperationException("The approved window did not provide a background screenshot.");
                    }
                    finally { graphics.ReleaseHdc(dc); }
                }
                double scale = Math.Min(1, (double)imageSide / Math.Max(width, height));
                using (var resized = new Bitmap(bitmap, Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale))))
                using (var stream = new MemoryStream())
                {
                    resized.Save(stream, ImageFormat.Png);
                    return new CaptureResult {
                        image = Convert.ToBase64String(stream.ToArray()), width = resized.Width, height = resized.Height,
                        windowWidth = width, windowHeight = height
                    };
                }
            }
        }

        public ActionResult Act(string id, string action, string value)
        {
            AutomationElement target = null;
            foreach (var item in Controls())
            {
                if (Id(item.Item1) != id) continue;
                if (target != null) throw new InvalidOperationException("The control reference is ambiguous. Inspect the window again.");
                target = item.Item1;
            }
            return ActOn(target, action, value);
        }

        public ActionResult ActBySelector(string automationId, string name, string role, string action, string value)
        {
            var matches = FindControls(automationId, name, role);
            if (matches.Count > 1) return new ActionResult { refused = true, message = "The selector matched multiple controls. Add another selector field." };
            return ActOn(matches.Count == 1 ? matches[0] : null, action, value);
        }

        ActionResult ActOn(AutomationElement target, string action, string value)
        {
            if (target == null || !Describe(target, 0).actions.Contains(action))
                return new ActionResult { refused = true, message = "The approved control changed or does not support this background action. Inspect the window again." };

            var result = new ActionResult { message = "The background action was delivered. Inspect the window to verify its effect." };
            var approvedHandle = approved == null ? IntPtr.Zero : new IntPtr(long.Parse(approved.handle, CultureInfo.InvariantCulture));
            using (var foreground = new ForegroundMonitor(identity.pid, approvedHandle, handle))
            {
                VerifyCurrent();
                try { Execute(target, action, value, result); }
                catch (Exception)
                {
                    result.uncertain = true;
                    result.message = "Windows could not confirm the background action. Inspect the window before repeating it.";
                }
                result.foregroundChanged = foreground.Changed();
            }
            if (result.foregroundChanged)
                result.message = "Foreground changed during the action. Approval was revoked. Observe the target before repeating an action.";
            return result;
        }

        void Execute(AutomationElement target, string action, string value, ActionResult result)
        {
            switch (action)
            {
                case "invoke":
                    var button = NativeControl(target.Current, "Button");
                    if (button == IntPtr.Zero) Pattern<InvokePattern>(target, InvokePattern.Pattern).Invoke();
                    else if (!Native.PostMessage(button, clickMessage, IntPtr.Zero, IntPtr.Zero))
                        throw new InvalidOperationException("Windows could not dispatch the button action.");
                    return;
                case "set_text":
                    var edit = NativeControl(target.Current, "Edit", "RichEdit");
                    if (edit != IntPtr.Zero)
                    {
                        UIntPtr delivered;
                        if (Native.SendText(edit, setTextMessage, UIntPtr.Zero, value, 2, messageTimeoutMs, out delivered) == IntPtr.Zero)
                            throw new InvalidOperationException("Windows could not verify text delivery.");
                        result.verified = ReadNativeText(edit, value.Length + 1) == value;
                    }
                    else
                    {
                        var editor = Pattern<ValuePattern>(target, ValuePattern.Pattern);
                        editor.SetValue(value);
                        result.verified = editor.Current.Value == value;
                    }
                    result.message = result.verified ? "Text replacement verified by read-back." : "Text replacement was delivered but could not be verified. Inspect before retrying.";
                    return;
                case "select": Pattern<SelectionItemPattern>(target, SelectionItemPattern.Pattern).Select(); return;
                case "toggle": Pattern<TogglePattern>(target, TogglePattern.Pattern).Toggle(); return;
                case "expand": Pattern<ExpandCollapsePattern>(target, ExpandCollapsePattern.Pattern).Expand(); return;
                case "collapse": Pattern<ExpandCollapsePattern>(target, ExpandCollapsePattern.Pattern).Collapse(); return;
                case "scroll_up": Pattern<ScrollPattern>(target, ScrollPattern.Pattern).Scroll(ScrollAmount.NoAmount, ScrollAmount.SmallDecrement); return;
                case "scroll_down": Pattern<ScrollPattern>(target, ScrollPattern.Pattern).Scroll(ScrollAmount.NoAmount, ScrollAmount.SmallIncrement); return;
                default: throw new InvalidOperationException("Unsupported background action.");
            }
        }
    }

    sealed class ForegroundMonitor : IDisposable
    {
        const uint foregroundEvent = 3, quitMessage = 0x0012;
        const int eventDrainMs = 80, hookStartupMs = 1000;
        readonly IntPtr initialWindow = Native.GetForegroundWindow();
        readonly Native.WinEventCallback callback;
        readonly uint targetProcess;
        readonly IntPtr approved;
        readonly HashSet<IntPtr> allowedFocus;
        readonly ManualResetEventSlim ready = new ManualResetEventSlim();
        readonly Thread thread;
        volatile bool changed;
        IntPtr hook;
        uint threadId;

        public ForegroundMonitor(uint targetProcess, IntPtr approved, IntPtr target)
        {
            this.targetProcess = targetProcess;
            this.approved = approved;
            // After a dialog closes, its owners can receive focus as Windows re-enables them.
            var path = new HashSet<IntPtr>();
            if (Desktop.IsModalDescendant(target, approved, targetProcess, path)) allowedFocus = path;
            callback = delegate(IntPtr eventHook, uint type, IntPtr window, int obj, int child, uint sourceThread, uint time) {
                if (TargetTookFocus(window)) changed = true;
            };
            thread = new Thread(Watch) { IsBackground = true };
            thread.Start();
            if (!ready.Wait(hookStartupMs) || hook == IntPtr.Zero)
                throw new InvalidOperationException("Windows could not monitor foreground changes. No input was sent.");
        }

        void Watch()
        {
            Native.Message message;
            threadId = Native.GetCurrentThreadId();
            Native.PeekMessage(out message, IntPtr.Zero, 0, 0, 0);
            hook = Native.SetWinEventHook(foregroundEvent, foregroundEvent, IntPtr.Zero, callback, 0, 0, 0);
            ready.Set();
            if (hook == IntPtr.Zero) return;
            try { while (Native.GetMessage(out message, IntPtr.Zero, 0, 0) > 0) { } }
            finally { Native.UnhookWinEvent(hook); }
        }

        public bool Changed()
        {
            Thread.Sleep(eventDrainMs);
            return changed || TargetTookFocus(Native.GetForegroundWindow());
        }

        bool TargetTookFocus(IntPtr window)
        {
            if (window == IntPtr.Zero || window == initialWindow) return false;
            uint owner;
            Native.GetWindowThreadProcessId(window, out owner);
            return owner == targetProcess &&
                (allowedFocus == null || !allowedFocus.Contains(window)) &&
                !Desktop.IsModalDescendant(window, approved, targetProcess);
        }

        public void Dispose()
        {
            Native.PostThreadMessage(threadId, quitMessage, UIntPtr.Zero, IntPtr.Zero);
            thread.Join(hookStartupMs);
            ready.Dispose();
        }
    }

    static class Native
    {
        [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] internal struct Message { public IntPtr Window; public uint Id; public UIntPtr WParam; public IntPtr LParam; public uint Time; public int X, Y; public uint Private; }
        internal delegate bool EnumCallback(IntPtr window, IntPtr data);
        internal delegate void WinEventCallback(IntPtr hook, uint type, IntPtr window, int obj, int child, uint thread, uint time);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] internal struct ShellExecuteInfo
        {
            public int Size;
            public uint Mask;
            public IntPtr Window;
            public string Verb, File, Parameters, Directory;
            public int Show;
            public IntPtr Instance, IdList;
            public string ClassName;
            public IntPtr ClassKey;
            public uint HotKey;
            public IntPtr Icon, Process;
        }
        [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")] internal class AppActivationManager { }
        [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] internal interface AppActivation
        {
            void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string app, [MarshalAs(UnmanagedType.LPWStr)] string args, uint options, out uint pid);
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] internal static extern bool ShellExecuteEx(ref ShellExecuteInfo request);
        [DllImport("kernel32.dll")] internal static extern uint GetProcessId(IntPtr process);
        [DllImport("kernel32.dll")] internal static extern bool CloseHandle(IntPtr handle);
        [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumCallback callback, IntPtr data);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll")] internal static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
        [DllImport("user32.dll")] internal static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)] internal static extern IntPtr SendText(IntPtr window, uint message, UIntPtr w, string text, uint flags, uint timeout, out UIntPtr result);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)] internal static extern IntPtr SendTextBuffer(IntPtr window, uint message, UIntPtr w, StringBuilder text, uint flags, uint timeout, out UIntPtr result);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] internal static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] internal static extern bool PeekMessage(out Message message, IntPtr window, uint min, uint max, uint remove);
        [DllImport("user32.dll")] internal static extern int GetMessage(out Message message, IntPtr window, uint min, uint max);
        [DllImport("user32.dll")] internal static extern bool PostThreadMessage(uint thread, uint message, UIntPtr w, IntPtr l);
        [DllImport("user32.dll")] internal static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventCallback callback, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] internal static extern bool UnhookWinEvent(IntPtr hook);
    }
}
