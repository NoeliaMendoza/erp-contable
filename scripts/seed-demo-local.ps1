<#
.SYNOPSIS
    Carga datos de demostracion para revisar Orvix con la API y PostgreSQL locales en ejecucion.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tenantId = '0195a000-0000-7000-8000-00000000a001'
$headers = @{ 'X-Dev-User' = 'ana.admin@demo.local'; 'X-Tenant-Id' = $tenantId }

function Invoke-DemoApi([string] $Route, [string] $Method = 'Get', [hashtable] $Data) {
    $request = @{
        Uri = "https://localhost:7180/api/v1/$Route"
        Method = $Method
        Headers = $headers
        TimeoutSec = 30
        UseBasicParsing = $true
    }
    if ($null -ne $Data) {
        $request.ContentType = 'application/json; charset=utf-8'
        $request.Body = $Data | ConvertTo-Json -Depth 8 -Compress
    }
    try {
        $response = Invoke-RestMethod @request
        $response
    }
    catch { throw "$Method $Route fallo. $($_.ErrorDetails.Message) $($_.Exception.Message)" }
}

function Get-OrCreateDemoRow([string] $Route, [string] $Key, [hashtable] $Data) {
    $search = [uri]::EscapeDataString($Data[$Key])
    $row = (Invoke-DemoApi "$($Route)?search=$search").items | Where-Object { $_.$Key -eq $Data[$Key] }
    if ($row) { return $row }
    Invoke-DemoApi $Route 'Post' $Data
}

$tenant = Invoke-DemoApi 'tenant/current'
if ($tenant.tenantId -ne $tenantId -or $tenant.name -ne 'Comercial Andina Demo S.A.') {
    throw 'La API local debe responder con Comercial Andina Demo S.A.'
}

$compose = @('compose', '-f', (Join-Path $root 'infrastructure\docker-compose.yml'), '--env-file', (Join-Path $root 'infrastructure\.env'))
$psql = 'psql -X -qAt -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$ERP_DB_NAME"'
$branchQuery = "SELECT id FROM platform.branches WHERE tenant_id = '$tenantId' AND code = 'MATRIZ';"
$localBranchId = $branchQuery | docker @compose exec -T postgres sh -c $psql
$apiBranch = Invoke-DemoApi 'tenant/branches' | Where-Object code -eq 'MATRIZ'
if ($LASTEXITCODE -ne 0 -or -not $localBranchId -or $apiBranch.id -ne $localBranchId) {
    throw 'La API debe estar conectada a la base PostgreSQL local y tener la sucursal MATRIZ de la empresa demo.'
}

# El menu del escritorio presenta compras y tesoreria segun los modulos de la empresa.
$enablePurchases = @"
INSERT INTO platform.tenant_features (tenant_id, feature_code, is_enabled)
VALUES ('$tenantId', 'purchases', TRUE)
ON CONFLICT (tenant_id, feature_code) DO UPDATE SET is_enabled = TRUE;
"@
$enablePurchases | docker @compose exec -T postgres sh -c $psql | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'No se pudo habilitar Compras en PostgreSQL local.' }
if ('purchases' -notin (Invoke-DemoApi 'tenant/current').enabledFeatures) {
    throw 'La API debe estar conectada a la base PostgreSQL local.'
}

