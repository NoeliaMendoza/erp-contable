#Requires -Version 7.0
<#
Completa los datos de la empresa de práctica de Michael en la API local.
Requiere Docker, migraciones y API HTTPS de desarrollo en ejecución.
No requiere ni almacena contraseñas. Solo trabaja con la empresa indicada.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$baseUrl = 'https://localhost:7180/api/v1'
$headers = @{
    'X-Dev-User' = 'michael.casas@orvix.local'
    'X-Tenant-Id' = '0195a000-0000-7000-8000-0000000c0002'
}
$today = [DateTimeOffset]::UtcNow.ToOffset([TimeSpan]::FromHours(-5)).Date
$year = $today.Year
$monthStart = $today.AddDays(1 - $today.Day)

function Invoke-QaApi([string] $Route, [string] $Method = 'Get', $Body = $null) {
    $request = @{
        Uri = "$baseUrl/$Route"; Method = $Method; Headers = $headers
        SkipCertificateCheck = $true; TimeoutSec = 60
    }
    if ($null -ne $Body) {
        $request.ContentType = 'application/json; charset=utf-8'
        $request.Body = $Body | ConvertTo-Json -Depth 12 -Compress
    }
    try { Invoke-RestMethod @request }
    catch { throw "$Method $Route falló. $($_.ErrorDetails.Message) $($_.Exception.Message)" }
}

function Get-QaRows([string] $Route) {
    $separator = if ($Route.Contains('?')) { '&' } else { '?' }
    $page = 1
    do {
        $result = Invoke-QaApi "$Route${separator}page=$page&pageSize=100"
        $result.items
        $page++
    } while ($page -le $result.totalPages)
}

function New-QaCedula([string] $FirstNine) {
    $sum = 0
    for ($i = 0; $i -lt 9; $i++) {
        $digit = [int]::Parse($FirstNine[$i].ToString()) * (2 - ($i % 2))
        if ($digit -gt 9) { $digit -= 9 }
        $sum += $digit
    }
    $FirstNine + ((10 - $sum % 10) % 10)
}

function New-QaRuc([string] $FirstNine) {
    $weights = @(4, 3, 2, 7, 6, 5, 4, 3, 2)
    $sum = 0
    for ($i = 0; $i -lt 9; $i++) { $sum += [int]::Parse($FirstNine[$i].ToString()) * $weights[$i] }
    $check = (11 - $sum % 11) % 11
    if ($check -eq 10) { throw 'Prefijo RUC no válido.' }
    "${FirstNine}${check}001"
}

$tenant = Invoke-QaApi 'tenant/current'
if ($tenant.name -ne 'Ferretería La Concordia') { throw 'La empresa activa no es la esperada.' }

