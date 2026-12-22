using System.Collections.Concurrent;
using System.IO.Ports;

namespace GateEmulator;

/// <summary>The only window: connection, controller states, card list, touch buttons and log.</summary>
public sealed class MainForm : Form
{
    private const string DefaultPort = "COM11";
    private const int MaxLogLines = 1000;
    private static readonly TimeSpan HighlightTime = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SilentAfter = TimeSpan.FromSeconds(6); // the server asks an offline controller every 5 s

    private static readonly Color Good = Color.FromArgb(0, 120, 50);
    private static readonly Color Bad = Color.FromArgb(190, 20, 20);
    private static readonly Color Neutral = Color.DimGray;

    private sealed record CardRow(int Rfid, string Code, StoredCard?[] Stored);

    private readonly ConcurrentQueue<string> _newLines = new();
    private readonly Controller[] _controllers;
    private readonly SerialLoop _serial;
    private readonly Dictionary<int, string> _extraCards = []; // from the code file or typed: RFID -> code or ""

    private readonly ComboBox _port = new() { Width = 90 };
    private readonly Button _connect = new() { Text = "Connect", AutoSize = true };
    private readonly Button _disconnect = new() { Text = "Disconnect", AutoSize = true };
    private readonly Label _connection = StatusLabel();
    private readonly Label _server = StatusLabel();
    private readonly Label[,] _state = new Label[3, 7];
    private readonly TextBox _search = new() { Width = 120 };
    private readonly Label _count = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly DataGridView _grid = new();
    private readonly ComboBox _result = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
    private readonly ComboBox _eventController = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly Label _selected = StatusLabel();
    private readonly Label _lastTouch = StatusLabel();
    private readonly ListBox _log = new() { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };

    private List<CardRow> _rows = [];
    private HashSet<int>[] _highlighted = [[], [], []];
    private int _shownVersion = -1;
    private DateTime _shownDate;
    private int? _selectedRfid;
    private bool _filling;

    public MainForm()
    {
        _controllers = [new(1, "F gate", AddLog), new(2, "L gate", AddLog), new(3, "Key pickup", AddLog)];
        _serial = new SerialLoop(_controllers, AddLog);

        Text = "Gate emulator";
        Font = new Font("Segoe UI", 9.75f);
        ClientSize = new Size(1080, 800);
        MinimumSize = new Size(1000, 680);
        StartPosition = FormStartPosition.CenterScreen;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(8) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddRow(layout, ConnectionRow());
        AddRow(layout, StateTable());
        AddRow(layout, CardToolbar());
        AddRow(layout, Grid(), 65);
        AddRow(layout, TouchRow());
        AddRow(layout, EventRow());
        AddRow(layout, _log, 35);
        Controls.Add(layout);

        _timer.Tick += (_, _) => RefreshView();
        Shown += (_, _) =>
        {
            RefreshView();
            _timer.Start();
            _serial.Connect(_port.Text);
        };
        FormClosing += (_, _) =>
        {
            _timer.Stop();
            _serial.Disconnect();
        };
    }

    // ---- layout ----

    private static void AddRow(TableLayoutPanel layout, Control control, int percent = 0)
    {
        layout.RowStyles.Add(percent > 0 ? new RowStyle(SizeType.Percent, percent) : new RowStyle(SizeType.AutoSize));
        control.Dock = DockStyle.Fill;
        layout.Controls.Add(control);
    }

