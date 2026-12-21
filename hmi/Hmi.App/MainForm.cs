using Hmi.Ap.Presenter;

namespace Hmi.App;

// 빈 메인 창. 화면 구성·Presenter 연결은 WBS 작업에서 추가.
public sealed class MainForm : Form, IView
{
    public MainForm(string title)
    {
        Text = title;
        ClientSize = new Size(1024, 640);
        StartPosition = FormStartPosition.CenterScreen;
        Theme.Apply(this);
    }

    public void Post(Action action) => UiPost.Run(this, action);
}