function Initialize-QaCatalog {
    $branches = Invoke-QaApi 'tenant/branches'
    if (-not ($branches | Where-Object code -eq 'BODEGA-SUR')) {
        Invoke-QaApi 'tenant/branches' 'Post' @{
            code = 'BODEGA-SUR'; name = 'Sucursal Industrial Sur'
            address = 'Av. Abraham Calazacón y vía Quevedo'; city = 'Santo Domingo'
        } | Out-Null
    }
    $warehouses = Invoke-QaApi 'warehouses'
    if (-not ($warehouses | Where-Object code -eq 'SUR')) {
        Invoke-QaApi 'warehouses' 'Post' @{ code = 'SUR'; name = 'Bodega Industrial Sur' } | Out-Null
    }
    $centers = @(Get-QaRows 'accounting/cost-centers')
    foreach ($center in @(
        @{ code = 'VENTAS'; name = 'Ventas y mostrador' }
        @{ code = 'BODEGA'; name = 'Bodega y despacho' }
    )) {
        if (-not ($centers | Where-Object code -eq $center.code)) {
            Invoke-QaApi 'accounting/cost-centers' 'Post' $center | Out-Null
        }
    }
    $accounts = @(Get-QaRows 'accounts')
    foreach ($account in @(
        @{ code = '1.1.05'; name = 'Banco cuenta corriente'; kind = 'Asset'; normalBalance = 'Debit' }
        @{ code = '3.1.01'; name = 'Capital social'; kind = 'Equity'; normalBalance = 'Credit' }
        @{ code = '5.1.02'; name = 'Sueldos y salarios'; kind = 'Expense'; normalBalance = 'Debit' }
        @{ code = '2.1.03'; name = 'Remuneraciones por pagar'; kind = 'Liability'; normalBalance = 'Credit' }
    )) {
        if (-not ($accounts | Where-Object code -eq $account.code)) {
            $account.allowsPosting = $true
            Invoke-QaApi 'accounts' 'Post' $account | Out-Null
        }
    }
    $accounts = @(Get-QaRows 'accounts')
    $entries = @(Get-QaRows 'journal-entries')
    if (-not ($entries | Where-Object description -eq "Aporte inicial de capital $year")) {
        Invoke-QaApi 'accounting/manual-entries' 'Post' @{
            operationId = 'f574b399-14b9-4c81-9ce5-000000000001'
            accountingDate = $monthStart.ToString('yyyy-MM-dd')
            description = "Aporte inicial de capital $year"
            lines = @(
                @{ accountCode = '1.1.01'; debit = 5000; credit = 0; memo = 'Caja general' }
                @{ accountCode = '1.1.05'; debit = 15000; credit = 0; memo = 'Depósito inicial en banco' }
                @{ accountCode = '3.1.01'; debit = 0; credit = 20000; memo = 'Capital aportado' }
            )
        } | Out-Null
    }
    $budget = Invoke-QaApi "accounting/budgets?year=$year"
    foreach ($code in @('4.1.01', '5.1.01')) {
        $account = $accounts | Where-Object code -eq $code | Select-Object -First 1
        if (-not $account) { throw "Falta la cuenta $code." }
        for ($month = 1; $month -le 12; $month++) {
            if ($budget.lines | Where-Object { $_.accountId -eq $account.id -and $_.month -eq $month -and -not $_.costCenterId }) { continue }
            $amount = if ($code -eq '4.1.01') { 18000 } else { 13500 }
            Invoke-QaApi 'accounting/budgets' 'Put' @{
                year = $year; month = $month; accountId = $account.id; costCenterId = $null; amount = $amount
            } | Out-Null
        }
    }
}

function Initialize-QaPeople {
    $suppliers = @(Get-QaRows 'suppliers')
    foreach ($supplier in @(
        @{ identificationNumber = (New-QaRuc '239410201'); name = 'Distribuidora Ferretera Río Toachi Cía. Ltda.' }
        @{ identificationNumber = (New-QaRuc '239410202'); name = 'Comercializadora El Colorado S.A.' }
    )) {
        if (-not ($suppliers | Where-Object identificationNumber -eq $supplier.identificationNumber)) {
            $supplier.identificationType = '04'
            Invoke-QaApi 'suppliers' 'Post' $supplier | Out-Null
        }
    }
    $customers = @(Get-QaRows 'customers')
    $old = $customers | Where-Object identificationNumber -eq 'CARTERAPRUEBA01' | Select-Object -First 1
    if ($old) {
        Invoke-QaApi "customers/$($old.id)" 'Put' @{
            identificationType = '05'; identificationNumber = (New-QaCedula '230100101')
            name = 'Daniel Andrés Vera Zambrano'; email = $null; phone = $null; address = $null
            priceListId = $old.priceListId
        } | Out-Null
    }
    $products = @(Get-QaRows 'products')
    $service = $products | Where-Object sku -eq 'DEMO-SRV-001' | Select-Object -First 1
    if ($service) {
        Invoke-QaApi "products/$($service.id)" 'Put' @{
            sku = 'SRV-INST-CERR'; name = 'Instalación de cerradura cilíndrica'
            kind = 'Service'; unitId = $service.unitId; price = $service.price
            vatTreatment = $service.vatTreatment; tracksInventory = $false
        } | Out-Null
    }
}

Initialize-QaCatalog
Initialize-QaPeople
Write-Host 'Configuración, contabilidad y catálogo revisados.'

