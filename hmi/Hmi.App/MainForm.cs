using Hmi.Ap.Plc;
using Hmi.Ap.Presenter;
using Hmi.Hw.Device.Modbus;

namespace Hmi.App;

// 운전 화면 (Passive View): 운전·알람·재고·통신 탭. 입력 검증과 버튼 잠금만 하고 판단은 PlcPresenter.
// 색은 이상 상태(알람·확인 필요)에만 쓰고 평상시는 회색 (ISA-101 방향)
public sealed class MainForm : Form, IPlcView
{
    static readonly Color AmberSoft = Color.FromArgb(254, 243, 199);
    static readonly Color RedSoft = Color.FromArgb(254, 226, 226);
    static readonly Color Changed = Color.FromArgb(254, 249, 195);

    // 헤더
    readonly Label mode = new() { Text = "통신 끊김", AutoSize = true, Font = new Font(DefaultFont.FontFamily, 12F, FontStyle.Bold), Padding = new Padding(0, 4, 16, 0) };
    readonly Label stmLamp = new() { Text = "STM32 ○ 연결 전", AutoSize = true, Padding = new Padding(0, 8, 12, 0) };
    readonly Label plcLamp = new() { Text = "PLC ○ 끊김", AutoSize = true, Padding = new Padding(0, 8, 12, 0) };
    readonly TextBox host = new() { Text = "127.0.0.1", Width = 110 };
    readonly TextBox port = new() { Text = "502", Width = 50 };
    readonly Button connect = new() { Text = "연결", AutoSize = true };
    readonly Button disconnect = new() { Text = "끊기", AutoSize = true, Enabled = false };

