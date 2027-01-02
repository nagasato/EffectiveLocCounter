using System.Runtime.CompilerServices;
using System.Text;

namespace EffectiveLocCounter.Tests.TestSupport;

/// <summary>
/// テストアセンブリロード時に Shift_JIS などのコードページエンコーディングプロバイダを 1 回だけ登録する。
/// </summary>
internal static class TestEncodingInitializer
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }
}
