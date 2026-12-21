namespace Hmi.App;

// 라이트 테마: 색·폰트를 한곳에. Apply가 하위 컨트롤을 종류별로 꾸밈 (화면 추가 시 자동 적용)
static class Theme
{
    public static readonly Color Background = Color.White;
    public static readonly Color Surface = Color.FromArgb(249, 250, 251);
    public static readonly Color Sidebar = Color.FromArgb(243, 244, 246);
    public static readonly Color Border = Color.FromArgb(229, 231, 235);
    public static readonly Color Text = Color.FromArgb(17, 24, 39);
    public static readonly Color Muted = Color.FromArgb(107, 114, 128);
    public static readonly Color Accent = Color.FromArgb(37, 99, 235);
    public static readonly Color AccentHover = Color.FromArgb(29, 78, 216);
    public static readonly Color AccentSoft = Color.FromArgb(219, 234, 254);
    public static readonly Color Hover = Color.FromArgb(243, 244, 246);
    public static readonly Color Success = Color.FromArgb(22, 163, 74);
    public static readonly Color Warning = Color.FromArgb(217, 119, 6);
    public static readonly Color Danger = Color.FromArgb(220, 38, 38);

    // 설치 안 된 폰트 이름은 조용히 다른 글꼴로 바뀌므로 있는 것만
    public static readonly Font Mono = new(
        FontFamily.Families.Any(f => f.Name == "Cascadia Mono") ? "Cascadia Mono" : "Consolas", 9F);

    // 주요 동작 버튼(연결·전송 등): 파란 채움. Apply는 Accent 배경 버튼을 건드리지 않음
    public static void Primary(Button b)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = AccentHover;
        b.FlatAppearance.MouseDownBackColor = AccentHover;
        b.BackColor = Accent;
        b.ForeColor = Color.White;
        b.Cursor = Cursors.Hand;
    }

    public static void Apply(Control root)
    {
        Style(root);
        foreach (Control c in root.Controls)
            Apply(c);
    }

    static void Style(Control c)
    {
        switch (c)
        {
            case Button b when b.BackColor == Accent:
                break; // Primary
            case Button b:
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderColor = Border;
                b.FlatAppearance.MouseOverBackColor = Hover;
                b.FlatAppearance.MouseDownBackColor = Border;
                b.BackColor = Background;
                b.ForeColor = Text;
                b.Cursor = Cursors.Hand;
                break;
            case TextBox t:
                t.BorderStyle = BorderStyle.FixedSingle;
                t.ForeColor = Text;
                if (t.ReadOnly && t.Multiline)
                    t.BackColor = Surface;
                break;
            case NumericUpDown n:
                n.BorderStyle = BorderStyle.FixedSingle;
                break;
            case CheckedListBox l:
                l.BorderStyle = BorderStyle.FixedSingle;
                break;
            case DataGridView g:
                Grid(g);
                break;
            case UserControl u:
                u.BackColor = Background;
                u.ForeColor = Text;
                break;
        }
    }

    static void Grid(DataGridView g)
    {
        g.BackgroundColor = Background;
        g.BorderStyle = BorderStyle.None;
        g.GridColor = Border;
        g.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        g.EnableHeadersVisualStyles = false;
        g.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        g.ColumnHeadersHeight = 34;
        g.ColumnHeadersDefaultCellStyle.BackColor = Surface;
        g.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
        g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Surface;
        g.ColumnHeadersDefaultCellStyle.Font = new Font(g.Font, FontStyle.Bold);
        g.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 0, 0);
        g.DefaultCellStyle.ForeColor = Text;
        g.DefaultCellStyle.SelectionBackColor = AccentSoft;
        g.DefaultCellStyle.SelectionForeColor = Text;
        g.DefaultCellStyle.Padding = new Padding(6, 0, 0, 0);
        g.AlternatingRowsDefaultCellStyle.BackColor = Surface;
        g.RowTemplate.Height = 30;
    }
}