    // 알람 배너
    readonly Panel banner = new() { Dock = DockStyle.Top, Height = 44, Visible = false, Padding = new Padding(8) };
    readonly Label bannerText = new() { AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
    readonly Button ack = new() { Text = "확인", AutoSize = true };
    readonly Button reset = new() { Text = "리셋", AutoSize = true };

    // 운전 탭
    readonly Label stage = new() { Text = "-", AutoSize = true, Font = new Font(DefaultFont.FontFamily, 12F, FontStyle.Bold) };
    readonly ProgressBar stageBar = new() { Width = 360, Height = 10, Maximum = 1000 };
    readonly Label steps = new() { AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
    readonly Label pass = new() { Text = "0", AutoSize = true, Font = new Font(DefaultFont.FontFamily, 18F, FontStyle.Bold) };
    readonly Label fail = new() { Text = "0", AutoSize = true, Font = new Font(DefaultFont.FontFamily, 18F, FontStyle.Bold) };
    readonly Label updated = new() { AutoSize = true };
    readonly Button start = Big("시작"), stop = Big("정지"), home = Big("원점복귀"), estop = Big("즉시 정지");
    readonly DataGridView recent = Grid();

    // 알람 탭
    readonly DataGridView alarmGrid = Grid();
    readonly Label alarmSummary = new() { AutoSize = true, Padding = new Padding(0, 6, 0, 0) };

    // 재고 탭
    readonly Label[] racks = new Label[PlcMap.RackCount];
    readonly ComboBox unloadLot = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    readonly Button unload = Big("출고 요청");
    readonly Label stockSummary = new() { AutoSize = true, Padding = new Padding(0, 14, 0, 0) };

    // 통신 탭
    readonly DataGridView monitor = Grid();
    readonly ComboBox view = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    readonly ComboBox readArea = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
    readonly TextBox readStart = new() { Width = 60, Text = "100" }, readCount = new() { Width = 50, Text = "8" };
    readonly Button read = new() { Text = "읽기", AutoSize = true, Enabled = false };
    readonly Label readResult = new() { AutoSize = true, Padding = new Padding(8, 6, 0, 0) };
    readonly TextBox writeAddr = new() { Width = 60 }, writeValue = new() { Width = 70 };
    readonly Button write = new() { Text = "쓰기", AutoSize = true, Enabled = false };

    // 하단
    readonly Label command = new() { AutoSize = true, Padding = new Padding(0, 6, 16, 0) };
    readonly Label error = new() { AutoSize = true, Padding = new Padding(0, 6, 0, 0) };

    readonly System.Windows.Forms.Timer blink = new() { Interval = 500 };
    readonly Dictionary<(ModbusArea, ushort), ushort> last = new();
    PlcState plc = PlcState.Disconnected;
    PlcStatus? status;
    AlarmEntry? activeAlarm;
    bool busy, blinkOn;

    public event Action<string, int>? ConnectRequested;
    public event Action? DisconnectRequested;
    public event Action<ushort, ushort>? WriteRequested;
    public event Action<PlcCommand, ushort>? CommandRequested;
    public event Action<ModbusArea, ushort, ushort>? ReadRequested;
    public event Action? AlarmAckRequested;
    Action? closing;
    event Action? IPlcView.Closing { add => closing += value; remove => closing -= value; } // Form.Closing과 이름이 겹쳐 명시 구현

    public MainForm(string title)
    {
        Text = title;
        ClientSize = new Size(1280, 720);
        StartPosition = FormStartPosition.CenterScreen;

        var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 6) };
        tabs.TabPages.Add(RunTab());
        tabs.TabPages.Add(AlarmTab());
        tabs.TabPages.Add(StockTab());
        tabs.TabPages.Add(CommTab());

        var header = Bar(DockStyle.Top);
        header.Controls.AddRange([mode, plcLamp, stmLamp, Caption("Host"), host, Caption("Port"), port, connect, disconnect]);
        banner.Controls.Add(Flow(bannerText, ack, reset));
        var footer = Bar(DockStyle.Bottom);
        footer.Controls.AddRange([command, error]);

        Controls.Add(tabs); // Fill은 먼저 추가해야 Top·Bottom 사이에 놓임
        Controls.Add(banner);
        Controls.Add(header);
        Controls.Add(footer);

        Theme.Primary(connect);
        Theme.Apply(this);
        estop.ForeColor = Theme.Danger;
        estop.FlatAppearance.BorderColor = Theme.Danger;
        estop.Font = new Font(estop.Font, FontStyle.Bold);
        foreach (var l in new[] { stmLamp, plcLamp, updated, alarmSummary, stockSummary, readResult, command })
            l.ForeColor = Theme.Muted;
        error.ForeColor = Theme.Danger;

        connect.Click += (_, _) => OnConnectClick();
        disconnect.Click += (_, _) => DisconnectRequested?.Invoke();
        start.Click += (_, _) => Confirm(PlcCommand.Start, 0, "운전을 시작합니다.");
        home.Click += (_, _) => Confirm(PlcCommand.Home, 0, "크레인을 원점으로 이동합니다.");
        stop.Click += (_, _) => CommandRequested?.Invoke(PlcCommand.Stop, 0);   // 묻지 않고 즉시
        estop.Click += (_, _) => CommandRequested?.Invoke(PlcCommand.EStop, 0);
        reset.Click += (_, _) => CommandRequested?.Invoke(PlcCommand.Reset, 0);
        ack.Click += (_, _) => AlarmAckRequested?.Invoke();
        unload.Click += (_, _) => OnUnloadClick();
        read.Click += (_, _) => OnReadClick();
        write.Click += (_, _) => OnWriteClick();
        view.SelectedIndexChanged += (_, _) => FillMonitor();
        blink.Tick += (_, _) => Blink();
        blink.Start();
        Lock(null);
    }

    public void Post(Action action) => UiPost.Run(this, action);

    public void ShowState(PlcState s, string text)
    {
        plc = s;
        plcLamp.Text = s switch
        {
            PlcState.Connected => "PLC ● 정상",
            PlcState.Connecting => "PLC ◐ 연결 중",
            _ => "PLC ○ 끊김",
        };
        plcLamp.ForeColor = s == PlcState.Disconnected ? Theme.Danger : Theme.Muted;
        connect.Enabled = s == PlcState.Disconnected;
        disconnect.Enabled = s != PlcState.Disconnected;
        command.Text = text;
        if (s == PlcState.Connected)
            error.Text = "";
        else
            busy = false;
        Lock(status);
    }

    public void ShowRegisters(ushort inputStart, ushort[] input, ushort holdingStart, ushort[] holding)
    {
        for (int i = 0; i < input.Length; i++)
            last[(ModbusArea.Input, (ushort)(inputStart + i))] = input[i];
        for (int i = 0; i < holding.Length; i++)
            last[(ModbusArea.Holding, (ushort)(holdingStart + i))] = holding[i];
        FillMonitor();
    }