# Plan de cuentas básico de una empresa comercial ecuatoriana: 1 Activo, 1.1 Activo corriente, 1.1.1 Caja...
# Cada línea es código|nombre|código anterior de la demo|naturaleza cuando no es la del tipo.
# Las cuentas con subcuentas son de grupo (sin asientos); las demás reciben movimientos.
# Las cuentas transitorias (6) y de orden (7) no se cargan: el sistema solo maneja activo, pasivo,
# patrimonio, ingresos y gastos.
$chartLines = @'
1|Activo|DEMO-1
1.1|Activo corriente|DEMO-11
1.1.1|Caja
1.1.2|Caja chica
1.1.3|Bancos
1.1.3.1|Banco de Loja cta. cte.
1.1.3.2|Banco del Pichincha cta. cte.
1.1.3.3|Banco de Machala cta. ahorros
1.1.3.4|Banco Andino cta. cte. (demo)|DEMO-1101
1.1.4|Inversiones financieras temporales
1.1.5|Mercaderías|DEMO-1103
1.1.6|Clientes|DEMO-1102
1.1.7|Cuentas por cobrar
1.1.8|Documentos por cobrar
1.1.9|(-) Provisión cuentas incobrables||Credit
1.1.10|Anticipo de sueldos
1.1.11|IVA compras
1.1.12|Anticipo IVA retenido
1.1.12.1|Anticipo IVA retenido 30 %
1.1.12.2|Anticipo IVA retenido 70 %
1.1.12.3|Anticipo IVA retenido 100 %
1.1.13|Anticipo retención en la fuente
1.1.13.1|Anticipo retención en la fuente 1 %
1.1.13.2|Anticipo retención en la fuente 5 %
1.1.13.3|Anticipo retención en la fuente 8 %
1.1.14|Crédito tributario
1.1.15|Anticipo a proveedores
1.1.16|Inventario de suministros de oficina
1.1.17|Arriendos pagados por anticipado
1.1.18|Publicidad pagada por anticipado
1.2|Propiedades, planta y equipo
1.2.1|Terrenos
1.2.2|Edificios
1.2.3|(-) Depreciación acumulada de edificios||Credit
1.2.4|Muebles de oficina
1.2.5|(-) Depreciación acumulada de muebles de oficina||Credit
1.2.6|Equipos de oficina
1.2.7|(-) Depreciación acumulada de equipos de oficina||Credit
1.2.8|Equipos de computación
1.2.9|(-) Depreciación acumulada de equipos de computación||Credit
1.2.10|Vehículos
1.2.11|(-) Depreciación acumulada de vehículos||Credit
1.3|Otros activos
1.3.1|Gastos de organización y constitución
1.3.2|(-) Amortización acumulada de gastos de organización y constitución||Credit
1.3.3|Mejoras en locales arrendados
1.3.4|(-) Amortización acumulada de mejoras en locales arrendados||Credit
2|Pasivo|DEMO-2
2.1|Pasivo corriente|DEMO-21
2.1.1|Sueldos por pagar
2.1.2|Aporte individual al IESS por pagar
2.1.3|Aporte patronal al IESS por pagar
2.1.4|Retenciones judiciales
2.1.5|IVA ventas|DEMO-2102
2.1.6|IVA retenido por pagar
2.1.6.1|IVA retenido por pagar 30 %
2.1.6.2|IVA retenido por pagar 70 %
2.1.6.3|IVA retenido por pagar 100 %
2.1.7|Retención en la fuente por pagar
2.1.7.1|Retención en la fuente por pagar 1 %
2.1.7.2|Retención en la fuente por pagar 5 %
2.1.7.3|Retención en la fuente por pagar 8 %
2.1.7.4|Retención en la fuente por pagar 0,1 %
2.1.8|ICE por pagar
2.1.9|Proveedores|DEMO-2101
2.1.10|Cuentas por pagar
2.1.11|Documentos por pagar
2.1.12|Anticipo de clientes
2.1.13|Préstamos bancarios por pagar
2.1.14|Provisiones sociales por pagar
2.1.14.1|Decimotercer sueldo por pagar
2.1.14.2|Decimocuarto sueldo por pagar
2.1.14.3|Fondos de reserva por pagar
2.1.14.4|Vacaciones por pagar
2.1.15|Utilidad a trabajadores por pagar
2.1.16|Impuesto a la renta por pagar
2.2|Pasivo a largo plazo
2.2.1|Cuentas por pagar largo plazo
2.2.2|Documentos por pagar largo plazo
2.2.3|Préstamos bancarios por pagar largo plazo
2.2.4|Hipotecas por pagar
2.3|Otros pasivos
2.3.1|Arriendos cobrados por anticipado
2.3.2|Seguros cobrados por anticipado
2.3.3|Intereses cobrados por anticipado
3|Patrimonio
3.1|Capital
3.1.1|Capital social
3.1.2|Aportes de socios para futuras capitalizaciones
3.2|Reservas
3.2.1|Reserva legal
3.2.2|Reserva estatutaria
3.2.3|Reserva facultativa
3.3|Superávit
3.3.1|Donaciones de capital
3.4|Resultados
3.4.1|Utilidad no distribuida de ejercicios anteriores
3.4.2|Pérdida acumulada de ejercicios anteriores||Debit
3.4.3|Utilidad del ejercicio
3.4.4|Pérdida del ejercicio||Debit
4|Ingresos|DEMO-4
4.1|Ingresos operacionales|DEMO-41
4.1.1|Ventas|DEMO-4101
4.1.2|Servicios prestados
4.1.3|Utilidad bruta en ventas
4.1.4|Descuento en compras
4.1.5|Devolución en compras
4.2|Ingresos no operacionales
4.2.1|Intereses ganados
4.2.2|Comisiones ganadas
4.2.3|Arriendos ganados
4.2.4|Utilidad en venta de activos fijos
4.2.5|Donaciones recibidas
5|Costos y gastos|DEMO-5
5.1|Gastos administrativos
5.1.1|Sueldos
5.1.2|Bonificación por responsabilidad
5.1.3|Horas extras
5.1.4|Aporte patronal al IESS
5.1.5|Decimotercer sueldo
5.1.6|Decimocuarto sueldo
5.1.7|Fondos de reserva
5.1.8|Vacaciones
5.1.9|Honorarios profesionales
5.1.10|Arriendos pagados
5.1.11|Seguros pagados
5.1.12|Servicios básicos
5.1.12.1|Agua potable
5.1.12.2|Luz eléctrica
5.1.12.3|Teléfono
5.1.13|Combustible
5.1.14|Suministros de oficina
5.1.15|Materiales de aseo y limpieza
5.1.16|Viáticos y subsistencias
5.1.17|Transporte y movilización
5.1.18|Mantenimiento y reparación de activos fijos
5.1.19|Pérdida en venta de activos fijos
5.1.20|Cuentas incobrables
5.1.21|Depreciación de edificios
5.1.22|Depreciación de muebles de oficina
5.1.23|Depreciación de equipos de oficina
5.1.24|Depreciación de equipos de computación
5.1.25|Depreciación de vehículos
5.1.26|Depreciación de maquinaria
5.1.27|Amortización de marcas
5.1.28|Amortización de patentes
5.1.29|Amortización de franquicias
5.1.30|Amortización de crédito mercantil
5.1.31|Amortización de derechos de autor
5.1.32|Amortización de gastos de organización y constitución
5.1.33|Amortización de mejoras a locales arrendados
5.2|Gastos de venta
5.2.1|Comisiones en ventas
5.2.2|Publicidad
5.3|Gastos financieros
5.3.1|Intereses pagados
5.3.2|Comisiones bancarias
5.3.3|Servicios bancarios
5.4|Costo de mercaderías vendidas|DEMO-51
5.4.1|Costo de ventas|DEMO-5101
5.4.2|Compras
5.4.3|Transporte en compras
5.4.4|Descuento en ventas
5.4.5|Devolución en ventas
5.4.6|Pérdida bruta en ventas
'@ -split "`r?`n" | Where-Object { $_ }

