namespace Hmi.App;

static class UiPost
{
    // 백그라운드 스레드 → UI 스레드. 핸들 없거나 닫히는 중이면 무시.
    public static void Run(Control control, Action action)
    {
        if (!control.IsHandleCreated || control.IsDisposed)
            return;
        try
        {
            control.BeginInvoke(action);
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
        {
            // 창 닫히는 중
        }
    }
}