    public void ShowStatus(PlcStatus s, TimeSpan inState)
    {
        string name = PlcMap.StateName(s.State);
        int? limit = PlcMap.StageLimitSec(s.State);
        if (limit is { } lim)
        {
            double sec = Math.Min(inState.TotalSeconds, lim);
            stage.Text = $"{name} 중 · {(int)sec} / {lim}초";
            stageBar.Value = (int)(sec / lim * 1000);
            stage.ForeColor = sec >= lim * 0.8 ? Theme.Danger : Theme.Text;
        }
        else
        {
            stage.Text = name;
            stageBar.Value = 0;
            stage.ForeColor = Theme.Text;
        }
        string[] flow = s.State is >= 100 and <= 130 ? ["요청 확인", "이동", "인출", "출하"] : ["이송", "식별", "판정", "적재", "배출"];
        steps.Text = string.Join("  ›  ", flow.Select(f => f == name ? $"[{f}]" : f));
        pass.Text = s.PassCnt.ToString();
        fail.Text = s.FailCnt.ToString();
        updated.Text = $"마지막 갱신 {DateTime.Now:HH:mm:ss.f}";
        FillRacks(s);
        Lock(s);
    }

    public void ShowCommand(string text, bool busy)
    {
        this.busy = busy;
        command.Text = text;
        Lock(status);
    }

    public void ShowAlarms(IReadOnlyList<AlarmEntry> entries)
    {
        activeAlarm = entries.FirstOrDefault(e => e is { Active: true, Level: AlarmLevel.Stop });
        if (activeAlarm is { } a)
            bannerText.Text = $"{a.Code} {a.Text}   조치: {a.Action}   {a.Raised:HH:mm:ss}";
        banner.Visible = activeAlarm is not null;

        alarmGrid.Rows.Clear();
        foreach (var e in entries)
        {
            int r = alarmGrid.Rows.Add(
                e.Active ? (e.Acked is null ? "● 미확인" : "● 확인") : "해제", $"{e.Raised:MM-dd HH:mm:ss}", e.Code,
                e.Level == AlarmLevel.Stop ? "정지" : "경고", e.Text, e.Stage, e.Action,
                e.Acked?.ToString("HH:mm:ss") ?? "-", e.Cleared?.ToString("HH:mm:ss") ?? "-",
                e is { Level: AlarmLevel.Stop, Cleared: { } c } ? $"{(int)(c - e.Raised).TotalSeconds}초" : "");
            alarmGrid.Rows[r].DefaultCellStyle.ForeColor = e.Active ? Theme.Danger : Theme.Muted;
        }
        var today = entries.Where(e => e.Level == AlarmLevel.Stop && e.Raised.Date == DateTime.Today).ToList();
        var down = TimeSpan.FromTicks(today.Sum(e => ((e.Cleared ?? DateTime.Now) - e.Raised).Ticks));
        var top = today.GroupBy(e => e.Code).OrderByDescending(g => g.Count()).FirstOrDefault();
        alarmSummary.Text = $"오늘 정지 {today.Count}회 · 총 정지 {(int)down.TotalMinutes}분 {down.Seconds}초"
            + (top is null ? "" : $" · 최다 {top.Key} ({top.Count()}회)");

        recent.Rows.Clear();
        foreach (var e in entries.Take(5))
            recent.Rows.Add($"{e.Raised:HH:mm:ss}", e.Code, e.Text, e.Acked?.ToString("HH:mm:ss") ?? "-", e.Cleared?.ToString("HH:mm:ss") ?? "-");
        Lock(status);
    }

    public void ShowRead(ModbusArea area, ushort start, ushort[] values) =>
        readResult.Text = $"{area} " + string.Join(" · ", values.Select((v, i) => $"{start + i}: {v}"));

