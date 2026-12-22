using Hmi.Ap.Plc;
using Hmi.Ap.Presenter;
using Hmi.Ap.Util;
using Hmi.Hw.Driver;

namespace Hmi.App;

static class Program
{
    // PLC 통신 값 (config.json 도입 전까지 이곳 한 곳)
    const byte PlcUnit = 1;
    const ushort PlcInputStart = PlcMap.StatusStart, PlcInputCount = PlcMap.StatusCount; // IF-04
    const ushort PlcHoldingStart = PlcMap.HmiStart, PlcHoldingCount = PlcMap.HmiCount;   // IF-03
    // 끊김 판정 ≤ 주기 + 실패한도 × timeout × (1 + 재시도) = 200 + 3 × 200 = 800 ms (기준 1 s). PlcTimingTests와 같은 값
    const int PlcPollMs = 200, PlcTimeoutMs = 200, PlcRetries = 0, PlcFailLimit = 3;

    [STAThread]
    static void Main()
    {
        var paths = AppPaths.Default;
        Log.Configure(paths.Logs); // 첫 로그보다 먼저
        Log.DeleteOlderThan(30, DateTime.Now);
        RegisterGlobalHandlers();
        ApplicationConfiguration.Initialize();

        var info = AppInfo.Current;
        Log.Info($"START app={info.Version} os={info.Os} dotnet={info.Dotnet}");

        var form = new MainForm($"RWH HMI {info.ShortVersion}");
        _ = new PlcPresenter(form, (host, port) => new TcpTransport(host, port), PlcUnit,
            PlcInputStart, PlcInputCount, PlcHoldingStart, PlcHoldingCount,
            TimeSpan.FromMilliseconds(PlcPollMs), TimeSpan.FromMilliseconds(PlcTimeoutMs), PlcRetries, PlcFailLimit, hmiLink: true);
        Application.Run(form);

        Log.Info("종료");
        Log.FlushAsync().Wait(TimeSpan.FromSeconds(2));
    }

    // 처리 안 된 예외는 기록하고 계속 실행 (AppDomain 경우는 런타임이 종료)
    static void RegisterGlobalHandlers()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += Application_ThreadException;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
    }

    static bool errorDialogOpen;

    static void Application_ThreadException(object? sender, ThreadExceptionEventArgs e)
    {
        Log.Error($"처리 안 된 예외 (UI): {e.Exception}");
        if (errorDialogOpen)
            return; // 대화상자 모달 루프 안에서 같은 오류가 반복되면 창이 끝없이 쌓임 → 로그만
        errorDialogOpen = true;
        try
        {
            MessageBox.Show("오류가 기록되었습니다.", "오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            errorDialogOpen = false;
        }
    }

    static void CurrentDomain_UnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        Log.Error($"처리 안 된 예외 (종료): {e.ExceptionObject}");
        Log.FlushAsync().Wait(TimeSpan.FromSeconds(2)); // 프로세스가 곧 끝나므로 지금 기록
    }

    static void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Log.Error($"처리 안 된 예외 (Task): {e.Exception}");
        e.SetObserved();
    }
}