$kinds = @{ '1' = 'Asset'; '2' = 'Liability'; '3' = 'Equity'; '4' = 'Income'; '5' = 'Expense' }
$balances = @{ Asset = 'Debit'; Liability = 'Credit'; Equity = 'Credit'; Income = 'Credit'; Expense = 'Debit' }
$chart = foreach ($line in $chartLines) {
    $code, $name, $legacy, $balance = $line.Split('|')
    $kind = $kinds[$code.Split('.')[0]]
    $parent = if ($code.Contains('.')) { $code.Substring(0, $code.LastIndexOf('.')) } else { $null }
    [pscustomobject]@{
        code = $code; name = $name; legacy = $legacy; kind = $kind; parent = $parent
        normalBalance = if ($balance) { $balance } else { $balances[$kind] }
        allowsPosting = -not ($chartLines | Where-Object { $_.StartsWith("$code.") })
    }
}

# Cuentas existentes de la empresa, por código (el API devuelve hasta 100 por página).
$existing = @{}
$page = 1
do {
    $result = Invoke-DemoApi "accounts?page=$page&pageSize=100"
    foreach ($row in $result.items) { $existing[$row.code] = $row }
    $page++
} while ($result.items.Count -gt 0 -and ($page - 1) * 100 -lt $result.totalCount)