    public void ShowError(string text) => error.Text = text;

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        blink.Stop();
        closing?.Invoke();
        base.OnFormClosing(e);
    }

    // 버튼 잠금과 끊김 표시를 한곳에서 (상태·명령·연결 어느 쪽이 바뀌어도 여기로)
    void Lock(PlcStatus? s)
    {
        status = s;
        bool on = plc == PlcState.Connected && s is not null;
        int st = s?.State ?? -1;
        bool alarm = s is { Alarm: not 0 };
        bool idle = on && st == 0 && !alarm && !busy;

        mode.Text = !on ? "통신 끊김" : st switch
        {
            0 => "대기",
            800 => "정지",
            900 => "비상정지",
            910 => "원점복귀 중",
            _ when PlcMap.IsRunning(st) => "자동 · 운전 중",
            _ => PlcMap.StateName(st),
        };
        start.Enabled = idle;
        home.Enabled = on && (st is 0 or 800) && !alarm && !busy;
        stop.Enabled = on && (PlcMap.IsRunning(st) || st == 910);
        estop.Enabled = plc == PlcState.Connected;
        reset.Enabled = on && (alarm || st is 800 or 900) && !busy;
        ack.Enabled = activeAlarm is { Acked: null };
        unload.Enabled = idle && unloadLot.SelectedItem is not null;
        read.Enabled = plc == PlcState.Connected;
        write.Enabled = plc == PlcState.Connected && !PlcMap.IsRunning(st);

        // 끊기면 값은 남기되 회색 (오래된 값임을 표시)
        Color fg = on ? Theme.Text : Theme.Muted;
        pass.ForeColor = fail.ForeColor = steps.ForeColor = fg;
        if (!on)
            stage.ForeColor = Theme.Muted;
        updated.ForeColor = on ? Theme.Muted : Theme.Danger;
        foreach (var r in racks)
            r.ForeColor = fg;
    }

    void Blink()
    {
        blinkOn = !blinkOn;
        bool unacked = activeAlarm is { Acked: null };
        banner.BackColor = unacked && blinkOn ? Theme.Danger : RedSoft;
        bannerText.ForeColor = unacked && blinkOn ? Color.White : Theme.Danger;
    }

    void FillRacks(PlcStatus s)
    {
        var lots = new SortedDictionary<ushort, int>();
        for (int i = 0; i < racks.Length; i++)
        {
            int rs = s.RackStateOf(i + 1);
            ushort lot = s.Racks[i];
            racks[i].Text = $"랙 {i + 1} · {PlcMap.RackStateText(rs)}\n" + (lot == 0 ? "" : $"로트 {lot}");
            racks[i].BackColor = rs switch { 2 => Theme.Sidebar, 3 => AmberSoft, 1 => Theme.Surface, _ => Theme.Background };
            if (rs == 2 && lot != 0)
                lots[lot] = lots.GetValueOrDefault(lot) + 1;
        }
        string? keep = unloadLot.SelectedItem as string;
        var items = lots.Select(kv => $"로트 {kv.Key} ({kv.Value}개)").ToArray();
        if (!items.SequenceEqual(unloadLot.Items.Cast<string>()))
        {
            unloadLot.Items.Clear();
            unloadLot.Items.AddRange(items);
            if (keep is not null && items.Contains(keep))
                unloadLot.SelectedItem = keep;
            else if (items.Length > 0)
                unloadLot.SelectedIndex = 0;
        }
        int used = Enumerable.Range(1, racks.Length).Count(r => s.RackStateOf(r) is 2 or 3);
        int check = Enumerable.Range(1, racks.Length).Count(r => s.RackStateOf(r) == 3);
        stockSummary.Text = $"점유 {used} / {racks.Length} · 확인 필요 {check}";
    }

    void FillMonitor()
    {
        int filter = view.SelectedIndex;
        var points = PlcMap.Points.Where(p => filter switch
        {
            1 => p.Area == ModbusArea.Input,
            2 => p.Area == ModbusArea.Holding,
            _ => true,
        }).ToList();
        if (monitor.Rows.Count != points.Count)
        {
            monitor.Rows.Clear();
            foreach (var p in points)
                monitor.Rows.Add(p.Area, PlcMap.Label(p.Area, p.Addr), p.Name, "", "", "");
        }
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            var row = monitor.Rows[i];
            if (row.Cells[2].Value as string != p.Name)
            {
                row.Cells[0].Value = p.Area;
                row.Cells[1].Value = PlcMap.Label(p.Area, p.Addr);
                row.Cells[2].Value = p.Name;
                row.Cells[3].Value = row.Cells[5].Value = "";
            }
            if (!last.TryGetValue((p.Area, p.Addr), out ushort v))
                continue;
            string text = v.ToString();
            bool changed = row.Cells[3].Value is string old && old != "" && old != text;
            row.Cells[3].Value = text;
            row.Cells[4].Value = p.Meaning?.Invoke(v) ?? "";
            if (changed || row.Cells[5].Value is "")
                row.Cells[5].Value = DateTime.Now.ToString("HH:mm:ss");
            row.DefaultCellStyle.BackColor = changed ? Changed : Color.Empty;
        }
    }

    void Confirm(PlcCommand cmd, ushort param, string what)
    {
        if (MessageBox.Show(this, $"{what}\n실행할까요?", PlcCommandText.Name(cmd), MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
            CommandRequested?.Invoke(cmd, param);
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

    void OnUnloadClick()
    {
        if (unloadLot.SelectedItem is not string item || !ushort.TryParse(item.Split(' ')[1], out ushort lot))
        {
            ShowError("출고할 로트를 고르세요");
            return;
        }
        Confirm(PlcCommand.Unload, lot, $"로트 {lot}을(를) 출고합니다.");
    }

    void OnReadClick()
    {
        var area = (ModbusArea)readArea.SelectedItem!;
        if (!ushort.TryParse(readStart.Text, out ushort a))
        {
            ShowError("시작 주소는 0~65535");
            return;
        }
        int max = area is ModbusArea.Coil or ModbusArea.Discrete ? 2000 : 125; // Modbus 1회 최대 개수
        if (!ushort.TryParse(readCount.Text, out ushort n) || n < 1 || n > max || a + n > 65536)
        {
            ShowError($"개수는 1~{max}");
            return;
        }
        error.Text = "";
        readResult.Text = "읽는 중...";
        ReadRequested?.Invoke(area, a, n);
    }

    void OnWriteClick()
    {
        const int lo = PlcMap.HmiStart, hi = PlcMap.HmiStart + PlcMap.HmiCount - 1;
        if (!ushort.TryParse(writeAddr.Text, out ushort a) || a < lo || a > hi)
        {
            ShowError($"주소는 {lo}~{hi} (Holding {40001 + lo}~{40001 + hi})");
            return;
        }
        if (!ushort.TryParse(writeValue.Text, out ushort v))
        {
            ShowError("값은 0~65535");
            return;
        }
        error.Text = "";
        if (MessageBox.Show(this, $"Holding {40001 + a} ← {v}\n쓸까요?", "직접 쓰기", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK)
            WriteRequested?.Invoke(a, v);
    }

    TabPage RunTab()
    {
        var plant = new Label
        {
            Dock = DockStyle.Fill,
            Text = "설비 모식도 (WBS 8.1에서 구현)",
            TextAlign = ContentAlignment.MiddleCenter,
            BorderStyle = BorderStyle.FixedSingle,
            ForeColor = Theme.Muted,
        };
        var stagePanel = Stack(stage, stageBar, steps, updated);
        var counts = Flow(Card("합격 · 오늘", pass), Card("불량·미등록 · 오늘", fail));
        var buttons = Flow(start, stop, home, new Label { Width = 40 }, Stack(estop, new Label { Text = "안전 회로 아님", AutoSize = true, ForeColor = Theme.Muted }));
        foreach (var (k, h) in new[] { ("t", "발생"), ("c", "코드"), ("x", "내용"), ("a", "확인"), ("r", "해제") })
            recent.Columns.Add(k, h);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4, Padding = new Padding(8) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        grid.Controls.Add(plant, 0, 0);
        grid.SetColumnSpan(plant, 2);
        grid.Controls.Add(stagePanel, 0, 1);
        grid.Controls.Add(counts, 1, 1);
        grid.Controls.Add(buttons, 0, 2);
        grid.SetColumnSpan(buttons, 2);
        grid.Controls.Add(recent, 0, 3);
        grid.SetColumnSpan(recent, 2);
        return Page("운전", grid);
    }

    TabPage AlarmTab()
    {
        foreach (var (k, h) in new[] { ("s", "상태"), ("t", "발생"), ("c", "코드"), ("l", "등급"), ("x", "내용"), ("st", "단계"), ("act", "조치"), ("a", "확인"), ("r", "해제"), ("d", "정지 시간") })
            alarmGrid.Columns.Add(k, h);
        var ackAll = new Button { Text = "모두 확인", AutoSize = true };
        ackAll.Click += (_, _) => AlarmAckRequested?.Invoke();
        var top = Bar(DockStyle.Top);
        top.Controls.AddRange([ackAll, alarmSummary]);
        var page = Page("알람", alarmGrid);
        page.Controls.Add(top);
        return page;
    }

    TabPage StockTab()
    {
        var cells = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2, Padding = new Padding(8) };
        for (int i = 0; i < 3; i++)
            cells.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3F));
        for (int i = 0; i < 2; i++)
            cells.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        for (int i = 0; i < racks.Length; i++)
        {
            racks[i] = new Label
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(6),
                BorderStyle = BorderStyle.FixedSingle,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font(DefaultFont.FontFamily, 12F),
                Text = $"랙 {i + 1}",
            };
            cells.Controls.Add(racks[i], i % 3, i / 3);
        }
        unloadLot.SelectedIndexChanged += (_, _) => Lock(status);
        var bottom = Bar(DockStyle.Bottom);
        bottom.Height = 60;
        bottom.Controls.AddRange([Caption("출고 로트"), unloadLot, unload, stockSummary]);
        var page = Page("재고", cells);
        page.Controls.Add(bottom);
        return page;
    }

    TabPage CommTab()
    {
        foreach (var (k, h) in new[] { ("area", "영역"), ("addr", "주소"), ("name", "변수"), ("v", "값"), ("m", "의미"), ("t", "갱신") })
            monitor.Columns.Add(k, h);
        monitor.Columns["m"]!.FillWeight = 250;
        monitor.Font = Theme.Mono;
        view.Items.AddRange(["전체", "PLC → HMI (Input)", "HMI → PLC (Holding)"]);
        view.SelectedIndex = 0;
        readArea.Items.AddRange([ModbusArea.Holding, ModbusArea.Input, ModbusArea.Coil, ModbusArea.Discrete]);
        readArea.SelectedIndex = 0;

        var top = Bar(DockStyle.Top);
        top.Controls.AddRange([Caption("보기"), view]);
        var readBar = Bar(DockStyle.Bottom);
        readBar.Controls.AddRange([Caption("직접 읽기"), readArea, Caption("시작"), readStart, Caption("개수"), readCount, read, readResult]);
        var writeBar = Bar(DockStyle.Bottom);
        writeBar.Controls.AddRange([Caption("직접 쓰기 Holding"), Caption("주소"), writeAddr, Caption("값"), writeValue, write,
            new Label { Text = "쓰기 전 확인 · 운전 중 잠금", AutoSize = true, ForeColor = Theme.Muted, Padding = new Padding(8, 6, 0, 0) }]);
        FillMonitor(); // 연결 전에도 주소·변수 목록은 보이게
        var page = Page("통신", monitor);
        page.Controls.Add(top);
        page.Controls.Add(readBar);
        page.Controls.Add(writeBar);
        return page;
    }

    static TabPage Page(string text, Control fill)
    {
        var page = new TabPage(text) { BackColor = Theme.Background };
        page.Controls.Add(fill);
        return page;
    }

    static DataGridView Grid() => new DataGridView()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
    }.NoAutoSelect();

    // 터치 패널 고려 최소 44px
    static Button Big(string text) => new() { Text = text, MinimumSize = new Size(110, 44), AutoSize = true };

    static Control Card(string caption, Label value)
    {
        var c = Stack(new Label { Text = caption, AutoSize = true, ForeColor = Theme.Muted }, value);
        c.BackColor = Theme.Sidebar;
        c.Padding = new Padding(10, 6, 10, 6);
        c.Margin = new Padding(4);
        return c;
    }

    static FlowLayoutPanel Stack(params Control[] items)
    {
        var p = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        p.Controls.AddRange(items);
        return p;
    }

    static FlowLayoutPanel Flow(params Control[] items)
    {
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        p.Controls.AddRange(items);
        return p;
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

static class GridExtensions
{
    // 행을 채울 때 첫 행이 자동 선택돼 강조되는 것을 막음 (사용자가 클릭한 선택은 유지)
    public static DataGridView NoAutoSelect(this DataGridView g)
    {
        g.SelectionChanged += (_, _) => { if (!g.Focused && g.SelectedRows.Count > 0) g.ClearSelection(); };
        return g;
    }
}
