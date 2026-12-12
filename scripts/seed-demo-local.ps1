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

# Plan de cuentas con grupos para que el balance general separe activo corriente, pasivo corriente, etc.
# Los grupos no admiten asientos; cada cuenta de la demo cuelga del grupo que le corresponde.
$accountGroups = @(
    @{ code = 'DEMO-1'; name = 'Activo'; kind = 'Asset'; normalBalance = 'Debit'; parent = $null }
    @{ code = 'DEMO-11'; name = 'Activo corriente'; kind = 'Asset'; normalBalance = 'Debit'; parent = 'DEMO-1' }
    @{ code = 'DEMO-2'; name = 'Pasivo'; kind = 'Liability'; normalBalance = 'Credit'; parent = $null }
    @{ code = 'DEMO-21'; name = 'Pasivo corriente'; kind = 'Liability'; normalBalance = 'Credit'; parent = 'DEMO-2' }
    @{ code = 'DEMO-4'; name = 'Ingresos'; kind = 'Income'; normalBalance = 'Credit'; parent = $null }
    @{ code = 'DEMO-41'; name = 'Ingresos operacionales'; kind = 'Income'; normalBalance = 'Credit'; parent = 'DEMO-4' }
    @{ code = 'DEMO-5'; name = 'Costos y gastos'; kind = 'Expense'; normalBalance = 'Debit'; parent = $null }
    @{ code = 'DEMO-51'; name = 'Costo de ventas'; kind = 'Expense'; normalBalance = 'Debit'; parent = 'DEMO-5' }
)
$groupIds = @{}
foreach ($group in $accountGroups) {
    $parentId = if ($group.parent) { $groupIds[$group.parent] } else { $null }
    $row = Get-OrCreateDemoRow 'accounts' 'code' @{
        code = $group.code; name = $group.name; kind = $group.kind; normalBalance = $group.normalBalance
        parentId = $parentId; allowsPosting = $false
    }
    $groupIds[$group.code] = $row.id
}

$postingAccounts = @(
    @{ function = 'Cash'; code = 'DEMO-1101'; name = 'Caja y bancos demo'; kind = 'Asset'; normalBalance = 'Debit'; group = 'DEMO-11' }
    @{ function = 'AccountsReceivable'; code = 'DEMO-1102'; name = 'Cuentas por cobrar demo'; kind = 'Asset'; normalBalance = 'Debit'; group = 'DEMO-11' }
    @{ function = 'Inventory'; code = 'DEMO-1103'; name = 'Mercaderia demo'; kind = 'Asset'; normalBalance = 'Debit'; group = 'DEMO-11' }
    @{ function = 'AccountsPayable'; code = 'DEMO-2101'; name = 'Cuentas por pagar demo'; kind = 'Liability'; normalBalance = 'Credit'; group = 'DEMO-21' }
    @{ function = 'VatPayable'; code = 'DEMO-2102'; name = 'IVA por pagar demo'; kind = 'Liability'; normalBalance = 'Credit'; group = 'DEMO-21' }
    @{ function = 'Revenue'; code = 'DEMO-4101'; name = 'Ventas demo'; kind = 'Income'; normalBalance = 'Credit'; group = 'DEMO-41' }
    @{ function = 'CostOfGoodsSold'; code = 'DEMO-5101'; name = 'Costo de ventas demo'; kind = 'Expense'; normalBalance = 'Debit'; group = 'DEMO-51' }
)
$currentMappings = Invoke-DemoApi 'accounting/posting-accounts'
foreach ($account in $postingAccounts) {
    $mapping = $currentMappings | Where-Object function -eq $account.function
    if ($mapping.accountId) { continue }
    $row = Get-OrCreateDemoRow 'accounts' 'code' @{
        code = $account.code; name = $account.name; kind = $account.kind; normalBalance = $account.normalBalance
        parentId = $groupIds[$account.group]; allowsPosting = $true
    }
    Invoke-DemoApi "accounting/posting-accounts/$($account.function)" 'Put' @{ accountCode = $row.code } | Out-Null
}

# Las cuentas de la demo creadas antes de existir los grupos se mueven a su grupo; las de otros planes no se tocan.
foreach ($account in $postingAccounts) {
    $search = [uri]::EscapeDataString($account.code)
    $row = (Invoke-DemoApi "accounts?search=$search").items | Where-Object code -eq $account.code
    $groupId = $groupIds[$account.group]
    if (-not $row -or $row.parentId -eq $groupId) { continue }
    Invoke-DemoApi "accounts/$($row.id)" 'Put' @{
        code = $row.code; name = $row.name; kind = $row.kind; normalBalance = $row.normalBalance
        parentId = $groupId; allowsPosting = $row.allowsPosting
    } | Out-Null
}

$bankName = 'Banco Andino (demo)'
$bank = Invoke-DemoApi 'purchase-bank-accounts/reconciliation' | Where-Object name -eq $bankName
if (-not $bank) {
    $cash = Invoke-DemoApi 'accounting/posting-accounts' | Where-Object function -eq 'Cash'
    Invoke-DemoApi 'purchase-bank-accounts' 'Post' @{ name = $bankName; lastFour = '0042'; ledgerAccountCode = $cash.accountCode } | Out-Null
}

$warehouse = Invoke-DemoApi 'warehouses' | Where-Object isDefault | Select-Object -First 1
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

Write-Host 'Datos ficticios disponibles en Comercial Andina Demo S.A. Vuelva a iniciar sesion para actualizar el menu.'
