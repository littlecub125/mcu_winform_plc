using Hmi.Ap.Presenter;

namespace Hmi.App;

// PLC 통신 첫 화면 (Passive View). 입력 검증만 하고 판단은 PlcPresenter.
public sealed class MainForm : Form, IPlcView
{
    const int MaxWriteAddr = 31;

    readonly TextBox host = new() { Text = "127.0.0.1", Width = 140 };
    readonly TextBox port = new() { Text = "502", Width = 70 };
    readonly Button connect = new() { Text = "연결", AutoSize = true };
    readonly Button disconnect = new() { Text = "해제", AutoSize = true, Enabled = false };
    readonly Label state = new() { Text = "끊김", AutoSize = true, Padding = new Padding(12, 6, 0, 0) };
    readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
    };
    readonly TextBox writeAddr = new() { Width = 60 };
    readonly TextBox writeValue = new() { Width = 80 };
    readonly Button write = new() { Text = "쓰기", AutoSize = true, Enabled = false };
    readonly Label error = new() { AutoSize = true, Padding = new Padding(12, 6, 0, 0) };

    public event Action<string, int>? ConnectRequested;
    public event Action? DisconnectRequested;
    public event Action<ushort, ushort>? WriteRequested;
    Action? closing;
    event Action? IPlcView.Closing { add => closing += value; remove => closing -= value; } // Form.Closing과 이름이 겹쳐 명시 구현

    public MainForm(string title)
    {
        Text = title;
        ClientSize = new Size(1024, 640);
        StartPosition = FormStartPosition.CenterScreen;

        grid.Columns.Add("addr", "주소");
        grid.Columns.Add("input", "Input");
        grid.Columns.Add("holding", "Holding");

        var top = Bar(DockStyle.Top);
        top.Controls.AddRange([Caption("Host"), host, Caption("Port"), port, connect, disconnect, state]);
        var bottom = Bar(DockStyle.Bottom);
        bottom.Controls.AddRange([Caption("주소"), writeAddr, Caption("값"), writeValue, write, error]);
        Controls.Add(grid); // Fill은 먼저 추가해야 Top·Bottom 사이에 놓임
        Controls.Add(top);
        Controls.Add(bottom);

        Theme.Primary(connect);
        Theme.Apply(this);
        state.ForeColor = Theme.Muted;
        error.ForeColor = Theme.Danger;

        connect.Click += (_, _) => OnConnectClick();
        disconnect.Click += (_, _) => DisconnectRequested?.Invoke();
        write.Click += (_, _) => OnWriteClick();
    }

    public void Post(Action action) => UiPost.Run(this, action);

    public void ShowState(PlcState s, string text)
    {
        state.Text = text;
        state.ForeColor = s switch
        {
            PlcState.Connected => Theme.Success,
            PlcState.Connecting => Theme.Warning,
            _ => Theme.Muted,
        };
        connect.Enabled = s == PlcState.Disconnected;
        disconnect.Enabled = s != PlcState.Disconnected;
        write.Enabled = s == PlcState.Connected;
        if (s == PlcState.Connected)
            error.Text = "";
    }

    public void ShowRegisters(ushort inputStart, ushort[] input, ushort holdingStart, ushort[] holding)
    {
        int lo = Math.Min(inputStart, holdingStart);
        int hi = Math.Max(inputStart + input.Length, holdingStart + holding.Length);
        if (grid.Rows.Count != hi - lo)
        {
            grid.Rows.Clear();
            if (hi > lo)
                grid.Rows.Add(hi - lo);
        }
        for (int a = lo; a < hi; a++)
        {
            var cells = grid.Rows[a - lo].Cells;
            cells[0].Value = a;
            cells[1].Value = a >= inputStart && a < inputStart + input.Length ? input[a - inputStart] : "";
            cells[2].Value = a >= holdingStart && a < holdingStart + holding.Length ? holding[a - holdingStart] : "";
        }
    }

    public void ShowError(string text) => error.Text = text;

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        closing?.Invoke();
        base.OnFormClosing(e);
    }

    void OnConnectClick()
    {
        if (!int.TryParse(port.Text, out int p) || p < 1 || p > 65535)
        {
            ShowError("Port는 1~65535");
            return;
        }
        if (string.IsNullOrWhiteSpace(host.Text))
        {
            ShowError("Host를 입력");
            return;
        }
        error.Text = "";
        ConnectRequested?.Invoke(host.Text.Trim(), p);
    }

    void OnWriteClick()
    {
        if (!ushort.TryParse(writeAddr.Text, out ushort a) || a > MaxWriteAddr)
        {
            ShowError($"주소는 0~{MaxWriteAddr}");
            return;
        }
        if (!ushort.TryParse(writeValue.Text, out ushort v))
        {
            ShowError("값은 0~65535");
            return;
        }
        error.Text = "";
        WriteRequested?.Invoke(a, v);
    }

    static FlowLayoutPanel Bar(DockStyle dock) => new()
    {
        Dock = dock,
        Height = 44,
        Padding = new Padding(8),
        WrapContents = false,
    };

    static Label Caption(string text) => new() { Text = text, AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
}