    private static Label StatusLabel() => new() { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 0, 16, 0) };

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };

    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var flow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
        flow.Controls.AddRange(controls);
        return flow;
    }

    private static Button MakeButton(string text, Action click)
    {
        var b = new Button { Text = text, AutoSize = true };
        b.Click += (_, _) => click();
        return b;
    }

    private FlowLayoutPanel ConnectionRow()
    {
        _port.Text = DefaultPort;
        _port.DropDown += (_, _) =>
        {
            _port.Items.Clear();
            _port.Items.AddRange(SerialPort.GetPortNames());
        };
        _connect.Click += (_, _) => _serial.Connect(_port.Text.Trim());
        _disconnect.Click += (_, _) => _serial.Disconnect();
        return Flow(Caption("Port"), _port, _connect, _disconnect, _connection, _server);
    }

    private TableLayoutPanel StateTable()
    {
        string[] headers = ["Controller answers", "Server", "IN reader", "OUT reader", "Gate", "Cards stored", "Events waiting", "Clock"];
        var table = new TableLayoutPanel
        {
            AutoSize = true,
            ColumnCount = headers.Length,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.Single,
            BackColor = Color.White,
        };
        for (int i = 0; i < headers.Length; i++)
        {
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / headers.Length));
            table.Controls.Add(new Label { Text = headers[i], AutoSize = true, ForeColor = Neutral, Margin = new Padding(3) }, i, 0);
        }
        for (int c = 0; c < 3; c++)
        {
            var controller = _controllers[c];
            var online = new CheckBox { Text = controller.Name, Checked = true, AutoSize = true, Margin = new Padding(3) };
            online.CheckedChanged += (_, _) =>
            {
                controller.Online = online.Checked;
                AddLog($"{controller.Name}: {(online.Checked ? "answers again" : "does not answer (offline)")}");
            };
            table.Controls.Add(online, 0, c + 1);
            for (int i = 0; i < 7; i++)
            {
                _state[c, i] = new Label { AutoSize = true, Margin = new Padding(3, 5, 3, 3) };
                table.Controls.Add(_state[c, i], i + 1, c + 1);
            }
        }
        return table;
    }

    private FlowLayoutPanel CardToolbar()
    {
        _search.TextChanged += (_, _) =>
        {
            FillGrid();
            if (_rows.Any(r => r.Rfid == _selectedRfid)) return;
            _selectedRfid = null; // never touch a card that the search has hidden
            ShowSelected();
        };
        return Flow(Caption("Search code or RFID"), _search,
            MakeButton("Load card codes...", LoadCodes), MakeButton("Add RFID...", AddRfid), _count);
    }

    private DataGridView Grid()
    {
        _grid.VirtualMode = true;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.RowHeadersVisible = false;
        _grid.MultiSelect = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _grid.BackgroundColor = Color.White;
        (string Header, int Weight)[] columns = [("Code", 40), ("RFID", 60), ("F gate", 100), ("L gate", 100), ("Key pickup", 100)];
        foreach (var (header, weight) in columns)
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = header, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable,
            });
        _grid.CellValueNeeded += (_, e) => e.Value = CellText(e.RowIndex, e.ColumnIndex);
        _grid.CellFormatting += (_, e) => FormatCell(e);
        _grid.SelectionChanged += (_, _) =>
        {
            if (_filling) return;
            int i = _grid.CurrentCell?.RowIndex ?? -1;
            _selectedRfid = i >= 0 && i < _rows.Count ? _rows[i].Rfid : null;
            ShowSelected();
        };
        return _grid;
    }

    private FlowLayoutPanel TouchRow()
    {
        var flow = Flow(Caption("Touch"), _selected, Caption("to"));
        foreach (var reader in Reader.All)
        {
            var b = MakeButton(reader.Name, () => Touch(reader));
            b.MinimumSize = new Size(90, 34);
            flow.Controls.Add(b);
        }
        _lastTouch.Font = new Font(Font.FontFamily, 11f, FontStyle.Bold);
        flow.Controls.Add(_lastTouch);
        return flow;
    }

    private sealed record Choice(string Text, int? Code)
    {
        public override string ToString() => Text;
    }

    private FlowLayoutPanel EventRow()
    {
        _result.Items.Add(new Choice("By the stored table", null));
        int[] denials = [EventCode.Denied, EventCode.PathError, EventCode.CardX, EventCode.ReaderDisabled, EventCode.Expired];
        foreach (int code in denials)
            _result.Items.Add(new Choice($"Always {code} {EventCode.Name(code)}", code));
        _result.SelectedIndex = 0;

        _eventController.Items.AddRange(_controllers.Select(c => (object)c.Name).ToArray());
        _eventController.SelectedIndex = 0;
        Controller Chosen() => _controllers[_eventController.SelectedIndex];
        return Flow(Caption("Result"), _result, Caption("     Controller event"), _eventController,
            MakeButton("Power on", () => Chosen().SystemEvent(EventCode.PowerOn)),
            MakeButton("Power off", () => Chosen().SystemEvent(EventCode.PowerOff)),
            MakeButton("Battery off", () => Chosen().SystemEvent(EventCode.BatteryOff)),
            MakeButton("Reset", () => Chosen().SystemEvent(EventCode.Reset)),
            MakeButton("Bad time", () => Chosen().BadTimeEvent(_selectedRfid ?? 0)));
    }

    // ---- actions ----

    private void Touch(Reader reader)
    {
        if (_selectedRfid is not { } rfid)
        {
            SetText(_lastTouch, "Select a card first", Bad);
            return;
        }
        int code = _controllers[reader.Controller - 1].Touch(reader, rfid, ((Choice)_result.SelectedItem!).Code);
        bool pass = EventCode.IsPass(code);
        SetText(_lastTouch, $"{reader.Name}: {(pass ? "LET THROUGH" : "REFUSED")} - {EventCode.Name(code)} ({code})", pass ? Good : Bad);
        RefreshView();
    }

    private void LoadCodes()
    {
        using var dialog = new OpenFileDialog { Title = "Card codes (code;rfid)", Filter = "Text files|*.txt;*.csv|All files|*.*" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var codes = CardCodes.Parse(File.ReadLines(dialog.FileName));
            foreach (var (rfid, code) in codes) _extraCards[rfid] = code;
            AddLog($"{codes.Count} card codes loaded from {Path.GetFileName(dialog.FileName)}");
            FillGrid();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void AddRfid()
    {
        using var dialog = new Form
        {
            Text = "Add RFID number", ClientSize = new Size(300, 90), FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false, Font = Font,
        };
        var box = new TextBox { Left = 12, Top = 12, Width = 276, PlaceholderText = "Decimal, 1-16777215" };
        var ok = new Button { Text = "Add", Left = 198, Top = 50, Width = 90, Height = 30, DialogResult = DialogResult.OK };
        dialog.Controls.AddRange(box, ok);
        dialog.AcceptButton = ok;
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (!CardCodes.TryRfid(box.Text, out int rfid))
        {
            MessageBox.Show(this, "The RFID number must be between 1 and 16777215.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _extraCards.TryAdd(rfid, "");
        _search.Clear();
        _selectedRfid = rfid;
        FillGrid();
    }

    // ---- display ----

    private void AddLog(string text) => _newLines.Enqueue($"{DateTime.Now:HH:mm:ss}  {text}");

    private void RefreshView()
    {
        ShowConnection();
        for (int c = 0; c < 3; c++) ShowController(c, _controllers[c].View());

        int version = _controllers.Sum(c => c.TableVersion);
        if (version != _shownVersion || DateTime.Today != _shownDate)
        {
            _shownVersion = version;
            _shownDate = DateTime.Today;
            FillGrid();
        }

        var since = DateTime.Now - HighlightTime;
        var highlighted = _controllers.Select(c => c.ChangedSince(since)).ToArray();
        if (!highlighted.Zip(_highlighted).All(p => p.First.SetEquals(p.Second)))
        {
            _highlighted = highlighted;
            _grid.Invalidate();
        }

        if (_newLines.IsEmpty) return;
        _log.BeginUpdate();
        while (_newLines.TryDequeue(out var line)) _log.Items.Insert(0, line); // newest on top
        while (_log.Items.Count > MaxLogLines) _log.Items.RemoveAt(_log.Items.Count - 1);
        _log.EndUpdate();
    }

    private void ShowConnection()
    {
        bool connected = _serial.Connected;
        _connect.Enabled = _port.Enabled = !connected;
        _disconnect.Enabled = connected;
        if (connected) SetText(_connection, "PORT OPEN", Good);
        else SetText(_connection, _serial.Error is { } e ? $"PORT ERROR: {e}" : "PORT CLOSED", Bad);

        var last = _controllers.Max(c => c.View().LastRequest);
        bool active = connected && last > DateTime.Now - SilentAfter;
        SetText(_server, active ? "SERVER ACTIVE" : "NO REQUEST FROM THE SERVER", active ? Good : Bad);
    }

    private void ShowController(int c, ControllerView v)
    {
        void Set(int column, string text, Color color) => SetText(_state[c, column], text, color);
        void SetReader(int column, int number)
        {
            bool disabled = (v.Disabled & (1 << (number - 1))) != 0;
            Set(column, disabled ? "DISABLED" : "enabled", disabled ? Bad : Good);
        }

        bool polled = v.Online && _serial.Connected && v.LastRequest > DateTime.Now - SilentAfter;
        Set(0, !v.Online ? "OFFLINE" : polled ? "polling" : "silent", polled ? Good : Bad);
        if (c == 2)
        {
            SetReader(1, 1);
            Set(2, "-", Neutral);
        }
        else
        {
            SetReader(1, Reader.All.First(r => r.Controller == c + 1 && r.PassCode == EventCode.Entry).Number);
            SetReader(2, Reader.All.First(r => r.Controller == c + 1 && r.PassCode == EventCode.Exit).Number);
        }
        if (v.Held != 0) Set(3, "HELD OPEN", Bad);
        else if (v.Relay != 0) Set(3, "OPEN", Good);
        else Set(3, "closed", Neutral);
        Set(4, v.Cards.ToString(), v.Cards > 0 ? Good : Bad);
        Set(5, v.WaitingEvents.ToString(), v.WaitingEvents > 0 ? Bad : Neutral);
        Set(6, v.Clock.ToString("MM-dd HH:mm:ss"), Neutral);
    }

    private static void SetText(Label label, string text, Color color)
    {
        if (label.Text != text) label.Text = text;
        if (label.ForeColor != color) label.ForeColor = color;
    }

    /// <summary>One row for each card that is stored in any controller, was typed or is in the code file.</summary>
    private void FillGrid()
    {
        var rows = new SortedDictionary<int, StoredCard?[]>();
        foreach (int rfid in _extraCards.Keys) rows[rfid] = new StoredCard?[3];
        for (int c = 0; c < 3; c++)
            foreach (var card in _controllers[c].Cards())
            {
                if (!rows.TryGetValue(card.Rfid, out var stored)) rows[card.Rfid] = stored = new StoredCard?[3];
                stored[c] = card;
            }

        var filter = _search.Text.Trim();
        _rows = rows.Select(r => new CardRow(r.Key, _extraCards.GetValueOrDefault(r.Key, ""), r.Value))
            .Where(r => r.Code.Contains(filter) || r.Rfid.ToString().Contains(filter))
            .OrderBy(r => r.Code == "").ThenBy(r => r.Code).ThenBy(r => r.Rfid)
            .ToList();
        _count.Text = $"{_rows.Count} of {rows.Count} cards";

        // Keep the selected card selected; the grid would otherwise keep the row number.
        _filling = true;
        int top = _grid.FirstDisplayedScrollingRowIndex;
        _grid.RowCount = _rows.Count;
        int selected = _rows.FindIndex(r => r.Rfid == _selectedRfid);
        _grid.ClearSelection();
        if (selected >= 0)
        {
            _grid.CurrentCell = _grid[0, selected];
            _grid.Rows[selected].Selected = true;
        }
        else
        {
            _grid.CurrentCell = null;
            if (top >= 0 && top < _rows.Count) _grid.FirstDisplayedScrollingRowIndex = top;
        }
        _filling = false;
        _grid.Invalidate();
        ShowSelected();
    }

    private void ShowSelected()
    {
        if (_selectedRfid is not { } rfid)
        {
            SetText(_selected, "(no card selected)", Neutral);
            return;
        }
        var code = _extraCards.GetValueOrDefault(rfid, "");
        SetText(_selected, code == "" ? $"card {rfid}" : $"card {code} ({rfid})", Color.Black);
    }

    private string CellText(int row, int column)
    {
        if (row < 0 || row >= _rows.Count) return "";
        var r = _rows[row];
        return column switch
        {
            0 => r.Code,
            1 => r.Rfid.ToString(),
            _ => r.Stored[column - 2]?.Describe(DateTime.Now) ?? "not in table",
        };
    }

    private void FormatCell(DataGridViewCellFormattingEventArgs e)
    {
        if (e.ColumnIndex < 2 || e.RowIndex < 0 || e.RowIndex >= _rows.Count || e.CellStyle is not { } style) return;
        var row = _rows[e.RowIndex];
        var card = row.Stored[e.ColumnIndex - 2];
        style.ForeColor = card == null ? Neutral : card.Allowed && !card.IsExpired(DateTime.Now) ? Good : Bad;
        if (_highlighted[e.ColumnIndex - 2].Contains(row.Rfid))
        {
            style.BackColor = style.SelectionBackColor = Color.Gold;
            style.SelectionForeColor = style.ForeColor;
        }
    }
}
