using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace Orbit.P007.FocusProbe;

internal static class NativeWin32
{
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_NOREPEAT = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);
}

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        string mode = "foreground-target";
        string statusFile = Path.Combine(Path.GetTempPath(), "orbit_p007_probe.json");
        int x = 600;
        int y = 4;
        int w = 440;
        int h = 240;
        int holdMs = 15000;
        uint hotkeyMods = NativeWin32.MOD_CONTROL | NativeWin32.MOD_ALT;
        uint hotkeyVk = 0x4F; // 'O'

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--mode" when i + 1 < args.Length:
                    mode = args[++i];
                    break;
                case "--status-file" when i + 1 < args.Length:
                    statusFile = args[++i];
                    break;
                case "--x" when i + 1 < args.Length && int.TryParse(args[++i], out int px):
                    x = px;
                    break;
                case "--y" when i + 1 < args.Length && int.TryParse(args[++i], out int py):
                    y = py;
                    break;
                case "--w" when i + 1 < args.Length && int.TryParse(args[++i], out int pw):
                    w = pw;
                    break;
                case "--h" when i + 1 < args.Length && int.TryParse(args[++i], out int ph):
                    h = ph;
                    break;
                case "--hold-ms" when i + 1 < args.Length && int.TryParse(args[++i], out int hm):
                    holdMs = hm;
                    break;
                case "--vk" when i + 1 < args.Length && uint.TryParse(args[++i], out uint vk):
                    hotkeyVk = vk;
                    break;
            }
        }

        if (mode == "probe-hotkey" || mode == "hold-hotkey")
        {
            return RunHotkeyProbe(mode == "hold-hotkey", hotkeyMods, hotkeyVk, holdMs, statusFile);
        }

        return RunWindowProbe(mode, x, y, w, h, holdMs, statusFile);
    }

    private static int RunHotkeyProbe(bool hold, uint mods, uint vk, int holdMs, string statusFile)
    {
        using Form hidden = new()
        {
            Text = "ORBIT P0-07 Hotkey Probe",
            ShowInTaskbar = false,
            WindowState = FormWindowState.Minimized,
            Opacity = 0,
        };
        IntPtr hwnd = hidden.Handle;
        bool registered = NativeWin32.RegisterHotKey(hwnd, 7001, mods | NativeWin32.MOD_NOREPEAT, vk);
        int lastErr = Marshal.GetLastWin32Error();

        WriteJsonAtomic(statusFile, new
        {
            mode = hold ? "hold-hotkey" : "probe-hotkey",
            pid = Environment.ProcessId,
            hwnd = hwnd.ToInt64(),
            registered,
            win32_error = registered ? 0 : lastErr,
            vk,
        });

        if (registered && hold)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < holdMs)
            {
                Application.DoEvents();
                Thread.Sleep(25);
            }
        }

        if (registered)
        {
            NativeWin32.UnregisterHotKey(hwnd, 7001);
        }

        return registered ? 0 : 2;
    }

    private static int RunWindowProbe(string mode, int x, int y, int w, int h, int holdMs, string statusFile)
    {
        int clickCount = 0;
        int keyCount = 0;
        int lastClickScreenX = 0;
        int lastClickScreenY = 0;

        using Form form = new()
        {
            Text = $"ORBIT P0-07 External Probe ({mode})",
            BackColor = Color.FromArgb(20, 42, 74),
            ForeColor = Color.White,
            StartPosition = FormStartPosition.Manual,
            KeyPreview = true,
        };

        Label info = new()
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft,
            Padding = new Padding(14),
            Font = new Font("Segoe UI", 10.5f, FontStyle.Regular),
            Text = $"External Separate-Process Probe ({mode}) | PID={Environment.ProcessId} | Clicks=0",
        };
        form.Controls.Add(info);

        if (mode == "borderless-fullscreen")
        {
            Rectangle bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            form.FormBorderStyle = FormBorderStyle.None;
            form.TopMost = false;
            form.Bounds = bounds;
        }
        else if (mode == "maximized-window")
        {
            form.FormBorderStyle = FormBorderStyle.Sizable;
            form.WindowState = FormWindowState.Maximized;
        }
        else
        {
            form.FormBorderStyle = FormBorderStyle.FixedSingle;
            form.MaximizeBox = false;
            form.Location = new Point(x, y);
            form.Size = new Size(w, h);
        }

        void FlushStatus()
        {
            if (!form.IsHandleCreated) return;
            WriteJsonAtomic(statusFile, new
            {
                mode,
                pid = Environment.ProcessId,
                hwnd = form.Handle.ToInt64(),
                foreground_hwnd = NativeWin32.GetForegroundWindow().ToInt64(),
                bounds = new { form.Bounds.Left, form.Bounds.Top, form.Bounds.Width, form.Bounds.Height },
                clicks_received = clickCount,
                keys_received = keyCount,
                last_click_screen_x = lastClickScreenX,
                last_click_screen_y = lastClickScreenY,
                updated_utc = DateTimeOffset.UtcNow.ToString("O"),
            });
        }

        void OnMouseDownHandler(object? sender, MouseEventArgs e)
        {
            clickCount++;
            Point screenPt = ((Control)sender!).PointToScreen(e.Location);
            lastClickScreenX = screenPt.X;
            lastClickScreenY = screenPt.Y;
            info.Text = $"External Probe ({mode}) | PID={Environment.ProcessId} | Clicks={clickCount} @ ({screenPt.X},{screenPt.Y})";
            FlushStatus();
        }

        form.MouseDown += OnMouseDownHandler;
        info.MouseDown += OnMouseDownHandler;
        form.KeyDown += (_, _) =>
        {
            keyCount++;
            FlushStatus();
        };

        form.Shown += (_, _) =>
        {
            form.Activate();
            NativeWin32.SetForegroundWindow(form.Handle);
            FlushStatus();
        };

        System.Windows.Forms.Timer heartbeat = new() { Interval = 120 };
        heartbeat.Tick += (_, _) => FlushStatus();
        heartbeat.Start();

        System.Windows.Forms.Timer closeTimer = new() { Interval = Math.Max(500, holdMs) };
        closeTimer.Tick += (_, _) =>
        {
            closeTimer.Stop();
            heartbeat.Stop();
            FlushStatus();
            form.Close();
        };
        closeTimer.Start();

        Application.Run(form);
        return 0;
    }

    private static void WriteJsonAtomic(string path, object payload)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        string json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }
}
