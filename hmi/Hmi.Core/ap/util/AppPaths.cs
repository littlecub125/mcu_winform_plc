namespace Hmi.Ap.Util;

// 실행 환경 경로 (설정·로그·데이터는 ProgramData)
public sealed record AppPaths(string Root)
{
    public static AppPaths Default { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RwhHmi"));

    public string Logs => Path.Combine(Root, "logs");
    public string Data => Path.Combine(Root, "data");
}