$accountIds = @{}
$recoded = @{}
foreach ($account in $chart) {
    $parentId = if ($account.parent) { $accountIds[$account.parent] } else { $null }
    $row = $existing[$account.code]
    $legacyRow = if ($account.legacy) { $existing[$account.legacy] } else { $null }
    $data = @{
        code = $account.code; name = $account.name; kind = $account.kind; normalBalance = $account.normalBalance
        parentId = $parentId; allowsPosting = $account.allowsPosting
    }
    if (-not $row -and $legacyRow) {
        # Cuenta de una versión anterior de la demo: se recodifica y conserva sus asientos.
        $row = Invoke-DemoApi "accounts/$($legacyRow.id)" 'Put' $data
        $recoded[$account.legacy] = $account.code
    }
    elseif (-not $row) {
        $row = Invoke-DemoApi 'accounts' 'Post' $data
    }
    elseif ($row.parentId -ne $parentId) {
        $data.name = $row.name
        $row = Invoke-DemoApi "accounts/$($row.id)" 'Put' $data
    }
    $accountIds[$account.code] = $row.id
}

# Cuentas que usa Contabilidad para registrar ventas y compras; solo se asignan si faltan.
$postingAccounts = @{
    Cash = '1.1.3.4'; AccountsReceivable = '1.1.6'; Inventory = '1.1.5'; VatPurchases = '1.1.11'
    AccountsPayable = '2.1.9'; VatPayable = '2.1.5'; Revenue = '4.1.1'; CostOfGoodsSold = '5.4.1'
}
$currentMappings = Invoke-DemoApi 'accounting/posting-accounts'
foreach ($function in $postingAccounts.Keys) {
    $mapping = $currentMappings | Where-Object function -eq $function
    if ($mapping.accountId) { continue }
    Invoke-DemoApi "accounting/posting-accounts/$function" 'Put' @{ accountCode = $postingAccounts[$function] } | Out-Null
}

# La cuenta bancaria de Compras guarda el código de su cuenta contable: se sigue a la recodificación.
foreach ($legacy in $recoded.Keys) {
    $updateBank = "UPDATE purchases.bank_accounts SET ledger_account_code = '$($recoded[$legacy])' " +
        "WHERE tenant_id = '$tenantId' AND ledger_account_code = '$legacy';"
    $updateBank | docker @compose exec -T postgres sh -c $psql | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo actualizar la cuenta contable del banco de la demo.' }
}

$bankName = 'Banco Andino (demo)'
$bank = Invoke-DemoApi 'purchase-bank-accounts/reconciliation' | Where-Object name -eq $bankName
if (-not $bank) {
    $cash = Invoke-DemoApi 'accounting/posting-accounts' | Where-Object function -eq 'Cash'
    Invoke-DemoApi 'purchase-bank-accounts' 'Post' @{ name = $bankName; lastFour = '0042'; ledgerAccountCode = $cash.accountCode } | Out-Null
}