function Initialize-QaTransactions {
    $products = @(Get-QaRows 'products')
    $productBySku = @{}
    foreach ($product in $products) { $productBySku[$product.sku] = $product }
    $suppliers = @(Get-QaRows 'suppliers')
    $supplierByName = @{}
    foreach ($supplier in $suppliers) { $supplierByName[$supplier.name] = $supplier }
    $warehouses = Invoke-QaApi 'warehouses'
    $warehouse = $warehouses | Where-Object isDefault -eq $true | Select-Object -First 1
    if (-not $warehouse) { throw 'Falta la bodega principal.' }

    $purchasePlans = @(
        @{ day = 3; supplier = 'HOLCIM ECUADOR S.A.'; lines = @(
            @{ sku = 'CEM-GU-50'; quantity = 60; cost = 7.8 }
            @{ sku = 'VAR-12-12M'; quantity = 20; cost = 9.4 }
        ) }
        @{ day = 6; supplier = 'Distribuidora Ferretera Río Toachi Cía. Ltda.'; lines = @(
            @{ sku = 'PVC-TUB-12-3M'; quantity = 40; cost = 3.2 }
            @{ sku = 'CERR-CIL-60MM'; quantity = 15; cost = 14.2 }
        ) }
        @{ day = 9; supplier = 'Comercializadora El Colorado S.A.'; lines = @(
            @{ sku = 'CAB-THHN-12-M'; quantity = 250; cost = 0.8 }
            @{ sku = 'INT-TERM-20A'; quantity = 20; cost = 6.2 }
        ) }
        @{ day = 12; supplier = 'Distribuidora Ferretera Río Toachi Cía. Ltda.'; lines = @(
            @{ sku = 'PIN-LAT-BLA-GAL'; quantity = 18; cost = 15.75 }
            @{ sku = 'CIN-MAS-50M'; quantity = 35; cost = 1.55 }
        ) }
    )
    $purchases = @(Get-QaRows 'purchases')
    foreach ($plan in $purchasePlans) {
        $date = $monthStart.AddDays($plan.day - 1).ToString('yyyy-MM-dd')
        $supplier = $supplierByName[$plan.supplier]
        if (-not $supplier) { throw "Falta el proveedor $($plan.supplier)." }
        $lines = @($plan.lines | ForEach-Object {
            if (-not $productBySku.ContainsKey($_.sku)) { throw "Falta el artículo $($_.sku)." }
            @{ productId = $productBySku[$_.sku].id; quantity = $_.quantity; unitCost = $_.cost }
        })
        $purchase = $purchases | Where-Object {
            $candidate = $_
            $matches = @($lines | Where-Object {
                $line = $_
                $candidate.lines | Where-Object { $_.productId -eq $line.productId -and $_.quantity -eq $line.quantity }
            })
            $candidate.supplierId -eq $supplier.id -and $candidate.purchaseDate -eq $date -and
            $candidate.lines.Count -eq $lines.Count -and $matches.Count -eq $lines.Count
        } | Select-Object -First 1
        if (-not $purchase) {
            $purchase = Invoke-QaApi 'purchases' 'Post' @{
                supplierId = $supplier.id; warehouseId = $warehouse.id; purchaseDate = $date
                dueDate = $monthStart.AddDays($plan.day + 29).ToString('yyyy-MM-dd'); lines = $lines
            }
            $purchases += $purchase
        }
        if ($purchase.status -eq 'Draft') {
            Invoke-QaApi "purchases/$($purchase.id)/confirm" 'Post' | Out-Null
        }
    }

    $customers = @(Get-QaRows 'customers')
    $customerByName = @{}
    foreach ($customer in $customers) { $customerByName[$customer.name] = $customer }
    $salePlans = @(
        @{ customer = 'Andrea Belén Molina Vaca'; sku = 'PVC-TUB-12-3M'; quantity = 4; credit = $false }
        @{ customer = 'Carlos Andrés Jaramillo Peña'; sku = 'CEM-GU-50'; quantity = 12; credit = $true }
        @{ customer = 'José Luis Paredes Cevallos'; sku = 'VAR-12-12M'; quantity = 8; credit = $false }
        @{ customer = 'Verónica Isabel Ruiz León'; sku = 'PIN-LAT-BLA-GAL'; quantity = 3; credit = $true }
        @{ customer = 'María Fernanda Rojas López'; sku = 'INT-TERM-20A'; quantity = 2; credit = $false }
        @{ customer = 'Daniel Andrés Vera Zambrano'; sku = 'CERR-CIL-60MM'; quantity = 2; credit = $true }
    )
    $sales = @(Get-QaRows 'sales')
    for ($index = 0; $index -lt $salePlans.Count; $index++) {
        $plan = $salePlans[$index]
        $customer = $customerByName[$plan.customer]
        $product = $productBySku[$plan.sku]
        if (-not $customer -or -not $product) { throw "Falta cliente o artículo de la venta $index." }
        $key = "ferreteria-ventas-$year-$($today.Month)-$index"
        if ($sales | Where-Object idempotencyKey -eq $key) { continue }
        $date = $monthStart.AddDays([Math]::Min(13 + $index, $today.Day - 1))
        $request = @{
            customerId = $customer.id; warehouseId = $warehouse.id; saleDate = $date.ToString('yyyy-MM-dd')
            idempotencyKey = $key; isCredit = $plan.credit
            lines = @(@{ productId = $product.id; quantity = $plan.quantity })
            simulateElectronicInvoice = ($index -eq 0)
        }
        if ($plan.credit) { $request.dueDate = $date.AddDays(15).ToString('yyyy-MM-dd') }
        $sale = Invoke-QaApi 'sales/confirm' 'Post' $request
        $sales += $sale
    }

    $customer = $customerByName['Daniel Andrés Vera Zambrano']
    $proformas = @(Get-QaRows 'sales/proformas')
    $proforma = $proformas | Where-Object customerName -eq $customer.name | Select-Object -First 1
    if (-not $proforma) {
        $proforma = Invoke-QaApi 'sales/proformas' 'Post' @{
            customerId = $customer.id; validUntil = $today.AddDays(15).ToString('yyyy-MM-dd')
            lines = @(
                @{ productId = $productBySku['CEM-GU-50'].id; quantity = 4 }
                @{ productId = $productBySku['PVC-TUB-12-3M'].id; quantity = 2 }
            )
        }
    }
    if (-not $proforma.convertedOrderId) {
        $order = Invoke-QaApi "sales/proformas/$($proforma.id)/convert" 'Post' @{
            isCredit = $true; dueDate = $today.AddDays(20).ToString('yyyy-MM-dd')
        }
    } else { $order = Invoke-QaApi "sales/orders/$($proforma.convertedOrderId)" }
    if ($order.status -eq 'PendienteAprobacion') {
        $order = Invoke-QaApi "sales/orders/$($order.id)/approve" 'Post' @{ reason = 'Pedido comercial revisado' }
    }
    for ($delivery = 1; $delivery -le 2; $delivery++) {
        $key = "ferreteria-pedido-$($order.id)-entrega-$delivery"
        if ($order.deliveries | Where-Object idempotencyKey -eq $key) { continue }
        $deliveryLines = @($order.lines | ForEach-Object {
            @{ orderLineId = $_.id; quantity = if ($_.sku -eq 'CEM-GU-50') { 2 } else { 1 } }
        })
        Invoke-QaApi "sales/orders/$($order.id)/deliveries" 'Post' @{
            idempotencyKey = $key; warehouseId = $warehouse.id; deliveryDate = $today.ToString('yyyy-MM-dd')
            lines = $deliveryLines
        } | Out-Null
    }
    Write-Host 'Compras, ventas y entregas parciales revisadas.'
}

