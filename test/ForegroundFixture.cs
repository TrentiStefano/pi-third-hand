using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace BackgroundWindows
{
    public static class ForegroundFixture
    {
        public static void Verify()
        {
            Desktop.UsePhysicalPixels();
            string title = "Pi Third Hand WPF foreground fixture " + System.Diagnostics.Process.GetCurrentProcess().Id;
            var application = new Application();
            var target = new System.Windows.Window { Title = title, Width = 320, Height = 220, Left = 25, Top = 60 };
            var previous = new System.Windows.Window { Title = title + " previous", Width = 240, Height = 110, Left = 380, Top = 60 };
            var editor = new TextBox { Height = 30 };
            AutomationProperties.SetAutomationId(editor, "fixture-editor");
            var gestures = new Border { Background = Brushes.Teal, Height = 100 };
            bool dragging = false, dragged = false;
            gestures.MouseLeftButtonDown += delegate { dragging = true; };
            gestures.MouseMove += delegate { if (dragging) dragged = true; };
            gestures.MouseLeftButtonUp += delegate { dragging = false; };
            var content = new StackPanel();
            content.Children.Add(editor);
            content.Children.Add(gestures);
            target.Content = content;
            target.Activated += delegate { Keyboard.Focus(editor); };
            target.Show();
            previous.Show();
            previous.Activate();
            var prior = new WindowInteropHelper(previous).Handle;
            Exception failure = null;
            var waiting = System.Diagnostics.Stopwatch.StartNew();
            var waitForForeground = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            waitForForeground.Tick += delegate {
                if (Native.GetForegroundWindow() != prior)
                {
                    if (waiting.Elapsed < TimeSpan.FromSeconds(55)) return;
                    failure = new InvalidOperationException("The disposable WPF window could not get foreground focus.");
                    waitForForeground.Stop();
                    application.Shutdown();
                    return;
                }
                waitForForeground.Stop();
                var tester = new Thread(delegate() {
                    try
                    {
                        Desktop.UsePhysicalPixels();
                        if (Native.GetForegroundWindow() != prior) throw new InvalidOperationException("The disposable WPF window could not get foreground focus.");
                        var window = Array.Find(Desktop.List(), delegate(Window item) { return item.title == title; });
                        if (window == null) throw new InvalidOperationException("The WPF target window is missing.");
                        var desktop = Desktop.OpenScoped(window.handle, window.pid, window.started, window.thread, window);
                        var sample = "WPF foreground text caf\u00e9";
                        var text = ForegroundGesture.Run(window.handle, "text", sample, 0, 0, 0, 0, 0, 0, 0, 0, 0, null, desktop);
                        if (!text.delivered || !text.restored || Native.GetForegroundWindow() != prior) throw new InvalidOperationException(text.message);
                        application.Dispatcher.Invoke(new Action(delegate {
                            if (editor.Text != sample) throw new InvalidOperationException("The WPF text box did not receive the foreground text.");
                        }));
                        var assertion = desktop.Check("fixture-editor", null, "Edit", "value", sample, 0);
                        if (!assertion.matched) throw new InvalidOperationException(assertion.message);
                        var capture = desktop.Capture();
                        Pointer previousPointer, returnedPointer;
                        if (!GetCursorPos(out previousPointer)) throw new InvalidOperationException("The fixture could not read the initial pointer position.");
                        var drag = ForegroundGesture.Run(window.handle, "drag", null, capture.width / 4, capture.height / 2,
                            capture.width * 3 / 4, capture.height / 2, 0, capture.width, capture.height, capture.windowWidth, capture.windowHeight, null, desktop);
                        if (!drag.delivered || !drag.restored || Native.GetForegroundWindow() != prior) throw new InvalidOperationException(drag.message);
                        if (!GetCursorPos(out returnedPointer) || returnedPointer.X != previousPointer.X || returnedPointer.Y != previousPointer.Y)
                            throw new InvalidOperationException("The drag did not restore the pointer position.");
                        application.Dispatcher.Invoke(new Action(delegate {
                            if (!dragged) throw new InvalidOperationException("The WPF control did not receive the drag.");
                        }));
                    }
                    catch (Exception error) { failure = error; }
                    finally { application.Dispatcher.BeginInvoke(new Action(delegate { application.Shutdown(); })); }
                });
                tester.IsBackground = true;
                tester.Start();
            };
            waitForForeground.Start();
            application.Run();
            if (failure != null) throw failure;
            Console.WriteLine("WPF foreground text, drag, focus restoration, and pointer restoration passed.");
        }

        [StructLayout(LayoutKind.Sequential)] struct Pointer { public int X, Y; }
        [DllImport("user32.dll")] static extern bool GetCursorPos(out Pointer pointer);
    }
}