$warehouse = Invoke-DemoApi 'warehouses' | Where-Object isDefault | Select-Object -First 1
# Segunda bodega para la pantalla Bodegas y los filtros por bodega.
if (-not (Invoke-DemoApi 'warehouses' | Where-Object code -eq 'NORTE')) {
    Invoke-DemoApi 'warehouses' 'Post' @{ code = 'NORTE'; name = 'Bodega norte (demo)' } | Out-Null
}
$unit = (Invoke-DemoApi 'units?search=UND').items | Where-Object code -eq 'UND' | Select-Object -First 1
if (-not $warehouse -or -not $unit) { throw 'Falta la bodega principal o la unidad UND. Ejecute primero el arranque local.' }

$examples = @(
    @{ client = 'Libreria Horizonte (demo)'; supplier = 'Papelera del Valle (demo)'; sku = 'DEMO-CARPETA'; item = 'Carpeta archivadora A4'; price = 6.50; cost = 3.20; qty = 48; sold = 12; min = 10; credit = $false }
    @{ client = 'Estudio Cedro (demo)'; supplier = 'Suministros Estacion (demo)'; sku = 'DEMO-PAPEL'; item = 'Resma de papel A4'; price = 7.25; cost = 4.95; qty = 15; sold = 9; min = 10; credit = $true }
    @{ client = 'Academia Aurora (demo)'; supplier = 'Distribuidora Mirador (demo)'; sku = 'DEMO-MARCADOR'; item = 'Marcador borrable azul'; price = 2.50; cost = 1.10; qty = 36; sold = 8; min = 12; credit = $true }
    @{ client = 'Taller Brisa (demo)'; supplier = 'Comercial Sauce (demo)'; sku = 'DEMO-AGENDA'; item = 'Agenda semanal'; price = 9.80; cost = 5.25; qty = 24; sold = 0; min = 8; credit = $false }
)
$today = (Get-Date).Date
$monthStart = $today.AddDays(1 - $today.Day)
$count = 0
foreach ($example in $examples) {
    $count++
    $customer = Get-OrCreateDemoRow 'customers' 'identificationNumber' @{
        identificationType = '06'; identificationNumber = "ORVIXCDEMO0$count"; name = $example.client
        email = "cliente$count@example.invalid"
    }
    $supplier = Get-OrCreateDemoRow 'suppliers' 'identificationNumber' @{
        identificationType = '06'; identificationNumber = "ORVIXPDEMO0$count"; name = $example.supplier
        email = "proveedor$count@example.invalid"
    }
    $product = Get-OrCreateDemoRow 'products' 'sku' @{
        sku = $example.sku; name = $example.item; kind = 'Product'; unitId = $unit.id
        price = $example.price; cost = $example.cost; minStock = $example.min; vatTreatment = 'Standard'
    }
    $search = [uri]::EscapeDataString($supplier.name)
    $purchase = (Invoke-DemoApi "purchases?search=$search").items | Where-Object {
        $_.supplierId -eq $supplier.id -and $_.lines.productId -contains $product.id
    } | Select-Object -First 1
    if (-not $purchase) {
        $purchase = Invoke-DemoApi 'purchases' 'Post' @{
            supplierId = $supplier.id; warehouseId = $warehouse.id; purchaseDate = $monthStart.ToString('yyyy-MM-dd')
            dueDate = $today.AddDays(20).ToString('yyyy-MM-dd')
            lines = @(@{ productId = $product.id; quantity = $example.qty; unitCost = $example.cost })
        }
    }
    if ($example.sold -eq 0) { continue }
    if ($purchase.status -eq 'Draft') {
        Invoke-DemoApi "purchases/$($purchase.id)/confirm" 'Post' | Out-Null
    }
    $sales = (Invoke-DemoApi "sales?customerId=$($customer.id)").items
    if ($sales | Where-Object { $_.lines.sku -contains $example.sku }) { continue }
    $sale = @{
        customerId = $customer.id; warehouseId = $warehouse.id; saleDate = $today.ToString('yyyy-MM-dd')
        idempotencyKey = "orvix:visual-demo:sale:$($example.sku)"; isCredit = $example.credit
        lines = @(@{ productId = $product.id; quantity = $example.sold })
    }
    if ($example.credit) { $sale.dueDate = $today.AddDays(15).ToString('yyyy-MM-dd') }
    Invoke-DemoApi 'sales/confirm' 'Post' $sale | Out-Null
}

