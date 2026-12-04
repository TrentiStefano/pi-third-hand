param([string]$Title, [switch]$TraceBorder)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -ReferencedAssemblies System.Windows.Forms, System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

public sealed class BackgroundFixture : Form
{
    protected override bool ShowWithoutActivation { get { return true; } }

    public static void Run(string title, bool traceBorder)
    {
        using (var target = new BackgroundFixture { Text = title, Bounds = new Rectangle(25, 45, 290, 164), StartPosition = FormStartPosition.Manual })
        using (var cover = new BackgroundFixture { Text = title + " cover", Bounds = target.Bounds, StartPosition = FormStartPosition.Manual, TopMost = true })
        using (var monitor = new Timer { Interval = 50 })
        {
            var editor = new TextBox { Text = "before", AccessibleName = "Example text", Bounds = new Rectangle(15, 15, 230, 25) };
            var button = new Button { Text = "Set sample", Bounds = new Rectangle(15, 45, 120, 25) };
            button.Click += delegate { editor.Text = "button was invoked"; };
            var delayed = new Button { Text = "Set later", Bounds = new Rectangle(150, 45, 100, 25) };
            delayed.Click += delegate {
                var timer = new Timer { Interval = 3300 };
                timer.Tick += delegate { timer.Dispose(); editor.Text = "delayed value"; };
                timer.Start();
            };
            var prompt = new Button { Text = "Open confirmation", Bounds = new Rectangle(15, 75, 120, 25) };
            prompt.Click += delegate {
                using (var dialog = new BackgroundFixture { Text = "Fixture confirmation", Size = new Size(280, 140), StartPosition = FormStartPosition.CenterParent })
                {
                    var nested = new Button { Text = "Open nested", Bounds = new Rectangle(15, 15, 120, 25) };
                    nested.Click += delegate { MessageBox.Show(dialog, "Nested prompt", "Fixture nested confirmation"); };
                    var finish = new Button { Text = "Finish confirmation", Bounds = new Rectangle(15, 50, 150, 25) };
                    finish.Click += delegate { dialog.Close(); };
                    dialog.Controls.Add(nested);
                    dialog.Controls.Add(finish);
                    dialog.ShowDialog(target);
                }
            };
            var picker = new Button { Text = "Open picker", Bounds = new Rectangle(150, 75, 100, 25) };
            picker.Click += delegate {
                using (var dialog = new OpenFileDialog { Title = "Fixture file picker", RestoreDirectory = true })
                    dialog.ShowDialog(target);
            };
            target.Controls.Add(editor);
            target.Controls.Add(button);
            target.Controls.Add(delayed);
            target.Controls.Add(prompt);
            target.Controls.Add(picker);
            target.Show();
            if (!traceBorder) cover.Show();
            Console.WriteLine("ready");
            if (traceBorder)
            {
                uint process;
                GetWindowThreadProcessId(target.Handle, out process);
                IntPtr last = IntPtr.Zero;
                monitor.Tick += delegate {
                    EnumWindows(delegate(IntPtr window, IntPtr data) {
                        if (!IsWindowVisible(window)) return true;
                        uint candidate;
                        GetWindowThreadProcessId(window, out candidate);
                        if (candidate != process) return true;
                        var border = GetWindow(window, 3);
                        // WinForms can leave invisible helper windows next to the overlay.
                        for (int attempt = 0; attempt < 30 && border != IntPtr.Zero && !IsWindowVisible(border); attempt++)
                            border = GetWindow(border, 3);
                        const int borderStyles = 0x080800A0; // No activate, layered, tool window, click-through.
                        if (border == IntPtr.Zero || !IsWindowVisible(border) || (GetWindowLong(border, -20) & borderStyles) != borderStyles)
                            return true;
                        var name = new StringBuilder(240);
                        GetWindowText(window, name, name.Capacity);
                        string caption = name.ToString();
                        if (caption != title && caption != "Fixture confirmation" &&
                            caption != "Fixture nested confirmation" && caption != "Fixture file picker") return true;
                        if (last == window) return false;
                        last = window;
                        Console.WriteLine("border: " + caption);
                        return false;
                    }, IntPtr.Zero);
                };
                monitor.Start();
            }
            Application.Run();
        }
    }

    delegate bool WindowCallback(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
}
'@
[BackgroundFixture]::Run($Title, $TraceBorder.IsPresent)
