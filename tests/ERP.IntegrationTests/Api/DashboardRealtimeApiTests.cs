using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Threading.Channels;
using ERP.DbMigrator;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Platform.Dtos;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace ERP.IntegrationTests.Api;

[Collection(PostgresCollection.Name)]
public sealed class DashboardRealtimeApiTests(PostgresFixture db)
{
    private static readonly Guid Andina = DevelopmentSeeder.TenantAndinaId;
    private static readonly Guid Pacifico = DevelopmentSeeder.TenantPacificoId;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WebSocket_publica_despues_del_commit_y_solo_a_miembros_de_la_empresa()
    {
        await using var api = new ErpApiFactory(db);
        var ana = await new OidcTestClient(api).LoginNativeAsync(DevelopmentSeeder.AnaEmail, db.DemoPassword, Ct);
        var bruno = await new OidcTestClient(api).LoginNativeAsync(DevelopmentSeeder.BrunoEmail, db.DemoPassword, Ct);
        await using var andina = Connect(api, ana.AccessToken, Andina);
        await using var pacifico = Connect(api, bruno.AccessToken, Pacifico);
        var andinaEvents = Events(andina);
        var pacificoEvents = Events(pacifico);
        await andina.StartAsync(Ct);
        await pacifico.StartAsync(Ct);
        await andina.InvokeAsync("Subscribe", Andina, Ct);
        await pacifico.InvokeAsync("Subscribe", Pacifico, Ct);
        await Assert.ThrowsAsync<HubException>(() => andina.InvokeAsync("Subscribe", Pacifico, Ct));

        using var andinaHttp = OidcTestClient.Api(api, ana.AccessToken, Andina);
        using var pacificoHttp = OidcTestClient.Api(api, bruno.AccessToken, Pacifico);
        var before = await CountBranchesAsync(andinaHttp);
        await CreateBranchAsync(pacificoHttp);
        Assert.Equal((Pacifico, "platform"), await NextAsync(pacificoEvents));
        Assert.Equal(before, await CountBranchesAsync(andinaHttp));
        await AssertNoEventAsync(andinaEvents);

        // Otra sesión confirma la operación. En cuanto llega el evento, una consulta independiente ya ve el registro.
        var author = await new OidcTestClient(api).LoginNativeAsync(DevelopmentSeeder.AnaEmail, db.DemoPassword, Ct);
        using var authorHttp = OidcTestClient.Api(api, author.AccessToken, Andina);
        var write = CreateBranchAsync(authorHttp);
        Assert.Equal((Andina, "platform"), await NextAsync(andinaEvents));
        Assert.Equal(before + 1, await CountBranchesAsync(andinaHttp));
        await write;
        await AssertNoEventAsync(pacificoEvents);

        await CreateInventoryUnitAsync(pacificoHttp);
        Assert.Equal((Pacifico, "inventory"), await NextAsync(pacificoEvents));
        await AssertNoEventAsync(andinaEvents);

        var unit = await CreateInventoryUnitAsync(authorHttp);
        Assert.Equal((Andina, "inventory"), await NextAsync(andinaEvents));
        var sku = $"WS{Guid.NewGuid():N}"[..12];
        var createProduct = authorHttp.PostAsJsonAsync("/api/v1/products",
            new SaveProductRequest(sku, "Artículo de prueba WebSocket", "Product", unit.Id, 5m, "Standard"), Ct);
        Assert.Equal((Andina, "inventory"), await NextAsync(andinaEvents));
        using var product = await createProduct;
        Assert.Equal(HttpStatusCode.Created, product.StatusCode);
        var saved = (await product.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;
        var refreshed = await andinaHttp.GetFromJsonAsync<ProductResponse>($"/api/v1/products/{saved.Id}", Ct);
        Assert.Equal(saved.Sku, refreshed?.Sku);
        await AssertNoEventAsync(pacificoEvents);

        await using var forbidden = Connect(api, ana.AccessToken, Pacifico);
        await Assert.ThrowsAsync<InvalidOperationException>(() => forbidden.StartAsync(Ct));
    }

    [Fact]
    public async Task WebSocket_reconecta_resuscribe_y_lee_lo_confirmado_durante_la_desconexion()
    {
        await using var api = new ErpApiFactory(db);
        var ana = await new OidcTestClient(api).LoginNativeAsync(DevelopmentSeeder.AnaEmail, db.DemoPassword, Ct);
        using var http = OidcTestClient.Api(api, ana.AccessToken, Andina);
        var allowReconnect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconnecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reloaded = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        WebSocket? firstSocket = null;
        await using var connection = Connect(api, ana.AccessToken, Andina, async (socket, ct) =>
        {
            if (firstSocket is null)
                firstSocket = socket;
            else
                await allowReconnect.Task.WaitAsync(ct);
        });
        var events = Events(connection);
        connection.Reconnecting += _ =>
        {
            reconnecting.TrySetResult();
            return Task.CompletedTask;
        };
        connection.Reconnected += async _ =>
        {
            try
            {
                await connection.InvokeAsync("Subscribe", Andina, Ct);
                reloaded.TrySetResult(await CountBranchesAsync(http));
            }
            catch (Exception error)
            {
                reloaded.TrySetException(error);
            }
        };
        await connection.StartAsync(Ct);
        await connection.InvokeAsync("Subscribe", Andina, Ct);
        var before = await CountBranchesAsync(http);
        firstSocket!.Abort();
        try
        {
            await reconnecting.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            await CreateBranchAsync(http);
            allowReconnect.TrySetResult();
            Assert.Equal(before + 1, await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct));
            await CreateBranchAsync(http);
            Assert.Equal((Andina, "platform"), await NextAsync(events));
            Assert.Equal(before + 2, await CountBranchesAsync(http));
        }
        finally
        {
            allowReconnect.TrySetResult();
        }
    }

