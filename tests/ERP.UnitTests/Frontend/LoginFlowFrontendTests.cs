using System.Net;
using ERP.Frontend.Modules.Platform.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;
using ERP.Frontend.Shell;
using static ERP.UnitTests.Frontend.OperationsDashboardFrontendTests;

namespace ERP.UnitTests.Frontend;

public sealed class LoginFlowFrontendTests
{
    private static readonly Guid Andina = Guid.Parse("0195a000-0000-7000-8000-00000000a001");
    private static readonly Guid Pacifico = Guid.Parse("0195a000-0000-7000-8000-00000000a002");

    private sealed class Navigator : INavigator
    {
        public ViewModelBase? Current { get; private set; }
        public void NavigateTo(ViewModelBase page) => Current = page;
    }

    private sealed class ScriptedAuth(Func<CancellationToken, Task<SignInResult>> signIn) : IAuthenticationService
    {
        public bool IsAuthenticated { get; set; } = true;
        public int SignOuts { get; private set; }

        public event EventHandler<SessionEndedEventArgs>? SessionEnded
        {
            add { }
            remove { }
        }

        public Task<SignInResult> SignInAsync(string email, string password, CancellationToken cancellationToken) => signIn(cancellationToken);

        public Task SignOutAsync(CancellationToken cancellationToken)
        {
            SignOuts++;
            return Task.CompletedTask;
        }
    }

    private static (PageFactory Pages, SessionState Session, Navigator Navigator) Create(
        IAuthenticationService auth, Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        var session = new SessionState();
        var handler = new SessionHeadersHandler(session) { InnerHandler = new StubHandler(responder) };
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        var navigator = new Navigator();
        var pages = new PageFactory(api, session, auth, realtime: null) { Navigator = navigator };
        return (pages, session, navigator);
    }

