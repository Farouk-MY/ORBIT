using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orbit.DualCursor.TargetApp;

internal static class NativeInputOrigin
{
    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT_MESSAGE_SOURCE
    {
        public uint DeviceType;
        public uint OriginId;
    }

    public const uint IMO_UNAVAILABLE = 0x0;
    public const uint IMO_HARDWARE = 0x1;
    public const uint IMO_INJECTED = 0x2;
    public const uint IMO_SYSTEM = 0x4;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCurrentInputMessageSource(out INPUT_MESSAGE_SOURCE inputMessageSource);

    public static string ClassifyCurrentMouseOrigin()
    {
        if (!GetCurrentInputMessageSource(out var src))
            return "IMO_UNAVAILABLE";

        // NOTE: Microsoft documents that IMO_HARDWARE can also be reported for input injected
        // by an application with UIAccess=TRUE in its manifest. Do NOT use IMO_HARDWARE alone
        // as conclusive proof of physical human input.
        return src.OriginId switch
        {
            IMO_UNAVAILABLE => "IMO_UNAVAILABLE",
            IMO_HARDWARE => "IMO_HARDWARE_OR_UIACCESS",
            IMO_INJECTED => "IMO_INJECTED",
            IMO_SYSTEM => "IMO_SYSTEM",
            _ => $"IMO_UNKNOWN_{src.OriginId}"
        };
    }
}

public sealed record TargetControlRect(int Left, int Top, int Width, int Height);

public sealed record TargetEventEntry(
    string TimestampUtc,
    long Qpc,
    string Source,
    string Action,
    string Detail);

public sealed class TargetStatusSnapshot
{
    [JsonPropertyName("pid")] public int Pid { get; set; }
    [JsonPropertyName("hwnd")] public long Hwnd { get; set; }
    [JsonPropertyName("title")] public string Title { get; set; } = string.Empty;
    [JsonPropertyName("button_clicks")] public int ButtonClicks { get; set; }
    [JsonPropertyName("toggle_state")] public bool ToggleState { get; set; }
    [JsonPropertyName("text_value")] public string TextValue { get; set; } = string.Empty;
    [JsonPropertyName("list_top_index")] public int ListTopIndex { get; set; }
    [JsonPropertyName("drag_drop_count")] public int DragDropCount { get; set; }
    [JsonPropertyName("mouse_events_received")] public int MouseEventsReceived { get; set; }
    [JsonPropertyName("last_mouse_origin")] public string LastMouseOrigin { get; set; } = "NONE";
    [JsonPropertyName("last_event_source")] public string LastEventSource { get; set; } = "NONE";
    [JsonPropertyName("button_rect")] public TargetControlRect ButtonRect { get; set; } = new(0, 0, 0, 0);
    [JsonPropertyName("toggle_rect")] public TargetControlRect ToggleRect { get; set; } = new(0, 0, 0, 0);
    [JsonPropertyName("text_rect")] public TargetControlRect TextRect { get; set; } = new(0, 0, 0, 0);
    [JsonPropertyName("list_rect")] public TargetControlRect ListRect { get; set; } = new(0, 0, 0, 0);
    [JsonPropertyName("drag_source_rect")] public TargetControlRect DragSourceRect { get; set; } = new(0, 0, 0, 0);
    [JsonPropertyName("drag_target_rect")] public TargetControlRect DragTargetRect { get; set; } = new(0, 0, 0, 0);
    [JsonPropertyName("recent_events")] public List<TargetEventEntry> RecentEvents { get; set; } = [];
}

internal sealed class TargetForm : Form
{
    private readonly string? _statusFile;
    private readonly Button _actionBtn;
    private readonly CheckBox _toggleCheck;
    private readonly TextBox _textInput;
    private readonly ListBox _scrollList;
    private readonly Panel _dragSource;
    private readonly Panel _dragTarget;
    private readonly ListBox _eventLog;
    private readonly Label _metricsLabel;
    private readonly System.Windows.Forms.Timer _statusTimer;
    private readonly List<TargetEventEntry> _events = [];
    private readonly object _lock = new();

    private int _buttonClicks;
    private int _mouseEvents;
    private string _lastMouseOrigin = "NONE";
    private string _lastEventSource = "NONE";
    private bool _suppressTextEvent;

