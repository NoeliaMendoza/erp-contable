using ERP.DbMigrator;
using ERP.IntegrationTests.Infrastructure;
using Npgsql;

namespace ERP.IntegrationTests.Security;

/// <summary>
/// RLS probado con el ROL RUNTIME REAL (erp_app) mediante SQL directo, sin pasar por EF ni la API.
/// Simula a alguien que obtuvo la conexión de la aplicación e intenta saltarse los filtros.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class RowLevelSecurityTests(PostgresFixture db)
{
    private static readonly Guid A = DevelopmentSeeder.TenantAndinaId;
    private static readonly Guid B = DevelopmentSeeder.TenantPacificoId;

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task El_rol_runtime_no_es_superusuario_ni_puede_eludir_RLS()
    {
        await using var conn = await OpenAsync(db.AppConnectionString);
        await using var cmd = new NpgsqlCommand("SELECT rolsuper, rolbypassrls FROM pg_roles WHERE rolname = current_user", conn);
        await using var reader = await cmd.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        Assert.False(reader.GetBoolean(0));
        Assert.False(reader.GetBoolean(1));
    }

    [Theory]
    [InlineData("platform.branches")]
    [InlineData("platform.taxpayers")]
    [InlineData("platform.roles")]
    [InlineData("platform.tenants")]
    [InlineData("platform.tenant_memberships")]
    [InlineData("platform.establishments")]
    [InlineData("inventory.units")]
    [InlineData("inventory.products")]
    [InlineData("inventory.categories")]
    [InlineData("inventory.warehouses")]
    [InlineData("inventory.stock_balances")]
    [InlineData("inventory.inventory_movements")]
    [InlineData("inventory.inventory_movement_lines")]
    [InlineData("inventory.physical_counts")]
    [InlineData("inventory.product_kit_components")]
    [InlineData("inventory.product_variant_attributes")]
    [InlineData("inventory.price_lists")]
    [InlineData("inventory.price_list_items")]
    [InlineData("sales.sale_line_components")]
    [InlineData("purchases.suppliers")]
    public async Task Sin_contexto_de_tenant_no_se_ve_ninguna_fila(string table)
    {
        await using var conn = await OpenAsync(db.AppConnectionString);
        Assert.Equal(0L, await ScalarAsync<long>(conn, null, $"SELECT count(*) FROM {table}"));
    }

    [Fact]
    public async Task Con_contexto_A_solo_se_ven_filas_de_A()
    {
        await using var conn = await OpenAsync(db.AppConnectionString);
        await using var tx = await conn.BeginTransactionAsync(Ct);
        await SetTenantAsync(conn, tx, A);

        var tenantsInBranches = await ScalarAsync<long>(conn, tx, "SELECT count(DISTINCT tenant_id) FROM platform.branches");
        var foreign = await ScalarAsync<long>(conn, tx, $"SELECT count(*) FROM platform.branches WHERE tenant_id = '{B}'");

        Assert.Equal(1L, tenantsInBranches);
        Assert.Equal(0L, foreign);
    }

    [Fact]
    public async Task Rls_de_proveedores_aisla_empresas_y_conserva_baja_logica()
    {
        await using var conn = await OpenAsync(db.AppConnectionString);
        await using var tx = await conn.BeginTransactionAsync(Ct);
        await SetTenantAsync(conn, tx, A);
        var id = Guid.NewGuid();
        var number = "RLS" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        await ExecuteAsync(conn, tx, $"""
            INSERT INTO purchases.suppliers (id, tenant_id, identification_type, identification_number, name, is_active, created_at_utc)
            VALUES ('{id}', '{A}', '06', '{number}', 'RLS Supplier', true, now())
            """);

        await SetTenantAsync(conn, tx, B);
        Assert.Equal(0L, await ScalarAsync<long>(conn, tx, $"SELECT count(*) FROM purchases.suppliers WHERE id = '{id}'"));
        Assert.Equal(0, await ExecuteAsync(conn, tx, $"UPDATE purchases.suppliers SET is_active = false WHERE id = '{id}'"));

        await SetTenantAsync(conn, tx, A);
        Assert.Equal(1L, await ScalarAsync<long>(conn, tx, $"SELECT count(*) FROM purchases.suppliers WHERE id = '{id}' AND is_active"));
        await tx.RollbackAsync(Ct);
    }

    [Fact]
    public async Task No_se_puede_insertar_en_otro_tenant()
    {
        await using var conn = await OpenAsync(db.AppConnectionString);
        await using var tx = await conn.BeginTransactionAsync(Ct);
        await SetTenantAsync(conn, tx, A);

        var ex = await Assert.ThrowsAsync<PostgresException>(() => ScalarAsync<int>(conn, tx, $"""
            INSERT INTO platform.branches (id, tenant_id, code, name, is_active, created_at_utc)
            VALUES (gen_random_uuid(), '{B}', 'HACK', 'Intrusa', true, now()) RETURNING 1
            """));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    [Fact]
    public async Task No_se_puede_modificar_ni_borrar_filas_de_otro_tenant()
    {
        await using var conn = await OpenAsync(db.AppConnectionString);
        await using var tx = await conn.BeginTransactionAsync(Ct);
        await SetTenantAsync(conn, tx, A);

        Assert.Equal(0, await ExecuteAsync(conn, tx, $"UPDATE platform.branches SET name = 'x' WHERE tenant_id = '{B}'"));
        Assert.Equal(0, await ExecuteAsync(conn, tx, $"DELETE FROM platform.taxpayers WHERE tenant_id = '{B}'"));
    }

    [Fact]
    public async Task La_base_impide_un_producto_con_unidad_de_otra_empresa()
    {
        await using var conn = await OpenAsync(db.AppConnectionString);
        await using var tx = await conn.BeginTransactionAsync(Ct);
        await SetTenantAsync(conn, tx, A);
        var unitOfA = await ScalarAsync<Guid>(conn, tx, "SELECT id FROM inventory.units LIMIT 1");

        // Ni siquiera con el contexto correcto se puede apuntar a la unidad de A desde una fila de B:
        // RLS rechaza tenant_id = B y la FK compuesta (tenant_id, unit_id) impediría el vínculo cruzado.
        var ex = await Assert.ThrowsAsync<PostgresException>(() => ScalarAsync<int>(conn, tx, $"""
            INSERT INTO inventory.products (id, tenant_id, sku, name, kind, unit_id, price, vat_treatment, tracks_inventory, is_active, created_at_utc)
            VALUES (gen_random_uuid(), '{B}', 'HACK', 'Intruso', 'Product', '{unitOfA}', 1, 'Standard', true, true, now()) RETURNING 1
            """));

        Assert.Contains(ex.SqlState, new[] { PostgresErrorCodes.InsufficientPrivilege, PostgresErrorCodes.ForeignKeyViolation });
    }

    [Fact]
    public async Task La_base_impide_asignar_la_categoria_de_otra_empresa()
    {
        await using var conn = await OpenAsync(db.AppConnectionString);
        await using var tx = await conn.BeginTransactionAsync(Ct);

        // Categoría de A creada con el contexto de A.
        await SetTenantAsync(conn, tx, A);
        var categoryOfA = await ScalarAsync<Guid>(conn, tx, $"""
            INSERT INTO inventory.categories (id, tenant_id, name, is_active, created_at_utc)
            VALUES (gen_random_uuid(), '{A}', 'Cat-' || gen_random_uuid(), true, now()) RETURNING id
            """);

        // Con el contexto de B, un producto de B no puede apuntar a esa categoría: la FK compuesta
        // (tenant_id, category_id) solo encuentra categorías de B.
        await SetTenantAsync(conn, tx, B);
        var unitOfB = await ScalarAsync<Guid>(conn, tx, $"""
            INSERT INTO inventory.units (id, tenant_id, code, name, is_active, created_at_utc)
            VALUES (gen_random_uuid(), '{B}', 'U' || substr(md5(random()::text), 1, 8), 'Unidad', true, now()) RETURNING id
            """);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => ScalarAsync<int>(conn, tx, $"""
            INSERT INTO inventory.products (id, tenant_id, sku, name, kind, unit_id, price, vat_treatment, tracks_inventory, category_id, is_active, created_at_utc)
            VALUES (gen_random_uuid(), '{B}', 'CAT-HACK', 'Intruso', 'Product', '{unitOfB}', 1, 'Standard', true, '{categoryOfA}', true, now()) RETURNING 1
            """));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, ex.SqlState);
    }

    [Fact]
    public async Task La_base_aplica_las_reglas_de_la_ficha_aunque_falle_el_codigo()
    {
        await using var conn = await OpenAsync(db.AppConnectionString);
        await using var tx = await conn.BeginTransactionAsync(Ct);
        await SetTenantAsync(conn, tx, A);
        var unitOfA = await ScalarAsync<Guid>(conn, tx, "SELECT id FROM inventory.units LIMIT 1");
        await ExecuteAsync(conn, tx, "SAVEPOINT s");

        string[] invalidValues =
        [
            "'Service', 'Standard', true, NULL",     // servicio con stock
            "'Product', 'Standard', false, 5",       // stock mínimo sin control
            "'Product', 'IVA12', true, NULL",        // IVA desconocido
        ];

        foreach (var values in invalidValues)
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(conn, tx, $"""
                INSERT INTO inventory.products (id, tenant_id, sku, name, unit_id, price, kind, vat_treatment, tracks_inventory, min_stock, is_active, created_at_utc)
                VALUES (gen_random_uuid(), '{A}', 'CK-' || substr(md5(random()::text), 1, 8), 'Regla', '{unitOfA}', 1, {values}, true, now())
                """));
            Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
            await ExecuteAsync(conn, tx, "ROLLBACK TO SAVEPOINT s");
        }
    }

    [Fact]
    public async Task Rls_y_restricciones_de_conteos_fisicos_aislan_empresas_e_impiden_borrado()
    {
        await using var conn = await OpenAsync(db.AppConnectionString);
        await using var tx = await conn.BeginTransactionAsync(Ct);
        await SetTenantAsync(conn, tx, A);

        var productOfA = await ScalarAsync<Guid>(conn, tx, "SELECT id FROM inventory.products WHERE kind = 'Product' LIMIT 1");
        var warehouseOfA = await ScalarAsync<Guid>(conn, tx, $"""
            INSERT INTO inventory.warehouses (id, tenant_id, code, name, is_default, is_active, created_at_utc)
            VALUES (gen_random_uuid(), '{A}', 'RLS-' || substr(md5(random()::text), 1, 6), 'Bodega RLS', false, true, now())
            RETURNING id
            """);
        var countId = Guid.NewGuid();
        await ExecuteAsync(conn, tx, $"""
            INSERT INTO inventory.physical_counts
                (id, tenant_id, warehouse_id, product_id, recorded, counted, unit_cost, balance_sequence, created_at)
            VALUES ('{countId}', '{A}', '{warehouseOfA}', '{productOfA}', 5, 7, 3, 0, now())
            """);

        // Otra empresa no ve ni modifica el conteo, ni puede enlazar bodega/producto de A.
        await SetTenantAsync(conn, tx, B);
        Assert.Equal(0L, await ScalarAsync<long>(conn, tx, $"SELECT count(*) FROM inventory.physical_counts WHERE id = '{countId}'"));
        Assert.Equal(0, await ExecuteAsync(conn, tx, $"UPDATE inventory.physical_counts SET counted = 0 WHERE id = '{countId}'"));

        await ExecuteAsync(conn, tx, "SAVEPOINT fk_b");
        var fkEx = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(conn, tx, $"""
            INSERT INTO inventory.physical_counts
                (id, tenant_id, warehouse_id, product_id, recorded, counted, unit_cost, balance_sequence, created_at)
            VALUES (gen_random_uuid(), '{B}', '{warehouseOfA}', '{productOfA}', 0, 1, 0, 0, now())
            """));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, fkEx.SqlState);
        await ExecuteAsync(conn, tx, "ROLLBACK TO SAVEPOINT fk_b");

        // Ni siquiera el propio tenant puede borrar físicamente ni guardar vínculos incompletos.
        await SetTenantAsync(conn, tx, A);
        await ExecuteAsync(conn, tx, "SAVEPOINT del_a");
        var deleteEx = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(conn, tx, $"DELETE FROM inventory.physical_counts WHERE id = '{countId}'"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, deleteEx.SqlState);
        await ExecuteAsync(conn, tx, "ROLLBACK TO SAVEPOINT del_a");

        await ExecuteAsync(conn, tx, "SAVEPOINT ck_a");
        var checkEx = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(conn, tx, $"""
            UPDATE inventory.physical_counts
            SET applied_at = now(), adjustment_cost = 6
            WHERE id = '{countId}'
            """));
        Assert.Equal(PostgresErrorCodes.CheckViolation, checkEx.SqlState);
        await ExecuteAsync(conn, tx, "ROLLBACK TO SAVEPOINT ck_a");

        await tx.RollbackAsync(Ct);
    }

    [Fact]
    public async Task El_contexto_es_local_a_la_transaccion_y_no_se_filtra_por_el_pool()
    {
        await using var conn = await OpenAsync(db.AppConnectionString);
        await using (var tx = await conn.BeginTransactionAsync(Ct))
        {
            await SetTenantAsync(conn, tx, A);
            Assert.True(await ScalarAsync<long>(conn, tx, "SELECT count(*) FROM platform.branches") > 0);
            await tx.CommitAsync(Ct);
        }

        // Misma conexión física, nueva transacción sin contexto: denegación por defecto.
        Assert.Equal(0L, await ScalarAsync<long>(conn, null, "SELECT count(*) FROM platform.branches"));
    }

    [Fact]
    public async Task El_rol_de_migraciones_tambien_esta_sujeto_a_RLS_forzado()
    {
        await using var conn = await OpenAsync(db.MigratorConnectionString);
        Assert.Equal(0L, await ScalarAsync<long>(conn, null, "SELECT count(*) FROM platform.branches"));
    }

    [Fact]
    public async Task Rls_y_restricciones_de_kits_variantes_y_listas_de_precios_aislan_empresas()
    {
        await using var conn = await OpenAsync(db.AppConnectionString);
        await using var tx = await conn.BeginTransactionAsync(Ct);
        await SetTenantAsync(conn, tx, A);

        var productOfA = await ScalarAsync<Guid>(conn, tx, "SELECT id FROM inventory.products WHERE kind = 'Product' LIMIT 1");
        var listId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var code = "RLS-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

        await ExecuteAsync(conn, tx, $"""
            INSERT INTO inventory.price_lists (id, tenant_id, code, name, is_active, created_at_utc)
            VALUES ('{listId}', '{A}', '{code}', 'Lista RLS', true, now());
            INSERT INTO inventory.price_list_items (id, tenant_id, price_list_id, product_id, min_quantity, unit_price)
            VALUES ('{itemId}', '{A}', '{listId}', '{productOfA}', 1, 4.50);
            """);

        // DELETE revocado sobre inventory.price_lists (baja lógica únicamente)
        await ExecuteAsync(conn, tx, "SAVEPOINT sp_delete_price_list");
        var delEx = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(conn, tx, $"DELETE FROM inventory.price_lists WHERE id = '{listId}'"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, delEx.SqlState);
        await ExecuteAsync(conn, tx, "ROLLBACK TO SAVEPOINT sp_delete_price_list");

        // Empresa B no ve ni puede modificar ni enlazar listas o productos de A
        await SetTenantAsync(conn, tx, B);
        Assert.Equal(0L, await ScalarAsync<long>(conn, tx, $"SELECT count(*) FROM inventory.price_lists WHERE id = '{listId}'"));
        Assert.Equal(0L, await ScalarAsync<long>(conn, tx, $"SELECT count(*) FROM inventory.price_list_items WHERE id = '{itemId}'"));

        var listOfB = Guid.NewGuid();
        await ExecuteAsync(conn, tx, $"""
            INSERT INTO inventory.price_lists (id, tenant_id, code, name, is_active, created_at_utc)
            VALUES ('{listOfB}', '{B}', '{code}', 'Lista B', true, now());
            """);
        await ExecuteAsync(conn, tx, "SAVEPOINT sp_cross_fk");
        var fkEx = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(conn, tx, $"""
                INSERT INTO inventory.price_list_items (id, tenant_id, price_list_id, product_id, min_quantity, unit_price)
                VALUES ('{Guid.NewGuid()}', '{B}', '{listOfB}', '{productOfA}', 1, 3.00);
                """));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, fkEx.SqlState);
        await ExecuteAsync(conn, tx, "ROLLBACK TO SAVEPOINT sp_cross_fk");

        await tx.RollbackAsync(Ct);
    }

    [Fact]
    public async Task El_rol_runtime_no_puede_alterar_el_esquema_ni_desactivar_RLS()
    {
        await using var conn = await OpenAsync(db.AppConnectionString);
        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(conn, null, "ALTER TABLE platform.branches DISABLE ROW LEVEL SECURITY"));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    private async Task<NpgsqlConnection> OpenAsync(string connectionString)
    {
        var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(Ct);
        return conn;
    }

    private async Task SetTenantAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid tenantId)
    {
        await using var cmd = new NpgsqlCommand("SELECT set_config('app.tenant_id', @t, true)", conn, tx);
        cmd.Parameters.AddWithValue("t", tenantId.ToString());
        await cmd.ExecuteScalarAsync(Ct);
    }

    private async Task<T> ScalarAsync<T>(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        return (T)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private async Task<int> ExecuteAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        return await cmd.ExecuteNonQueryAsync(Ct);
    }
}
