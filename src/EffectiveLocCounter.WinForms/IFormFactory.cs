namespace EffectiveLocCounter.WinForms;

/// <summary>
/// ルート ServiceProvider による IDisposable 追跡リークを避けて Form を生成するファクトリ。
/// </summary>
public interface IFormFactory
{
    TForm Create<TForm>(params object[] parameters) where TForm : Form;
}
