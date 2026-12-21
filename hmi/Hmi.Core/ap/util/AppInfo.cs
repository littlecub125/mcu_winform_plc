using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Hmi.Ap.Util;

// 시작 시 기록하는 실행 환경 (deployment.md "버전"). Version = InformationalVersion (예: 0.3.0+abc1234)
public sealed record AppInfo(string Version, string Os, string Dotnet)
{
    public static AppInfo Current { get; } = new(
        (Assembly.GetEntryAssembly() ?? typeof(AppInfo).Assembly).GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0",
        RuntimeInformation.OSDescription,
        RuntimeInformation.FrameworkDescription);

    // 화면용 짧은 버전 (git 해시 7자리까지)
    public string ShortVersion => Version.IndexOf('+') is var i and >= 0 && Version.Length > i + 8 ? Version[..(i + 8)] : Version;

    // 로그·DB에는 원문 대신 해시 (settings.json 비밀값 때문, logging-settings.md)
    public static string Hash(string path)
    {
        try
        {
            return File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))[..8].ToLowerInvariant() : "none";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "unreadable";
        }
    }

    // logging-settings.md 시작 첫 줄 (세션 ID는 3b DB 단계에서)
    public string StartLine(string settingsPath, IEnumerable<string> boardFiles) =>
        $"START app={Version} os={Os} dotnet={Dotnet} settings={Hash(settingsPath)} boards={string.Join(',', boardFiles.Select(f => $"{Path.GetFileName(f)}:{Hash(f)}"))}";
}
