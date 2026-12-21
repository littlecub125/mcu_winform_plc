using Hmi.Ap.Presenter;
using Xunit;

namespace Hmi.Tests;

public class LayeringTests
{
    static readonly string[] UiAssemblies = ["System.Windows.Forms", "System.Windows.Forms.Primitives", "PresentationCore", "PresentationFramework", "WindowsBase"];

    // Core는 net10.0이라 컴파일러가 막지만, 누가 TFM을 -windows로 바꾸면 여기서 잡힘
    [Fact]
    public void Core_DoesNotReferenceUiAssemblies()
    {
        var core = typeof(IView).Assembly;
        var offenders = core.GetReferencedAssemblies()
            .Select(a => a.Name)
            .Where(n => UiAssemblies.Contains(n))
            .ToList();

        Assert.Equal("Hmi.Core", core.GetName().Name);
        Assert.True(offenders.Count == 0, "Core의 UI 어셈블리 참조 금지 위반: " + string.Join(", ", offenders));
    }
}
