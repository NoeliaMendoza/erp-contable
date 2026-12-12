using System.Globalization;
using System.Net;
using System.Text;

namespace ERP.UnitTests.Frontend;

/// <summary>Respuestas ficticias de la API para recorrer las pantallas con datos realistas.</summary>
internal static class FrontendFixtures
{
    private const string SalesReport = """{"from":"2026-12-01","to":"2026-12-09","summary":{"count":0,"subtotal":0,"taxTotal":0,"total":0},"items":{"items":[],"totalCount":0,"page":1,"pageSize":8}}""";

    public static Func<HttpRequestMessage, HttpResponseMessage> Create()
    {
        var principal = Guid.NewGuid();
        string Paged(string items, int total) => $$"""{"items":[{{items}}],"totalCount":{{total}},"page":1,"pageSize":20}""";
        var stockRows = new (string Sku, string Name, int Qty, double Cost, double Total, int Min, bool Below)[] {
          ("DEMO-AGENDA","Agenda semanal",0,0,0,8,true),("DEMO-CARPETA","Carpeta archivadora A4",36,3.2,115.2,10,false),
          ("DEMO-MARCADOR","Marcador borrable azul",28,1.1,30.8,12,false),("DEMO-PAPEL","Resma de papel A4",6,4.95,29.7,10,true)};
        var stockItems = string.Join(",", stockRows.Select(s =>
          "{\"productId\":\"" + Guid.NewGuid() + "\",\"sku\":\"" + s.Sku + "\",\"name\":\"" + s.Name + "\",\"unitCode\":\"UND\",\"isActive\":true,\"quantityOnHand\":" + s.Qty
          + ",\"quantityReserved\":0,\"available\":" + s.Qty + ",\"averageCost\":" + s.Cost.ToString(CultureInfo.InvariantCulture)
          + ",\"totalValue\":" + s.Total.ToString(CultureInfo.InvariantCulture) + ",\"minStock\":" + s.Min + ",\"belowMinimum\":" + (s.Below ? "true" : "false") + "}"));
        var stock = "{\"warehouse\":{\"id\":\"" + principal + "\",\"code\":\"PRINCIPAL\",\"name\":\"Bodega principal\",\"isDefault\":true,\"isActive\":true},\"items\":" + Paged(stockItems, 4) + ",\"totalValue\":175.70}";
        var warehouses = $$"""[{"id":"{{principal}}","code":"PRINCIPAL","name":"Bodega principal","isDefault":true,"isActive":true}]""";
        var categories = Paged($$"""{"id":"{{Guid.NewGuid()}}","name":"Papelería","isActive":true},{"id":"{{Guid.NewGuid()}}","name":"Servicios técnicos","isActive":true},{"id":"{{Guid.NewGuid()}}","name":"Bebidas","isActive":false}""", 3);
        var units = Paged($$"""{"id":"{{Guid.NewGuid()}}","code":"HORA","name":"Hora","isActive":true},{"id":"{{Guid.NewGuid()}}","code":"KG","name":"Kilogramo","isActive":true},{"id":"{{Guid.NewGuid()}}","code":"UND","name":"Unidad","isActive":true}""", 3);
        var priceLists = Paged($$"""
        {"id":"{{Guid.NewGuid()}}","code":"MAYORISTA","name":"Precios al por mayor","description":null,"validFrom":"2026-01-01","validTo":"2026-12-31","isActive":true,
         "items":[{"id":"{{Guid.NewGuid()}}","productId":"{{Guid.NewGuid()}}","productSku":"DEMO-PAPEL","productName":"Resma de papel A4","unitCode":"UND","minQuantity":10,"unitPrice":4.5}]},
        {"id":"{{Guid.NewGuid()}}","code":"DISTRIB","name":"Distribuidores","description":null,"validFrom":null,"validTo":null,"isActive":false,"items":[]}
        """, 2);
        var unitId = Guid.NewGuid();
        string Prod(string sku, string name, string kind, double price, bool active, string? cat) =>
          "{\"id\":\"" + Guid.NewGuid() + "\",\"sku\":\"" + sku + "\",\"name\":\"" + name + "\",\"kind\":\"" + kind + "\",\"unitId\":\"" + unitId
          + "\",\"unitCode\":\"UND\",\"unitName\":\"Unidad\",\"price\":" + price.ToString(CultureInfo.InvariantCulture) + ",\"isActive\":" + (active ? "true" : "false")
          + ",\"vatTreatment\":\"Rate15\",\"categoryId\":null,\"categoryName\":" + (cat is null ? "null" : "\"" + cat + "\"") + "}";
        var products = Paged(string.Join(",", Prod("DEMO-AGENDA", "Agenda semanal", "Product", 6.5, true, "Papelería"), Prod("DEMO-CARPETA", "Carpeta archivadora A4", "Product", 4.8, true, "Papelería"),
          Prod("KIT-ESCOLAR", "Kit escolar básico", "Kit", 18, true, null), Prod("SERV-MANT", "Mantenimiento de equipos", "Service", 35, false, "Servicios técnicos")), 4);

        string Cust(int n, string name, string id, string? list) => "{\"id\":\"" + Guid.NewGuid() + "\",\"identificationType\":\"" + (id.Length == 13 ? "Ruc" : "Cedula") + "\",\"identificationNumber\":\"" + id + "\",\"name\":\"" + name
          + "\",\"email\":\"cliente" + n + "@example.invalid\",\"phone\":\"09912345" + n + "0\",\"address\":null,\"isActive\":" + (n == 4 ? "false" : "true") + ",\"identificationWarning\":null,\"priceListId\":null,\"priceListCode\":" + (list is null ? "null" : "\"" + list + "\"") + ",\"priceListName\":" + (list is null ? "null" : "\"Precios al por mayor\"") + "}";
        var customers = Paged(string.Join(",", Cust(1, "Academia Aurora", "1790012345001", null), Cust(2, "Estudio Cedro", "0102030405", "MAYORISTA"), Cust(3, "Librería Horizonte", "1712345678", null), Cust(4, "Taller Brisa", "0912345678", null)), 4);
        string Line(string name, double q, double p, double t) => "{\"id\":\"" + Guid.NewGuid() + "\",\"productId\":\"" + Guid.NewGuid() + "\",\"sku\":\"X\",\"name\":\"" + name + "\",\"quantity\":" + q.ToString(CultureInfo.InvariantCulture)
          + ",\"unitPrice\":" + p.ToString(CultureInfo.InvariantCulture) + ",\"discount\":0,\"taxRate\":15,\"taxAmount\":" + (t * 0.13).ToString("0.00", CultureInfo.InvariantCulture) + ",\"lineTotal\":" + t.ToString(CultureInfo.InvariantCulture) + "}";
        string Sale(string num, string cust, double total, bool credit, string line) => "{\"id\":\"" + Guid.NewGuid() + "\",\"number\":\"" + num + "\",\"customerName\":\"" + cust + "\",\"customerId\":null,\"saleDate\":\"2026-12-06\",\"status\":\"Confirmed\",\"subtotal\":" + (total / 1.15).ToString("0.00", CultureInfo.InvariantCulture)
          + ",\"taxTotal\":" + (total - total / 1.15).ToString("0.00", CultureInfo.InvariantCulture) + ",\"total\":" + total.ToString(CultureInfo.InvariantCulture) + ",\"electronicStatus\":\"NotRequested\",\"stockMovementId\":null,\"journalEntryId\":null,\"invoiceSequential\":null,\"accessKey\":null,\"establishmentCode\":null,\"emissionPointCode\":null,\"lines\":[" + line + "],\"isCredit\":" + (credit ? "true" : "false") + ",\"dueDate\":" + (credit ? "\"2026-12-21\"" : "null") + "}";
        var sales = Paged(string.Join(",", Sale("V-01a24c62b58071de83f1ffe00774", "Academia Aurora", 23, true, Line("Marcador borrable azul", 8, 2.5, 23)),
          Sale("V-01a24c62b2657843a5e9e3602a37", "Estudio Cedro", 75.04, true, Line("Resma de papel A4", 9, 7.25, 75.04)),
          Sale("V-01a24c62ae377c67a6e88eba7ebf", "Librería Horizonte", 89.70, false, Line("Carpeta archivadora A4", 12, 6.5, 89.70))), 3);
        var proformas = Paged("{\"id\":\"" + Guid.NewGuid() + "\",\"customerName\":\"Estudio Cedro\",\"createdOn\":\"2026-12-05\",\"validUntil\":\"2026-12-20\",\"status\":\"Vigente\",\"total\":120.75,\"convertedOrderId\":null}," +
          "{\"id\":\"" + Guid.NewGuid() + "\",\"customerName\":\"Academia Aurora\",\"createdOn\":\"2026-12-01\",\"validUntil\":\"2026-12-15\",\"status\":\"Convertida\",\"total\":46,\"convertedOrderId\":null}", 2);
        var orders = Paged("{\"id\":\"" + Guid.NewGuid() + "\",\"proformaId\":\"" + Guid.NewGuid() + "\",\"customerName\":\"Academia Aurora\",\"orderedOn\":\"2026-12-02\",\"status\":\"PendienteAprobacion\",\"total\":46,\"pendingQuantity\":4,\"isCredit\":true,\"dueDate\":\"2027-01-02\"}," +
          "{\"id\":\"" + Guid.NewGuid() + "\",\"proformaId\":\"" + Guid.NewGuid() + "\",\"customerName\":\"Librería Horizonte\",\"orderedOn\":\"2026-11-28\",\"status\":\"Entregado\",\"total\":89.7,\"pendingQuantity\":0,\"isCredit\":false,\"dueDate\":null}", 2);


        string Sup(int n, string name, string id, bool active) => "{\"id\":\"" + Guid.NewGuid() + "\",\"identificationType\":\"" + (id.Length == 13 ? "04" : "05") + "\",\"identificationNumber\":\"" + id + "\",\"name\":\"" + name + "\",\"email\":\"proveedor" + n + "@example.invalid\",\"phone\":\"022345" + n + "00\",\"address\":null,\"isActive\":" + (active ? "true" : "false") + "}";
        var suppliersJson = Paged(string.Join(",", Sup(1, "Papelera del Valle", "1790011122001", true), Sup(2, "Suministros Estación", "1790033344001", true), Sup(3, "Distribuidora Mirador", "0912345678", true), Sup(4, "Comercial Sauce", "1790055566001", false)), 4);
        var idTypes = """[{"sriCode":"04","name":"RUC"},{"sriCode":"05","name":"Cédula"},{"sriCode":"06","name":"Pasaporte"}]""";
        string PLine(string name, double q, double c) => "{\"id\":\"" + Guid.NewGuid() + "\",\"productId\":\"" + Guid.NewGuid() + "\",\"code\":\"DEMO-X\",\"name\":\"" + name + "\",\"unitCode\":\"UND\",\"quantity\":" + q.ToString(CultureInfo.InvariantCulture) + ",\"unitCost\":" + c.ToString(CultureInfo.InvariantCulture) + ",\"lineCost\":" + (q * c).ToString("0.00", CultureInfo.InvariantCulture) + "}";
        string Pur(string num, string sup, string status, double total, string? due, string lines) => "{\"id\":\"" + Guid.NewGuid() + "\",\"number\":\"" + num + "\",\"supplierId\":\"" + Guid.NewGuid() + "\",\"supplierName\":\"" + sup + "\",\"purchaseDate\":\"2026-12-01\",\"warehouseId\":\"" + principal + "\",\"status\":\"" + status + "\",\"totalCost\":" + total.ToString(CultureInfo.InvariantCulture) + ",\"stockMovementId\":null,\"journalEntryId\":null,\"lines\":[" + lines + "],\"dueDate\":" + (due is null ? "null" : "\"" + due + "\"") + "}";
        var purchasesJson = Paged(string.Join(",", Pur("C-01a24c62b83e736a8f52dc575dcb", "Comercial Sauce", "Draft", 126, "2026-12-26", PLine("Resma de papel A4", 30, 4.2)),
          Pur("C-01a24c62a6847243bbeef9ce285d", "Papelera del Valle", "Confirmed", 153.6, "2026-12-26", PLine("Carpeta archivadora A4", 24, 3.2) + "," + PLine("Agenda semanal", 16, 4.8)),
          Pur("C-01a24c62b43d7adeb9dbec2af154", "Distribuidora Mirador", "Confirmed", 39.6, null, PLine("Marcador borrable azul", 36, 1.1))), 3);
        string Doc(string num, string sup, string due, double bal) => "{\"id\":\"" + Guid.NewGuid() + "\",\"number\":\"" + num + "\",\"supplierId\":\"" + Guid.NewGuid() + "\",\"supplierName\":\"" + sup + "\",\"purchaseDate\":\"2026-11-01\",\"dueDate\":\"" + due + "\",\"totalCost\":" + bal.ToString(CultureInfo.InvariantCulture) + ",\"balance\":" + bal.ToString(CultureInfo.InvariantCulture) + "}";
        var payDocs = Paged(string.Join(",", Doc("C-01a24c62a6847243bbeef9ce285d", "Papelera del Valle", "2026-12-26", 153.6), Doc("C-01a24c62b1577942ae426350339d", "Suministros Estación", "2026-11-26", 74.25), Doc("C-01a24c62b43d7adeb9dbec2af154", "Distribuidora Mirador", "2026-12-26", 39.6)), 3);
        string Bal(string sup, double bal, int n) => "{\"supplierId\":\"" + Guid.NewGuid() + "\",\"supplierName\":\"" + sup + "\",\"balance\":" + bal.ToString(CultureInfo.InvariantCulture) + ",\"pendingDocuments\":" + n + "}";
        var payBalances = Paged(string.Join(",", Bal("Distribuidora Mirador", 39.6, 1), Bal("Papelera del Valle", 153.6, 1), Bal("Suministros Estación", 74.25, 1)), 3);


        var bankId = Guid.NewGuid();
        var banksJson = "[{\"id\":\"" + bankId + "\",\"name\":\"Banco Pichincha corriente\",\"lastFour\":\"4821\",\"isActive\":true}]";
        string Mov(string date, string reference, double amount, string desc, bool rec) => "{\"id\":\"" + Guid.NewGuid() + "\",\"date\":\"" + date + "\",\"reference\":\"" + reference + "\",\"amount\":" + amount.ToString(CultureInfo.InvariantCulture) + ",\"description\":\"" + desc + "\",\"purchasePaymentId\":null,\"reconciledAtUtc\":" + (rec ? "\"2026-12-05T10:00:00Z\"" : "null") + "}";
        var movementsJson = Paged(string.Join(",", Mov("2026-12-02", "TRF-0912", -153.6, "Transferencia a Papelera del Valle", false), Mov("2026-12-03", "DEP-1120", 89.7, "Depósito cliente Librería Horizonte", false), Mov("2026-12-04", "COM-0001", -2.5, "Comisión por transferencia", false)), 3);
        string Pay(string num, string sup, double amount) => "{\"id\":\"" + Guid.NewGuid() + "\",\"purchaseId\":\"" + Guid.NewGuid() + "\",\"purchaseNumber\":\"" + num + "\",\"supplierName\":\"" + sup + "\",\"paymentDate\":\"2026-12-02\",\"amount\":" + amount.ToString(CultureInfo.InvariantCulture) + ",\"reference\":\"TRF-0912\"}";
        var paymentsJson = Paged(string.Join(",", Pay("C-01a24c62a6847243bbeef9ce285d", "Papelera del Valle", 153.6), Pay("C-01a24c62b1577942ae426350339d", "Suministros Estación", 74.25)), 2);
        var summaryJson = "{\"from\":\"2026-12-01\",\"to\":\"2026-12-09\",\"accountCode\":\"1.1.1.02\",\"ledgerOpeningBalance\":5200,\"ledgerClosingBalance\":4980.4,\"ledgerNetMovement\":-219.6,\"statementNetMovement\":-66.4,\"difference\":-153.2,\"reconciledCount\":4,\"pendingCount\":3,\"discardedCount\":1}";
        var balancesJson = "[{\"bankId\":\"" + bankId + "\",\"name\":\"Banco Pichincha corriente\",\"accountCode\":\"1.1.1.02\",\"closingBalance\":4980.4},{\"bankId\":null,\"name\":\"Caja general\",\"accountCode\":\"1.1.1.01\",\"closingBalance\":350}]";

        string JLine(int n, string code, string name, double d, double c, string memo) => "{\"lineNumber\":" + n + ",\"accountId\":\"" + Guid.NewGuid() + "\",\"accountCode\":\"" + code + "\",\"accountName\":\"" + name + "\",\"debit\":" + d.ToString(CultureInfo.InvariantCulture) + ",\"credit\":" + c.ToString(CultureInfo.InvariantCulture) + ",\"memo\":\"" + memo + "\"}";
        string JEntry(string date, string desc, string status, string mod, string doc, double total, params string[] lines) => "{\"id\":\"" + Guid.NewGuid() + "\",\"accountingDate\":\"" + date + "\",\"description\":\"" + desc + "\",\"status\":\"" + status + "\",\"sourceModule\":\"" + mod + "\",\"sourceDocumentType\":\"" + doc + "\",\"sourceDocumentId\":\"" + Guid.NewGuid() + "\",\"postedAtUtc\":\"" + date + "T10:00:00Z\",\"totalDebit\":" + total.ToString(CultureInfo.InvariantCulture) + ",\"totalCredit\":" + total.ToString(CultureInfo.InvariantCulture) + ",\"lines\":[" + string.Join(",", lines) + "]}";
        var journalJson = Paged(string.Join(",",
            JEntry("2026-12-06", "Venta a crédito V-0007 a Academia Aurora", "Posted", "sales", "sale", 31.8,
                JLine(1, "1.1.02", "Cuentas por cobrar", 23, 0, "Academia Aurora"), JLine(2, "4.1.01", "Ventas", 0, 20, "Ingresos de venta"),
                JLine(3, "2.1.02", "IVA por pagar", 0, 3, "IVA calculado"), JLine(4, "5.1.01", "Costo de ventas", 8.8, 0, "Costo de mercancía vendida"),
                JLine(5, "1.1.03", "Mercadería", 0, 8.8, "Salida de inventario")),
            JEntry("2026-12-05", "Pago a Papelera del Valle por transferencia", "Posted", "purchases", "payment", 153.6,
                JLine(1, "2.1.01", "Proveedores", 153.6, 0, ""), JLine(2, "1.1.1.02", "Banco Pichincha", 0, 153.6, "TRF-0912")),
            JEntry("2026-12-03", "Recepción de compra C-0004", "Reversed", "purchases", "receipt", 74.25,
                JLine(1, "1.1.03", "Mercadería", 66.29, 0, ""), JLine(2, "1.1.04", "IVA en compras", 7.96, 0, ""), JLine(3, "2.1.01", "Proveedores", 0, 74.25, ""))), 3);


        HttpResponseMessage Respond(HttpRequestMessage req)
        {
            var url = req.RequestUri!.PathAndQuery;
            var body = url.Contains("sales/report") ? SalesReport
                : url.Contains("tenant/branches") ? "[]"
                : url.Contains("tenant/taxpayers") ? "[]"
                : url.Contains("tenant/users") ? "[]"
                : url.Contains("accounting/journal") || url.Contains("journal-entries") ? journalJson
                : url.Contains("suppliers/identification-types") ? idTypes
                : url.Contains("purchase-payables/documents") ? payDocs
                : url.Contains("purchase-payables/suppliers") ? payBalances
                : url.Contains("reconciliation/movements") ? movementsJson
                : url.Contains("reconciliation/payments") ? paymentsJson
                : url.Contains("reconciliation/summary") ? summaryJson
                : url.Contains("account-balances") ? balancesJson
                : url.Contains("purchase-bank-accounts") ? banksJson
                : url.Contains("api/v1/suppliers") ? suppliersJson
                : url.Contains("api/v1/purchases") ? purchasesJson
                : url.Contains("/customers") ? customers
                : url.Contains("sales/proformas") ? proformas
                : url.Contains("sales/orders") ? orders
                : url.Contains("/sales/suggested") ? "{}"
                : url.Contains("/api/v1/sales") ? sales
                : url.Contains("warehouses") ? warehouses
                : url.Contains("/stock") ? stock
                : url.Contains("categories") ? categories
                : url.Contains("units") ? units
                : url.Contains("price-lists") || url.Contains("pricelists") ? priceLists
                : products;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
        return Respond;
    }
}