# Venta a credito ya vencida para la pantalla Cartera (facturas vencidas y antiguedad de saldos).
$overdueCustomer = (Invoke-DemoApi 'customers?search=Academia%20Aurora').items | Select-Object -First 1
$overdueProduct = (Invoke-DemoApi 'products?search=DEMO-MARCADOR').items | Where-Object sku -eq 'DEMO-MARCADOR' | Select-Object -First 1
if ($overdueCustomer -and $overdueProduct) {
    $customerSales = (Invoke-DemoApi "sales?customerId=$($overdueCustomer.id)&pageSize=100").items
    if (-not ($customerSales | Where-Object { $_.isCredit -and $_.dueDate -and ([datetime]$_.dueDate) -lt $today })) {
        Invoke-DemoApi 'sales/confirm' 'Post' @{
            customerId = $overdueCustomer.id; warehouseId = $warehouse.id
            saleDate = $today.AddDays(-40).ToString('yyyy-MM-dd'); dueDate = $today.AddDays(-10).ToString('yyyy-MM-dd')
            idempotencyKey = 'orvix:visual-demo:sale:overdue-marcador'; isCredit = $true
            lines = @(@{ productId = $overdueProduct.id; quantity = 4 })
        } | Out-Null
    }
}

# Articulos con trazabilidad para la pantalla Lotes y series: una compra con dos lotes, uno por vencer,
# y una compra con tres series; cada uno con una venta que consume parte del ingreso.
$tracedSupplier = Get-OrCreateDemoRow 'suppliers' 'identificationNumber' @{
    identificationType = '06'; identificationNumber = 'ORVIXPDEMO05'; name = 'Lacteos y Tecnologia (demo)'
    email = 'proveedor5@example.invalid'
}
$tracedCustomer = Get-OrCreateDemoRow 'customers' 'identificationNumber' @{
    identificationType = '06'; identificationNumber = 'ORVIXCDEMO01'; name = 'Libreria Horizonte (demo)'
    email = 'cliente1@example.invalid'
}
$tracedExamples = @(
    @{ sku = 'DEMO-YOGUR'; item = 'Yogur natural 1 L'; mode = 'Lot'; price = 3.20; cost = 1.85; sold = 4
       lots = @(@{ lotCode = 'YN-2612A'; quantity = 10; expirationDate = $today.AddDays(12).ToString('yyyy-MM-dd') },
                @{ lotCode = 'YN-2701B'; quantity = 14; expirationDate = $today.AddDays(70).ToString('yyyy-MM-dd') }) }
    @{ sku = 'DEMO-LAPTOP'; item = 'Laptop 14 pulgadas'; mode = 'Serial'; price = 780.00; cost = 560.00; sold = 1
       serials = @('LT14-0001', 'LT14-0002', 'LT14-0003') }
)
foreach ($traced in $tracedExamples) {
    $product = Get-OrCreateDemoRow 'products' 'sku' @{
        sku = $traced.sku; name = $traced.item; kind = 'Product'; unitId = $unit.id; price = $traced.price
        cost = $traced.cost; vatTreatment = 'Standard'; trackingMode = $traced.mode
    }
    $search = [uri]::EscapeDataString($tracedSupplier.name)
    $purchase = (Invoke-DemoApi "purchases?search=$search").items | Where-Object { $_.lines.productId -contains $product.id } |
        Select-Object -First 1
    if (-not $purchase) {
        $line = @{ productId = $product.id; unitCost = $traced.cost }
        if ($traced.mode -eq 'Lot') {
            $line.lots = $traced.lots
            $line.quantity = ($traced.lots | Measure-Object -Property quantity -Sum).Sum
        }
        else {
            $line.serialNumbers = $traced.serials
            $line.quantity = $traced.serials.Count
        }
        $purchase = Invoke-DemoApi 'purchases' 'Post' @{
            supplierId = $tracedSupplier.id; warehouseId = $warehouse.id; purchaseDate = $monthStart.ToString('yyyy-MM-dd')
            dueDate = $today.AddDays(30).ToString('yyyy-MM-dd'); lines = @($line)
        }
    }
    if ($purchase.status -eq 'Draft') {
        Invoke-DemoApi "purchases/$($purchase.id)/confirm" 'Post' | Out-Null
    }
    $sales = (Invoke-DemoApi "sales?customerId=$($tracedCustomer.id)").items
    if ($sales | Where-Object { $_.lines.sku -contains $traced.sku }) { continue }
    $saleLine = @{ productId = $product.id; quantity = $traced.sold }
    if ($traced.mode -eq 'Lot') { $saleLine.lots = @(@{ lotCode = $traced.lots[0].lotCode; quantity = $traced.sold }) }
    else { $saleLine.serialNumbers = @($traced.serials[0]) }
    Invoke-DemoApi 'sales/confirm' 'Post' @{
        customerId = $tracedCustomer.id; warehouseId = $warehouse.id; saleDate = $today.ToString('yyyy-MM-dd')
        idempotencyKey = "orvix:visual-demo:sale:$($traced.sku)"; isCredit = $false; lines = @($saleLine)
    } | Out-Null
}