Initialize-QaTransactions

function Initialize-QaTreasury {
    $banks = Invoke-QaApi 'purchase-bank-accounts'
    $bank = $banks | Where-Object name -eq 'Banco Pichincha - cuenta corriente' | Select-Object -First 1
    if (-not $bank) {
        $bank = Invoke-QaApi 'purchase-bank-accounts' 'Post' @{
            name = 'Banco Pichincha - cuenta corriente'; lastFour = '4821'; ledgerAccountCode = '1.1.05'
        }
    }
    $purchases = @(Get-QaRows 'purchases')
    $paymentDate = $monthStart.AddDays([Math]::Min(19, $today.Day - 1)).ToString('yyyy-MM-dd')
    $payments = @()
    foreach ($plan in @(
        @{ day = 3; amount = 120; key = 'f574b399-14b9-4c81-9ce5-000000000011'; reference = 'TRF-4821-001' }
        @{ day = 6; amount = 90; key = 'f574b399-14b9-4c81-9ce5-000000000012'; reference = 'TRF-4821-002' }
    )) {
        $date = $monthStart.AddDays($plan.day - 1).ToString('yyyy-MM-dd')
        $purchase = $purchases | Where-Object { $_.purchaseDate -eq $date -and $_.status -eq 'Confirmed' -and $_.dueDate } | Select-Object -First 1
        if (-not $purchase) { throw "Falta la compra a crédito del $date." }
        $payment = Invoke-QaApi "purchase-payables/documents/$($purchase.id)/payments" 'Post' @{
            idempotencyKey = $plan.key; amount = $plan.amount; paymentDate = $paymentDate
            method = 'BankTransfer'; bankAccountId = $bank.id; reference = $plan.reference
        }
        $payments += @{ id = $payment.id; reference = $plan.reference; amount = $plan.amount }
    }
    $sales = @(Get-QaRows 'sales')
    $sale = $sales | Where-Object { $_.customerName -eq 'Carlos Andrés Jaramillo Peña' -and $_.isCredit -and $_.status -eq 'Confirmed' } | Select-Object -First 1
    if (-not $sale) { throw 'Falta la venta a crédito para registrar el cobro.' }
    $collection = Invoke-QaApi "sales/$($sale.id)/collections" 'Post' @{
        idempotencyKey = 'f574b399-14b9-4c81-9ce5-000000000013'; date = $paymentDate
        amount = 40; bankAccountId = $bank.id; reference = 'DEP-4821-001'
    }
    $csv = @(
        'date,reference,amount,description'
        "$($monthStart.ToString('yyyy-MM-dd')),APERTURA-4821,15000,Deposito de capital"
        foreach ($payment in $payments) { "$paymentDate,$($payment.reference),-$($payment.amount),Pago a proveedor" }
        "$paymentDate,DEP-4821-001,40,Cobro de cliente"
    ) -join "`n"
    Invoke-QaApi "purchase-bank-accounts/$($bank.id)/statements/import" 'Post' @{ csv = $csv } | Out-Null
    $movements = Get-QaRows "purchase-bank-accounts/$($bank.id)/reconciliation/movements"
    foreach ($payment in $payments) {
        $movement = $movements | Where-Object reference -eq $payment.reference | Select-Object -First 1
        if ($movement) {
            Invoke-QaApi "purchase-bank-accounts/$($bank.id)/reconciliation/movements/$($movement.id)/match" 'Post' @{
                paymentId = $payment.id
            } | Out-Null
        }
    }
    $movement = $movements | Where-Object reference -eq 'DEP-4821-001' | Select-Object -First 1
    if ($movement) {
        Invoke-QaApi "purchase-bank-accounts/$($bank.id)/reconciliation/movements/$($movement.id)/match-collection" 'Post' @{
            collectionId = $collection.id
        } | Out-Null
    }
    $opening = $movements | Where-Object reference -eq 'APERTURA-4821' | Select-Object -First 1
    if ($opening) {
        $candidates = Invoke-QaApi "purchase-bank-accounts/$($bank.id)/reconciliation/movements/$($opening.id)/journal-candidates"
        $line = $candidates.items | Select-Object -First 1
        if ($line) {
            Invoke-QaApi "purchase-bank-accounts/$($bank.id)/reconciliation/movements/$($opening.id)/match-journal-line" 'Post' @{
                journalEntryId = $line.journalEntryId; lineNumber = $line.lineNumber
            } | Out-Null
        }
    }
    Write-Host 'Pagos, cobro y conciliación bancaria revisados.'
}