    private static HubConnection Connect(ErpApiFactory api, string token, Guid tenant,
        Func<WebSocket, CancellationToken, Task>? trackSocket = null) =>
        new HubConnectionBuilder().WithUrl(new Uri("https://localhost/hubs/dashboard"), options =>
        {
            options.Transports = HttpTransportType.WebSockets;
            options.SkipNegotiation = true;
            options.WebSocketFactory = async (context, ct) =>
            {
                var client = api.Server.CreateWebSocketClient();
                client.ConfigureRequest = request =>
                {
                    request.Headers.Authorization = $"Bearer {token}";
                    request.Headers["X-Tenant-Id"] = tenant.ToString("D");
                };
                var socket = await client.ConnectAsync(context.Uri, ct);
                if (trackSocket is not null)
                    await trackSocket(socket, ct);
                return socket;
            };
        }).WithAutomaticReconnect().Build();

    private static Channel<(Guid Tenant, string Area)> Events(HubConnection connection)
    {
        var channel = Channel.CreateUnbounded<(Guid, string)>();
        connection.On<Guid, string>("DashboardChanged", (tenant, area) => channel.Writer.TryWrite((tenant, area)));
        return channel;
    }

    private static async Task<(Guid, string)> NextAsync(Channel<(Guid Tenant, string Area)> channel) =>
        await channel.Reader.ReadAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct);

    private static async Task AssertNoEventAsync(Channel<(Guid Tenant, string Area)> channel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(400));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => channel.Reader.ReadAsync(timeout.Token).AsTask());
    }

    private static async Task<int> CountBranchesAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<BranchResponse[]>("/api/v1/tenant/branches", Ct))!.Length;

    private static async Task CreateBranchAsync(HttpClient client)
    {
        var code = $"WS{Guid.NewGuid():N}"[..12];
        using var response = await client.PostAsJsonAsync("/api/v1/tenant/branches",
            new CreateBranchRequest(code, "Sucursal de prueba WebSocket", null, "Quito"), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<UnitResponse> CreateInventoryUnitAsync(HttpClient client)
    {
        var code = $"WS{Guid.NewGuid():N}"[..8];
        using var response = await client.PostAsJsonAsync("/api/v1/units", new SaveUnitRequest(code, "Unidad WebSocket"), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<UnitResponse>(Ct))!;
    }
}