# Agroveterinaria de Santo Domingo para el asistente anti-perdidas (Orvi): compras de hace 100 dias,
# ventas repartidas en los ultimos 60 dias (ritmo conocido), lotes que no alcanzan a venderse antes de vencer
# y mercaderia quieta. Las cantidades se eligieron para que cada regla tenga un caso visible.
$agroSupplier = Get-OrCreateDemoRow 'suppliers' 'identificationNumber' @{
    identificationType = '06'; identificationNumber = 'ORVIXPDEMO06'; name = 'Distribuidora Agropecuaria Tsachila (demo)'
    email = 'proveedor6@example.invalid'
}
$agroCustomer = Get-OrCreateDemoRow 'customers' 'identificationNumber' @{
    identificationType = '06'; identificationNumber = 'ORVIXCDEMO06'; name = 'Hacienda San Jacinto (demo)'
    email = 'cliente6@example.invalid'
}
$agroPurchaseDate = $today.AddDays(-100)
$agroExamples = @(
    # Vence en 9 dias y casi no se vende: critico.
    @{ sku = 'AGRO-VACRAB'; item = 'Vacuna antirrabica canina 1 dosis'; price = 6.00; cost = 3.40; mode = 'Lot'
       lots = @(@{ lotCode = 'VR-2601'; quantity = 25; expirationDate = $today.AddDays(9).ToString('yyyy-MM-dd') })
       sales = @(@{ days = 55; qty = 1 }, @{ days = 38; qty = 2 }, @{ days = 21; qty = 1 }, @{ days = 6; qty = 1 }) }
    # El lote viejo vence en 24 dias; al ritmo actual sobra mas de la mitad: alto.
    @{ sku = 'AGRO-IVERM'; item = 'Ivermectina 1 % frasco 50 ml'; price = 8.50; cost = 4.80; mode = 'Lot'
       lots = @(@{ lotCode = 'IV-2601'; quantity = 30; expirationDate = $today.AddDays(24).ToString('yyyy-MM-dd') },
                @{ lotCode = 'IV-2706'; quantity = 20; expirationDate = $today.AddDays(190).ToString('yyyy-MM-dd') })
       sales = @(@{ days = 58; qty = 2 }, @{ days = 47; qty = 2 }, @{ days = 33; qty = 3 }, @{ days = 19; qty = 2 }, @{ days = 4; qty = 3 }) }
    # Rota bien pero el margen es corto: el descuento queda limitado por el costo.
    @{ sku = 'AGRO-BALPOL'; item = 'Balanceado pollos engorde 40 kg'; price = 32.00; cost = 27.50; mode = 'Lot'
       lots = @(@{ lotCode = 'BP-2611'; quantity = 40; expirationDate = $today.AddDays(45).ToString('yyyy-MM-dd') })
       sales = @(@{ days = 57; qty = 4 }, @{ days = 45; qty = 5 }, @{ days = 31; qty = 4 }, @{ days = 17; qty = 4 }, @{ days = 3; qty = 3 }) }
    # Sin ventas desde la compra: mercaderia quieta.
    @{ sku = 'AGRO-BOMBA'; item = 'Bomba de mochila 20 L'; price = 45.00; cost = 28.00; mode = 'None'; quantity = 12; sales = @() }
    @{ sku = 'AGRO-SEMMAI'; item = 'Semilla de maiz hibrido 15 kg'; price = 98.00; cost = 71.00; mode = 'None'; quantity = 8; sales = @() }
)
foreach ($agro in $agroExamples) {
    $data = @{
        sku = $agro.sku; name = $agro.item; kind = 'Product'; unitId = $unit.id; price = $agro.price; cost = $agro.cost
        minStock = 2; vatTreatment = 'Standard'
    }
    if ($agro.mode -eq 'Lot') { $data.trackingMode = 'Lot' }
    $product = Get-OrCreateDemoRow 'products' 'sku' $data
    $search = [uri]::EscapeDataString($agroSupplier.name)
    $purchase = (Invoke-DemoApi "purchases?search=$search").items | Where-Object { $_.lines.productId -contains $product.id } |
        Select-Object -First 1
    if (-not $purchase) {
        $line = @{ productId = $product.id; unitCost = $agro.cost }
        if ($agro.mode -eq 'Lot') {
            $line.lots = $agro.lots
            $line.quantity = ($agro.lots | Measure-Object -Property quantity -Sum).Sum
        }
        else { $line.quantity = $agro.quantity }
        $purchase = Invoke-DemoApi 'purchases' 'Post' @{
            supplierId = $agroSupplier.id; warehouseId = $warehouse.id; purchaseDate = $agroPurchaseDate.ToString('yyyy-MM-dd')
            dueDate = $agroPurchaseDate.AddDays(30).ToString('yyyy-MM-dd'); lines = @($line)
        }
    }
    if ($purchase.status -eq 'Draft') {
        Invoke-DemoApi "purchases/$($purchase.id)/confirm" 'Post' | Out-Null
    }
    $done = (Invoke-DemoApi "sales?customerId=$($agroCustomer.id)&pageSize=100").items
    $n = 0
    foreach ($sold in $agro.sales) {
        $n++
        $key = "orvix:agro-demo:sale:$($agro.sku):$n"
        if ($done | Where-Object { $_.lines.sku -contains $agro.sku -and $_.saleDate -eq $today.AddDays(-$sold.days).ToString('yyyy-MM-dd') }) { continue }
        $saleLine = @{ productId = $product.id; quantity = $sold.qty }
        # Se despacha primero el lote que vence antes (FEFO).
        if ($agro.mode -eq 'Lot') { $saleLine.lots = @(@{ lotCode = $agro.lots[0].lotCode; quantity = $sold.qty }) }
        Invoke-DemoApi 'sales/confirm' 'Post' @{
            customerId = $agroCustomer.id; warehouseId = $warehouse.id; saleDate = $today.AddDays(-$sold.days).ToString('yyyy-MM-dd')
            idempotencyKey = $key; isCredit = $false; lines = @($saleLine)
        } | Out-Null
    }
}

Write-Host 'Datos ficticios disponibles en Comercial Andina Demo S.A. Vuelva a iniciar sesion para actualizar el menu.'