function Initialize-QaPayroll {
    $employees = Invoke-QaApi 'payroll/employees'
    foreach ($employee in @(
        @{ identification = (New-QaCedula '230100102'); fullName = 'Lucía Fernanda Zambrano Ponce'; position = 'Administradora de bodega'; monthlySalary = 760 }
        @{ identification = (New-QaCedula '230100103'); fullName = 'Andrés Felipe Cedeño Mera'; position = 'Asesor de ventas'; monthlySalary = 620 }
    )) {
        if (-not ($employees | Where-Object identification -eq $employee.identification)) {
            $employee.hireDate = $monthStart.AddMonths(-2).ToString('yyyy-MM-dd')
            $employee.terminationDate = $null
            Invoke-QaApi 'payroll/employees' 'Post' $employee | Out-Null
        }
    }
    $concepts = Invoke-QaApi 'payroll/concepts'
    if (-not ($concepts | Where-Object code -eq 'BASE_SALARY')) {
        Invoke-QaApi 'payroll/concepts' 'Post' @{
            code = 'BASE_SALARY'; name = 'Sueldo mensual'; kind = 'Income'
            debitAccountCode = '5.1.02'; creditAccountCode = '2.1.03'
        } | Out-Null
    }
    $runs = Invoke-QaApi "payroll/runs?year=$year&month=$($today.Month)"
    $run = $runs | Select-Object -First 1
    if (-not $run) {
        $run = Invoke-QaApi 'payroll/runs/generate' 'Post' @{
            year = $year; month = $today.Month; accountingDate = $today.ToString('yyyy-MM-dd')
        }
    }
    if ($run.status -eq 'Draft') { Invoke-QaApi "payroll/runs/$($run.id)/post" 'Post' | Out-Null }
    Write-Host 'Empleados y rol mensual revisados.'
}

