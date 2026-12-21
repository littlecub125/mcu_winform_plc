namespace Hmi.Ap.Presenter;

public interface IView
{
    // UI 스레드에서 실행. 창 핸들 없거나 닫힌 뒤엔 무시.
    void Post(Action action);
}