    private static HttpResponseMessage Profile(HttpRequestMessage request, params (Guid Id, string Name)[] memberships) =>
        request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/me" => Json(HttpStatusCode.OK, $$"""
                { "userId": "{{Guid.NewGuid()}}", "email": "ana.admin@demo.local", "displayName": "Ana Administradora",
                  "memberships": [{{string.Join(",", memberships.Select(m => $$"""{ "tenantId": "{{m.Id}}", "tenantName": "{{m.Name}}" }"""))}}] }
                """),
            "/api/v1/tenant/current" => Json(HttpStatusCode.OK, $$"""
                { "tenantId": "{{Andina}}", "name": "Comercial Andina", "status": "Active",
                  "enabledFeatures": ["sales"], "myPermissions": ["sales.invoices.read"] }
                """),
            _ => RespondHealthy(request),
        };

    [Fact]
    public async Task Crear_cuenta_registra_la_empresa_y_entra_con_el_mismo_correo()
    {
        string? body = null;
        var auth = new ScriptedAuth(_ => Task.FromResult(new SignInResult(SignInStatus.Succeeded, null)));
        var (pages, session, navigator) = Create(auth, request =>
        {
            if (request.RequestUri!.AbsolutePath == "/account/register")
            {
                body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return Json(HttpStatusCode.Created, $$"""
                    { "userId": "{{Guid.NewGuid()}}", "tenantId": "{{Andina}}", "email": "rosa@espiga.ec", "companyName": "Panadería La Espiga" }
                    """);
            }

            return Profile(request, (Andina, "Panadería La Espiga"));
        });
        var login = pages.Login();

        login.ShowRegisterCommand.Execute(null);
        Assert.True(login.IsRegistering);
        await login.RegisterCommand.ExecuteAsync(null);
        Assert.Equal("Complete su nombre, correo, contraseña, el nombre de su empresa y el RUC.", login.ErrorMessage);

        login.DisplayName = " Rosa Andrade ";
        login.Email = "rosa@espiga.ec";
        login.Password = "Emprende2026";
        login.CompanyName = "Panadería La Espiga";
        login.Ruc = "1712345678001";
        await login.RegisterCommand.ExecuteAsync(null);

        Assert.Contains("\"displayName\":\"Rosa Andrade\"", body, StringComparison.Ordinal);
        Assert.Contains("\"city\":null", body, StringComparison.Ordinal);
        Assert.False(login.IsRegistering);
        Assert.Equal(string.Empty, login.Ruc);
        Assert.IsType<ShellViewModel>(navigator.Current);
        Assert.Equal(Andina, session.TenantId);

        login.ShowRegisterCommand.Execute(null);
        login.ShowSignInCommand.Execute(null);
        Assert.False(login.IsRegistering);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "Ya existe una cuenta con ese correo. Inicie sesión o use otro correo.")]
    [InlineData(HttpStatusCode.TooManyRequests, "Se hicieron demasiados registros desde este equipo. Espere unos minutos e intente de nuevo.")]
    public async Task Crear_cuenta_rechazada_muestra_el_motivo_y_no_entra(HttpStatusCode status, string message)
    {
        var (pages, _, navigator) = Create(new StubAuth(), _ => Json(status, status == HttpStatusCode.Conflict
            ? """{ "title": "Conflicto", "detail": "Ya existe una cuenta con ese correo. Inicie sesión o use otro correo." }"""
            : "{}"));
        var login = pages.Login();
        login.ShowRegisterCommand.Execute(null);
        login.DisplayName = "Rosa Andrade";
        login.Email = "rosa@espiga.ec";
        login.Password = "Emprende2026";
        login.CompanyName = "Panadería La Espiga";
        login.Ruc = "1712345678001";
        login.City = "Quito";

        await login.RegisterCommand.ExecuteAsync(null);

        Assert.Equal(message, login.ErrorMessage);
        Assert.True(login.IsRegistering);
        Assert.False(login.IsBusy);
        Assert.Null(navigator.Current);
    }

    [Fact]
    public async Task Inicio_de_sesion_exige_correo_y_contrasena()
    {
        var (pages, _, _) = Create(new StubAuth(), RespondHealthy);
        var login = pages.Login("Sesión cerrada.");
        Assert.Equal("Sesión cerrada.", login.Notice);

        await login.SignInCommand.ExecuteAsync(null);

        Assert.Equal("Ingrese su correo y su contraseña.", login.ErrorMessage);
        Assert.Null(login.Notice);
    }

    [Theory]
    [InlineData(SignInStatus.Cancelled, "Cancelado por el usuario.", true)]
    [InlineData(SignInStatus.Failed, "Credenciales inválidas.", false)]
    public async Task Inicio_de_sesion_rechazado_o_cancelado_informa_y_limpia_la_contrasena(SignInStatus status, string message, bool isNotice)
    {
        var auth = new ScriptedAuth(_ => Task.FromResult(new SignInResult(status, message)));
        var (pages, _, navigator) = Create(auth, RespondHealthy);
        var login = pages.Login();
        login.Email = " ana.admin@demo.local ";
        login.Password = "secreto";

        await login.SignInCommand.ExecuteAsync(null);

        Assert.Equal(message, isNotice ? login.Notice : login.ErrorMessage);
        Assert.Equal(string.Empty, login.Password);
        Assert.False(login.IsBusy);
        Assert.Null(navigator.Current);
    }

    [Fact]
    public async Task Con_una_sola_empresa_entra_directo_al_area_de_trabajo()
    {
        var (pages, session, navigator) = Create(new StubAuth(), request => Profile(request, (Andina, "Comercial Andina")));
        var login = pages.Login();
        login.Email = "ana.admin@demo.local";
        login.Password = "secreto";

        await login.SignInCommand.ExecuteAsync(null);

        Assert.IsType<ShellViewModel>(navigator.Current);
        Assert.Equal(Andina, session.TenantId);
        Assert.Equal("Ana Administradora", session.DisplayName);
    }

    [Fact]
    public async Task Con_varias_empresas_pide_elegir_y_luego_permite_cerrar_sesion()
    {
        var auth = new ScriptedAuth(_ => Task.FromResult(SignInResult.Success));
        var (pages, session, navigator) = Create(auth, request => Profile(request, (Andina, "Comercial Andina"), (Pacifico, "Pacífico")));
        var login = pages.Login();
        login.Email = "ana.admin@demo.local";
        login.Password = "secreto";

        await login.SignInCommand.ExecuteAsync(null);

        var selection = Assert.IsType<TenantSelectionViewModel>(navigator.Current);
        Assert.Equal("ana.admin@demo.local", selection.AccountEmail);
        Assert.True(selection.HasCompanies);
        Assert.Null(selection.Selected);
        Assert.False(selection.EnterCommand.CanExecute(null));

        selection.Selected = selection.Memberships[0];
        await selection.EnterCommand.ExecuteAsync(null);
        Assert.IsType<ShellViewModel>(navigator.Current);

        await selection.SignOutCommand.ExecuteAsync(null);
        var back = Assert.IsType<LoginViewModel>(navigator.Current);
        Assert.Equal("Sesión cerrada.", back.Notice);
        Assert.Equal(1, auth.SignOuts);
        Assert.Null(session.TenantId);
    }

    [Fact]
    public async Task Error_al_consultar_la_empresa_deja_la_sesion_sin_empresa()
    {
        var (pages, session, navigator) = Create(new StubAuth(), request => request.RequestUri!.AbsolutePath == "/api/v1/tenant/current"
            ? Json(HttpStatusCode.Forbidden, """{ "title": "Sin acceso", "status": 403 }""")
            : Profile(request, (Andina, "Comercial Andina"), (Pacifico, "Pacífico")));
        session.SignIn("ana.admin@demo.local");
        var profile = new MyProfile(Guid.NewGuid(), "ana.admin@demo.local", "Ana", [new Membership(Andina, "Comercial Andina")]);
        var selection = pages.TenantSelection(profile);

        Assert.False(await selection.TryEnterSelectedAsync(CancellationToken.None));
        Assert.Null(session.TenantId);
        Assert.Null(navigator.Current);
        Assert.NotNull(selection.ErrorMessage);
    }

    [Fact]
    public async Task Error_de_perfil_o_cancelacion_cierra_la_sesion_iniciada()
    {
        var auth = new ScriptedAuth(_ => Task.FromResult(SignInResult.Success));
        var (pages, _, _) = Create(auth, request => request.RequestUri!.AbsolutePath == "/api/v1/me"
            ? Json(HttpStatusCode.InternalServerError, """{ "title": "Perfil no disponible", "status": 500 }""")
            : RespondHealthy(request));
        var login = pages.Login();
        login.Email = "ana.admin@demo.local";
        login.Password = "secreto";
        await login.SignInCommand.ExecuteAsync(null);
        Assert.NotNull(login.ErrorMessage);
        Assert.Equal(1, auth.SignOuts);

        var release = new TaskCompletionSource<SignInResult>();
        var slow = new ScriptedAuth(async ct =>
        {
            await using var _ = ct.Register(() => release.TrySetCanceled(ct));
            return await release.Task;
        });
        var (slowPages, _, _) = Create(slow, RespondHealthy);
        var cancelled = slowPages.Login();
        cancelled.Email = "ana.admin@demo.local";
        cancelled.Password = "secreto";
        var running = cancelled.SignInCommand.ExecuteAsync(null);
        Assert.True(cancelled.IsBusy);
        cancelled.CancelSignInCommand.Execute(null);
        await running;

        Assert.Equal("Inicio de sesión cancelado.", cancelled.Notice);
        Assert.Equal(1, slow.SignOuts);
    }

    [Fact]
    public async Task Sucursales_validan_el_formulario_y_agregan_la_creada()
    {
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(Andina, "Comercial Andina");
        session.SetTenantDetails(["platform.branches.manage", "platform.branches.read"], ["platform"]);
        var handler = new SessionHeadersHandler(session)
        {
            InnerHandler = new StubHandler(request => request.Method == HttpMethod.Post
                ? Json(HttpStatusCode.Created, """{ "id": "0195a000-0000-7000-8000-00000000d499", "code": "NORTE", "name": "Sucursal Norte", "address": null, "city": "Quito", "isActive": true }""")
                : Json(HttpStatusCode.OK, "[]")),
        };
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        var branches = new BranchesViewModel(api, session);

        await branches.LoadCommand.ExecuteAsync(null);
        Assert.True(branches.IsEmpty);
        Assert.Empty(branches.BranchesPage.Items);

        await branches.CreateCommand.ExecuteAsync(null);
        Assert.Equal("Escriba el código de la sucursal.", branches.NewCodeError);
        Assert.Equal("Escriba el nombre de la sucursal.", branches.NewNameError);

        branches.NewCode = " NORTE ";
        branches.NewName = " Sucursal Norte ";
        Assert.Null(branches.NewCodeError);
        Assert.Null(branches.NewNameError);
        await branches.CreateCommand.ExecuteAsync(null);

        Assert.Equal("Sucursal NORTE creada.", branches.SuccessMessage);
        Assert.True(branches.HasBranches);
        Assert.False(branches.IsEmpty);
        Assert.Equal(string.Empty, branches.NewCode);
    }
}