Initialize-QaTreasury
Initialize-QaPayroll

function Initialize-QaReader {
    $email = 'valeria.alcivar@orvix.local'
    $members = Invoke-QaApi 'tenant/users'
    $member = $members | Where-Object email -eq $email | Select-Object -First 1
    if (-not $member) {
        $registered = $false
        try {
            $null = Invoke-RestMethod -Uri "$baseUrl/me" -Headers @{ 'X-Dev-User' = $email } -SkipCertificateCheck
            $registered = $true
        } catch {
            if ($_.Exception.Response.StatusCode.value__ -notin @(401, 403)) { throw }
        }
        if (-not $registered) {
            $secretName = 'Qa:ConsultaPassword'
            $secretLine = dotnet user-secrets list --project src/Backend/ERP.DbMigrator |
                Where-Object { $_.StartsWith("$secretName = ") } | Select-Object -First 1
            if ($secretLine) {
                $password = $secretLine.Substring($secretName.Length + 3)
            } else {
                $password = 'Aa9!' + [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
                dotnet user-secrets set $secretName $password --project src/Backend/ERP.DbMigrator | Out-Null
                if ($LASTEXITCODE -ne 0) { throw 'No se pudo guardar la contraseña de consulta.' }
            }
            # El registro normal crea una empresa propia para la nueva cuenta.
            Invoke-RestMethod -Uri 'https://localhost:7180/account/register' -Method Post -SkipCertificateCheck `
                -ContentType 'application/json' -Body (@{
                    displayName = 'Valeria Sofía Alcívar Mena'; email = $email; password = $password
                    companyName = 'Gestión Comercial Río Toachi'; ruc = (New-QaRuc '239410203'); city = 'Santo Domingo'
                } | ConvertTo-Json -Compress) | Out-Null
            $password = $null
        }
        $member = Invoke-QaApi 'tenant/users' 'Post' @{ email = $email }
    }
    $roles = Invoke-QaApi 'tenant/roles'
    $reader = $roles | Where-Object name -eq 'Consulta' | Select-Object -First 1
    if (-not $reader) { throw 'No existe el rol Consulta.' }
    if ($member.roleIds -notcontains $reader.id) {
        Invoke-QaApi "tenant/users/$($member.membershipId)/roles" 'Put' @{ roleIds = @($reader.id) } | Out-Null
    }
    Write-Host 'Usuario con rol Consulta verificado.'
}

Initialize-QaReader