    public TargetForm(string? statusFile, int x, int y)
    {
        _statusFile = statusFile;
        Text = "ORBIT DualCursor TargetApp (Isolated Test Surface)";
        StartPosition = FormStartPosition.Manual;
        Location = new Point(x, y);
        ClientSize = new Size(640, 460);
        BackColor = Color.FromArgb(18, 22, 34);
        ForeColor = Color.FromArgb(241, 245, 249);
        Font = new Font("Segoe UI", 9.5f);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;

        var header = new Label
        {
            Text = "Isolated Dual Cursor Target — UI Automation & Origin Telemetry",
            UseMnemonic = false,
            Location = new Point(16, 12),
            Size = new Size(608, 24),
            Font = new Font("Segoe UI Semibold", 11.5f),
            ForeColor = Color.FromArgb(125, 211, 252)
        };

        _metricsLabel = new Label
        {
            Text = "Clicks: 0 | Toggle: OFF | Mouse Origin: NONE",
            Location = new Point(16, 38),
            Size = new Size(608, 22),
            ForeColor = Color.FromArgb(148, 163, 184)
        };

        _actionBtn = new Button
        {
            Name = "ActionButton",
            AccessibleName = "ActionButton",
            Text = "Click Me (UIA Invoke)",
            Location = new Point(16, 72),
            Size = new Size(200, 40),
            BackColor = Color.FromArgb(14, 116, 144),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        _actionBtn.Click += (_, _) =>
        {
            _buttonClicks++;
            var origin = NativeInputOrigin.ClassifyCurrentMouseOrigin();
            var source = origin == "IMO_UNAVAILABLE" ? "UIA_Invoke" : $"MouseClick({origin})";
            RecordEvent(source, "ButtonClick", $"count={_buttonClicks}");
        };

        _toggleCheck = new CheckBox
        {
            Name = "ToggleCheck",
            AccessibleName = "ToggleCheck",
            Text = "Feature Toggle (UIA)",
            UseMnemonic = false,
            Location = new Point(230, 78),
            Size = new Size(228, 30),
            ForeColor = Color.FromArgb(226, 232, 240)
        };
        _toggleCheck.CheckedChanged += (_, _) =>
        {
            var origin = NativeInputOrigin.ClassifyCurrentMouseOrigin();
            var source = origin == "IMO_UNAVAILABLE" ? "UIA_Toggle" : $"MouseClick({origin})";
            RecordEvent(source, "ToggleChanged", $"checked={_toggleCheck.Checked}");
        };

        var inputLabel = new Label
        {
            Text = "Target Text Input (UIA ValuePattern):",
            Location = new Point(16, 126),
            Size = new Size(280, 20),
            ForeColor = Color.FromArgb(203, 213, 225)
        };
        _textInput = new TextBox
        {
            Name = "TargetInput",
            AccessibleName = "TargetInput",
            Location = new Point(16, 148),
            Size = new Size(440, 28),
            BackColor = Color.FromArgb(30, 41, 59),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };
        _textInput.TextChanged += (_, _) =>
        {
            if (_suppressTextEvent) return;
            var origin = NativeInputOrigin.ClassifyCurrentMouseOrigin();
            var source = origin == "IMO_UNAVAILABLE" ? "UIA_Value" : $"KeyboardOrMouse({origin})";
            RecordEvent(source, "TextChanged", $"len={_textInput.Text.Length}");
        };

        var listLabel = new Label
        {
            Text = "Scroll List (UIA):",
            UseMnemonic = false,
            Location = new Point(474, 72),
            Size = new Size(150, 20),
            ForeColor = Color.FromArgb(203, 213, 225)
        };
        _scrollList = new ListBox
        {
            Name = "ScrollList",
            AccessibleName = "ScrollList",
            Location = new Point(474, 94),
            Size = new Size(150, 178),
            BackColor = Color.FromArgb(30, 41, 59),
            ForeColor = Color.FromArgb(226, 232, 240),
            BorderStyle = BorderStyle.FixedSingle
        };
        for (int i = 1; i <= 40; i++) _scrollList.Items.Add($"Target item {i:00}");

        _dragSource = new Panel
        {
            Name = "CustomCanvasNoUia",
            AccessibleName = "CustomCanvasNoUia",
            Location = new Point(16, 194),
            Size = new Size(440, 78),
            BackColor = Color.FromArgb(34, 24, 54),
            BorderStyle = BorderStyle.FixedSingle
        };
        _dragSource.Paint += (s, pe) =>
        {
            using var pen = new Pen(Color.FromArgb(168, 85, 247), 1.5f);
            pe.Graphics.DrawRectangle(pen, 8, 8, _dragSource.Width - 17, _dragSource.Height - 17);
            TextRenderer.DrawText(
                pe.Graphics,
                "Custom Non-UIA Canvas (No Invoke/Value/Toggle)\nExpected: Fail closed to Guide Mode / Copy Card",
                new Font("Segoe UI", 8.5f),
                new Rectangle(12, 12, _dragSource.Width - 24, 54),
                Color.FromArgb(216, 180, 254),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        };
        _dragSource.MouseDown += (_, _) => RecordMouseOrigin();

        _dragTarget = new Panel
        {
            Name = "DragDropTargetPanel",
            AccessibleName = "DragDropTargetPanel",
            Location = new Point(16, 194),
            Size = new Size(1, 1),
            Visible = false
        };

        var logLabel = new Label
        {
            Text = "Received Events & Input Origin Log:",
            UseMnemonic = false,
            Location = new Point(16, 286),
            Size = new Size(360, 20),
            ForeColor = Color.FromArgb(203, 213, 225)
        };
        _eventLog = new ListBox
        {
            Location = new Point(16, 308),
            Size = new Size(608, 134),
            BackColor = Color.FromArgb(15, 23, 42),
            ForeColor = Color.FromArgb(226, 232, 240),
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Consolas", 8.5f)
        };

        Controls.AddRange([header, _metricsLabel, _actionBtn, _toggleCheck, inputLabel, _textInput, listLabel, _scrollList, _dragSource, _dragTarget, logLabel, _eventLog]);

        // Attach passive mouse message observer across all controls inside this form.
        foreach (Control c in Controls)
        {
            c.MouseMove += (_, _) => RecordMouseOrigin();
            c.MouseDown += (_, _) => RecordMouseOrigin();
        }
        MouseMove += (_, _) => RecordMouseOrigin();
        MouseDown += (_, _) => RecordMouseOrigin();

        _suppressTextEvent = false;

        _statusTimer = new System.Windows.Forms.Timer { Interval = 120 };
        _statusTimer.Tick += (_, _) => WriteStatusAtomic();
        Shown += (_, _) =>
        {
            WriteStatusAtomic();
            _statusTimer.Start();
        };
    }

    private void RecordMouseOrigin()
    {
        var origin = NativeInputOrigin.ClassifyCurrentMouseOrigin();
        _mouseEvents++;
        _lastMouseOrigin = origin;
        UpdateMetricsHeader();
    }

    private void RecordEvent(string source, string action, string detail)
    {
        _lastEventSource = source;
        var entry = new TargetEventEntry(DateTimeOffset.UtcNow.ToString("O"), Stopwatch.GetTimestamp(), source, action, detail);
        lock (_lock)
        {
            _events.Add(entry);
            if (_events.Count > 50) _events.RemoveAt(0);
        }
        _eventLog.Items.Insert(0, $"[{DateTime.Now:HH:mm:ss.fff}] {source,-20} {action,-14} {detail}");
        if (_eventLog.Items.Count > 40) _eventLog.Items.RemoveAt(_eventLog.Items.Count - 1);
        UpdateMetricsHeader();
        WriteStatusAtomic();
    }

    private void UpdateMetricsHeader()
    {
        _metricsLabel.Text = $"Clicks: {_buttonClicks} | Toggle: {(_toggleCheck.Checked ? "ON" : "OFF")} | TextLen: {_textInput.Text.Length} | TopIdx: {_scrollList.TopIndex} | Mouse: {_lastMouseOrigin} ({_mouseEvents})";
    }

    private TargetControlRect ToScreenRect(Control c)
    {
        var p = c.PointToScreen(Point.Empty);
        return new TargetControlRect(p.X, p.Y, c.Width, c.Height);
    }

    private void WriteStatusAtomic()
    {
        if (string.IsNullOrWhiteSpace(_statusFile) || IsDisposed || !IsHandleCreated) return;
        UpdateMetricsHeader();
        try
        {
            List<TargetEventEntry> copy;
            lock (_lock) copy = [.. _events];

            var snap = new TargetStatusSnapshot
            {
                Pid = Environment.ProcessId,
                Hwnd = Handle.ToInt64(),
                Title = Text,
                ButtonClicks = _buttonClicks,
                ToggleState = _toggleCheck.Checked,
                TextValue = _textInput.Text,
                ListTopIndex = _scrollList.TopIndex,
                DragDropCount = 0,
                MouseEventsReceived = _mouseEvents,
                LastMouseOrigin = _lastMouseOrigin,
                LastEventSource = _lastEventSource,
                ButtonRect = ToScreenRect(_actionBtn),
                ToggleRect = ToScreenRect(_toggleCheck),
                TextRect = ToScreenRect(_textInput),
                ListRect = ToScreenRect(_scrollList),
                DragSourceRect = ToScreenRect(_dragSource),
                DragTargetRect = ToScreenRect(_dragTarget),
                RecentEvents = copy
            };

            var dir = Path.GetDirectoryName(_statusFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _statusFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, _statusFile, overwrite: true);
        }
        catch
        {
            // Ignore transient file contention during rapid polls.
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _statusTimer.Dispose();
        base.Dispose(disposing);
    }
}

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string? statusFile = null;
        int x = 140;
        int y = 160;
        int exitAfterMs = 0;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--status-file" when i + 1 < args.Length:
                    statusFile = args[++i];
                    break;
                case "--x" when i + 1 < args.Length && int.TryParse(args[++i], out var px):
                    x = px;
                    break;
                case "--y" when i + 1 < args.Length && int.TryParse(args[++i], out var py):
                    y = py;
                    break;
                case "--exit-after-ms" when i + 1 < args.Length && int.TryParse(args[++i], out var ms):
                    exitAfterMs = ms;
                    break;
            }
        }

        var form = new TargetForm(statusFile, x, y);
        if (exitAfterMs > 0)
        {
            var exitTimer = new System.Windows.Forms.Timer { Interval = exitAfterMs };
            exitTimer.Tick += (_, _) =>
            {
                exitTimer.Stop();
                form.Close();
            };
            form.Shown += (_, _) => exitTimer.Start();
        }

        Application.Run(form);
    }
}
