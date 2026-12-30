using Microsoft.Extensions.DependencyInjection;

namespace EffectiveLocCounter.WinForms;

/// <summary>
/// ActivatorUtilities.CreateInstance を用いて DI 依存を注入した Form を生成する。
/// </summary>
internal sealed class FormFactory : IFormFactory
{
    private readonly IServiceProvider _serviceProvider;

    public FormFactory(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public TForm Create<TForm>(params object[] parameters) where TForm : Form
        => ActivatorUtilities.CreateInstance<TForm>(_serviceProvider, parameters);
}
