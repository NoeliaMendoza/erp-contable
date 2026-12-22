using System.Text.Json;
using ERP.Frontend.Shared.Mvvm;

namespace ERP.UnitTests.Frontend;

public sealed class ViewModelBaseTests
{
    [Fact]
    public async Task Respuesta_con_formato_inesperado_muestra_error_sin_cerrar_la_aplicacion()
    {
        var viewModel = new ProbeViewModel();

        await viewModel.RunWithAsync(() => throw new JsonException("Cannot get the value of a token type 'Number' as a string."));

        Assert.False(viewModel.IsBusy);
        Assert.Equal("La respuesta del servidor no tiene el formato esperado. Actualice Orvix o avise al administrador.",
            viewModel.ErrorMessage);
    }

    [Fact]
    public async Task Operacion_exitosa_limpia_el_error_anterior()
    {
        var viewModel = new ProbeViewModel { ErrorMessage = "Error anterior" };

        await viewModel.RunWithAsync(() => Task.CompletedTask);

        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.IsBusy);
    }

    private sealed class ProbeViewModel : ViewModelBase
    {
        public Task RunWithAsync(Func<Task> operation) => RunAsync(operation);
    }
}
