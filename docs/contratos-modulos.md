# Contratos entre módulos (v1)

Regla: un módulo **nunca** lee ni escribe tablas de otro. Usa interfaces de un proyecto `*.Contracts`.
Cambiar un contrato = PR revisado por productor **y** consumidores.

## Platform → todos
- `ITenantContext` (`ERP.BuildingBlocks.Tenancy`): `UserId`, `TenantId`, `Permissions`, `RequireTenantId()`.
- Permisos: cada módulo publica `IPermissionProvider` y constantes `XPermissions`. Códigos `modulo.recurso.accion`.
- Feature codes: `platform`, `accounting`, `sales`, `purchases`, `inventory`, `reporting`.

### Configuración empresarial y auditoría (PLAT-04 · #54)

La API opera siempre sobre la empresa resuelta por `ITenantContext`; no acepta `tenantId` en los DTOs de escritura.
Los recursos tenant-scoped aplican RLS. Permisos nuevos: `platform.tenant.manage` para editar el nombre empresarial,
`platform.taxpayers.manage` para datos tributarios, establecimientos y puntos de emisión, `platform.branches.manage`
para el estado de sucursales y `platform.audit.read` para consultar eventos.

| Operación | Ruta | Permiso |
|---|---|---|
| Consultar/editar nombre de empresa | `GET/PUT /api/v1/tenant/current` | `platform.tenant.read` / `platform.tenant.manage` |
| Consultar/editar contribuyentes | `GET /api/v1/tenant/taxpayers`, `PUT /api/v1/tenant/taxpayers/{id}` | `platform.taxpayers.read/manage` |
| Crear/editar establecimientos | `POST /api/v1/tenant/taxpayers/establishments`, `PUT .../establishments/{id}` | `platform.taxpayers.manage` |
| Crear/editar puntos de emisión | `POST /api/v1/tenant/taxpayers/emission-points`, `PUT .../emission-points/{id}` | `platform.taxpayers.manage` |
| Cambiar estado de sucursal | `PATCH /api/v1/tenant/branches/{id}/status` | `platform.branches.manage` |
| Consultar auditoría | `GET /api/v1/tenant/audit?fromUtc=&toUtc=&actorUserId=&action=` | `platform.audit.read` |

Las fechas de auditoría son instantes ISO-8601 UTC; la consulta devuelve hasta 200 eventos, del más reciente al más antiguo.
Cada evento conserva actor, empresa, fecha UTC, código de acción y referencia técnica (`tipo:id`); no almacena cuerpos,
secretos ni valores fiscales completos. Cada modificación y su evento se persisten juntos. El filtrado por tenant y la
política RLS impiden consultar los eventos de otra empresa. Los códigos de régimen tributario se guardan tal como se
reciben; este contrato no define un catálogo oficial ni reemplaza su validación con fuente SRI.

## Sesión del escritorio (Platform → Frontend, PLAT-01 · Reyes)

Interfaces en `ERP.Frontend.Shared/Session/AuthenticationContracts.cs`. Las pantallas y el cliente HTTP dependen
**solo** de ellas; nadie usa OpenIddict ni guarda tokens por su cuenta.

| Tipo | Uso |
|---|---|
| `IAuthenticationService` | `SignInAsync(email, password, ct)` valida las credenciales con la API por HTTPS y completa Authorization Code + PKCE. Devuelve `SignInResult` (`Succeeded` / `Cancelled` / `Failed` + mensaje). `SignOutAsync(ct)` cierra la sesión local. Evento `SessionEnded` (`SignedOut` / `Expired`). |
| `IAccessTokenProvider` | Lo consume `SessionHeadersHandler`: `GetAccessTokenAsync(ct)` devuelve el token vigente (lo renueva una vez si está por expirar) o `null`; `ReportUnauthorized(token)` cuando la API responde 401 → fin de sesión, **sin reintentos**. |
| `SessionState` | Se mantiene: perfil (`/api/v1/me`), empresa seleccionada, permisos y módulos habilitados (solo UX). |

Reglas:
- La API autentica con `Authorization: Bearer <token>`; `X-Tenant-Id` es solo la **selección** de empresa y el servidor
  valida membresía y permiso en cada solicitud (sin membresía → 403).
- Tokens solo en memoria; nunca en registros, archivos, capturas ni Git.
- `X-Dev-User` queda solo para Development/Testing (pruebas y `curl`); el escritorio deja de enviarlo.
- Un módulo nuevo **no** necesita tocar nada de esto: usa `ErpApiClient.GetAsync<T>` / `SendJsonAsync<T>`, que ya
  adjuntan token y empresa.

## Plan de cuentas (ACC-01, Romero)

El CRUD de `/api/v1/accounts` usa los permisos `accounting.accounts.read` y `accounting.accounts.write`.
Empresa y auditoría se obtienen del servidor. El código es texto normalizado y único por empresa,
incluso si la cuenta está inactiva; el padre pertenece a la misma empresa y no puede crear ciclos.
La desactivación conserva las relaciones y no desactiva hijos en cascada.
DTO, errores, migración y demostración: [modulos/contabilidad.md](modulos/contabilidad.md).
Este mantenimiento no implementa todavía el servicio de contabilización del siguiente apartado.

## Accounting.Contracts — ACUERDO-02 (#12) y ACC-04 (#36)

**Estado: base v1 e IVA aprobados por Noe e integrados en los PR #25 y #26; tarea #12 cerrada por Noe.**
Las firmas públicas existentes se conservan. La revisión y coordinación del productor con los consumidores
se mantiene para cambios posteriores. En el estado actual:

- **`IAccountingPostingService`** está implementado y probado (ACC-03 #17 + validación de períodos de #36):
  contabilización con cuentas validadas del plan, partida doble, trazabilidad, idempotencia y **validación
  obligatoria de período abierto** (`period_not_found` y `period_closed`, 422) dentro de la transacción
  compartida (#35, integrada en Compras y Ventas).
- **`IPostingAccountMap`** ya está publicado e implementado en `main` (PR #61, primera parte de #36):
  tabla `accounting.posting_account_map`, API `/api/v1/accounting/posting-accounts` y pantalla
  «Cuentas por operación». **Pendiente de consumo** por Ventas y Compras (ver
  [modulos/acc04-diseno.md](modulos/acc04-diseno.md) §11.2).
- **`IAccountingPeriodService`** publicado en `ERP.Modules.Accounting.Contracts` (`FindByDateAsync`,
  `RequireOpenForPostingAsync`, `ListAsync`).
- **`ITrialBalanceService`** publicado en `ERP.Modules.Accounting.Contracts` (`GetAsync(TrialBalanceQuery, CancellationToken)`):
  entrega complementaria de #36 para consulta del balance de comprobación (saldo inicial, movimientos del intervalo,
  saldo final, totales y conciliación con el libro diario) y reutilización en los estados financieros de #55.
- **`IGeneralLedgerService` y `IFinancialStatementsService`** publicados en `ERP.Modules.Accounting.Contracts` (#55, sobre la
  base ya integrada del PR #80): libro mayor paginado por cuenta y rango inclusivo, estado de resultados
  y estado de situación financiera calculados desde `ITrialBalanceService`.
- **Asientos manuales, balance de comprobación, mayor y estados iniciales** (#36 complementario + #55 para revisión de Noe):
  API `/api/v1/accounting/{trial-balance,manual-entries,ledger,statements/income-statement,statements/balance-sheet}` y pantallas
  en el escritorio; reutilizan `IAccountingPostingService.PostAsync` y `ITrialBalanceService`, manteniendo inmutable `/api/v1/journal-entries`.
- **Pendiente fuera de Contabilidad:** adopción de `IPostingAccountMap` en Ventas y Compras por sus responsables. PR #78 ya
  incorporó ajustes de inventario, reversos y devoluciones.
El estado de cada decisión y la revisión requerida por Noe, Compras y Ventas constan en [modulos/acuerdo02-propuesta.md](modulos/acuerdo02-propuesta.md).

## Activos fijos (ACT-01 #64)

La API de activos fijos pertenece a Contabilidad y usa el tenant confiable de `ITenantContext`:
`/api/v1/accounting/fixed-assets`. Ninguna solicitud acepta `tenant_id`. Códigos de cuenta y centros
se validan contra la empresa activa. Los permisos son `accounting.fixed-assets.read`,
`accounting.fixed-assets.write`, `accounting.fixed-assets.post`,
`accounting.fixed-assets.reverse` y `accounting.fixed-assets.reconcile`.

- `POST /fixed-assets` registra un activo con código único por empresa, cuentas del activo,
  depreciación acumulada, gasto y resultados de baja, y centro de costo opcional.
- `GET /fixed-assets/depreciation/preview?year=AAAA&month=MM` presenta el cálculo antes de
  contabilizar; `POST /fixed-assets/{assetId}/depreciation/{year}/{month}` contabiliza un activo
  en el período abierto mediante `IAccountingPostingService.PostAsync`. La depreciación lineal
  se calcula sobre costo menos residual, redondeada a centavos, y empieza el mes siguiente a la
  adquisición. El último cargo se limita al saldo depreciable. La tabla impide duplicar activo/período.
- `GET /fixed-assets/depreciation?year=AAAA&month=MM` consulta el detalle persistido.
- `POST /fixed-assets/{assetId}/disposals` recibe `operationId` estable, fecha, motivo y valor
  recibido; calcula valor en libros/utilidad/pérdida y publica el asiento por el servicio contable.
  El servicio de cuentas por operación aporta la cuenta de caja. La restricción única impide una
  baja vigente duplicada. Para reintentar la misma baja se conserva `operationId`.
- `POST /fixed-assets/disposals/{id}/reverse` y
  `POST /fixed-assets/depreciation/{id}/reverse` crean asientos de reverso; nunca editan o borran
  los asientos originales.
- `GET /fixed-assets/reconciliation` compara costo y depreciación acumulada del auxiliar con
  saldos del mayor por cuenta y expone la diferencia.

Los períodos de depreciación son mensuales; no se calcula prorrateo por días del mes. La cuenta
de costo, contrapartida de depreciación, gasto, utilidad y pérdida se guardan en el activo para
preservar la configuración histórica usada por sus asientos. La migración
`FixedAssetsAndDepreciation` activa RLS forzado para las tres tablas tenant-scoped y añade claves
foráneas compuestas al centro de costo, activo y asientos de la misma empresa.

### Entrada y resultado

Los módulos llaman a `IAccountingPostingService.PostAsync(PostingRequest, CancellationToken)`
dentro del servidor. No escriben directamente en tablas contables ni agregan un endpoint público de contabilización.

| Dato | Contrato |
|---|---|
| Empresa | `ITenantContext.RequireTenantId()` de la solicitud autenticada y autorizada; no se añade un TenantId editable al DTO |
| `IdempotencyKey` | Texto estable de la operación, generado a partir del módulo, tipo e ID persistente del documento |
| `SourceModule` | `purchases` o `sales` en este incremento; debe corresponder al módulo que confirma el documento |
| `SourceDocumentType` | `receipt` para la compra recibida; `invoice` para la venta del ejemplo |
| `SourceDocumentId` | UUID no vacío del documento de la empresa activa; el módulo propietario verifica su pertenencia |
| `AccountingDate` | `DateOnly` de la operación en Ecuador; no se sustituye por la fecha UTC del servidor |
| `Description` | Descripción no vacía; sin credenciales ni datos personales innecesarios |
| `Lines` | Al menos dos `PostingLine(AccountCode, Debit, Credit, Memo)`; Memo es opcional |

La empresa y el usuario de auditoría se obtienen del contexto confiable. Cada cuenta se resuelve por **código**
normalizado dentro de esa empresa y debe existir, estar activa y permitir movimientos. Una cuenta ajena,
inexistente, inactiva o no apta se rechaza sin revelar datos de otra empresa.

Cada línea usa `decimal` en USD, con debe XOR haber positivo, sin negativos y como máximo dos decimales.
La propuesta conserva la escala provisional existente de `AccountingMoney` (D-05); el servicio no redondea
ni agrega diferencias para cuadrar. El módulo origen debe enviar importes finales ya calculados.
La suma del debe debe ser exactamente igual a la del haber y mayor que cero. D-05 no se considera cerrada
para impuestos, descuentos, moneda extranjera ni reglas de redondeo adicionales.

El resultado es `PostingResult(JournalEntryId, AlreadyProcessed)`:

- Primera solicitud: ID del asiento persistido, `AlreadyProcessed = false`.
- Reintento idéntico: mismo ID, `AlreadyProcessed = true`; no se crean más asientos ni líneas.
- El resultado no equivale al commit del caso de uso: solo se comunica éxito al cliente después del commit global.

### Cuentas y responsabilidad de cada operación

| Operación | Quién solicita | Debe | Haber | Importe didáctico |
|---|---|---|---|---|
| Compra recibida al contado | Compras | Inventario | Caja | 30 |
| Ingreso de venta al contado | Ventas | Caja | Ventas | 20 |
| Costo de los productos vendidos | Ventas, con costo calculado por Inventario | Costo de ventas | Inventario | 12 |

**Propuesta concreta para revisar:** en el ejemplo sin IVA, una compra genera un asiento de dos líneas;
una venta de productos genera un solo asiento de cuatro líneas que incluye ingreso y costo.
Cuando corresponda IVA se agregan sus líneas dentro del mismo asiento, según el apartado siguiente.
Así la venta tiene una única clave
contable; no se confirma el ingreso dejando pendiente otro envío para su costo. Una venta exclusivamente
de servicios lleva solo las líneas de ingreso, sin movimiento ni costo de mercancía.

Inventario entrega el costo mediante `InventoryMovementResult.TotalCost`; Ventas no lo reemplaza por el precio
de venta ni lo recalcula leyendo tablas ajenas. Esta dependencia aún requiere implementar/acordar INV-03 y ACUERDO-01.

Cada empresa debe tener identificados los códigos de Caja, Inventario, Ventas y Costo de ventas antes de confirmar,
y los de IVA compras recuperable e IVA ventas por pagar cuando la operación los requiera.
Los códigos de los ejemplos siguientes son ficticios y no constituyen un plan obligatorio para todas las empresas.
La configuración de las ocho funciones por empresa ya existe en Contabilidad (`IPostingAccountMap`, primera
parte de #36): tabla `accounting.posting_account_map`, API `/api/v1/accounting/posting-accounts` y pantalla
«Cuentas por operación». La función de las cuentas de IVA sí se define aquí, sin imponer códigos universales.
Si falta una cuenta configurada, la operación se rechaza; no se crean cuentas ni se escogen otras automáticamente.

Para confirmar una compra al contado sin IVA, configure en la API los códigos del plan de la empresa mediante
`Purchases__PostingAccounts__<tenantId>__Inventory` y `Purchases__PostingAccounts__<tenantId>__Cash`.
Ambos códigos deben corresponder a cuentas activas y distintas que admitan movimientos.

De forma provisional, Ventas lee los códigos desde `Sales__PostingAccounts__<tenantId>__<Function>`: requiere
`Cash` y `Revenue` en toda venta; `VatPayable` cuando calcula IVA; y `Inventory` y `CostOfGoodsSold` cuando
hay líneas que controlan inventario. Son códigos de cuenta de la empresa activa, nunca nombres. La configuración
se valida antes de registrar el movimiento de stock.

`IPostingAccountMap` en `ERP.Modules.Accounting.Contracts` **ya existe** (primera parte de #36) y reemplazará
estas dos secciones de configuración: `ResolveAsync(funciones)` devuelve los códigos vigentes de la empresa del
contexto confiable del servidor y falla una sola vez con `posting_account_not_configured` (422) si alguna función
falta o su cuenta está inactiva o no admite movimientos. Ventas (#51) y Compras (#47) **todavía no lo consumen**:
la migración de cada uno es tarea de su responsable y los pasos están en
[`docs/modulos/acc04-diseno.md`](modulos/acc04-diseno.md) §11.2. Hasta entonces esta sección sigue vigente.

Ejemplos compilables de las solicitudes; definen datos, **no ejecutan el servicio todavía pendiente**:

```csharp
using ERP.Modules.Accounting.Contracts;

var purchaseId = Guid.Parse("0195a000-0000-7000-8000-000000000030");
var saleId = Guid.Parse("0195a000-0000-7000-8000-000000000020");
var date = new DateOnly(2026, 11, 20);

var purchase = new PostingRequest(
    IdempotencyKey: $"purchases:receipt:{purchaseId:D}",
    SourceModule: "purchases",
    SourceDocumentType: "receipt",
    SourceDocumentId: purchaseId,
    AccountingDate: date,
    Description: "Compra al contado: 10 cuadernos a USD 3",
    Lines:
    [
        new PostingLine("1.1.02", 30m, 0m, "Inventario"),
        new PostingLine("1.1.01", 0m, 30m, "Caja"),
    ]);

var sale = new PostingRequest(
    IdempotencyKey: $"sales:invoice:{saleId:D}",
    SourceModule: "sales",
    SourceDocumentType: "invoice",
    SourceDocumentId: saleId,
    AccountingDate: date,
    Description: "Venta al contado: 4 cuadernos a USD 5; costo total USD 12",
    Lines:
    [
        new PostingLine("1.1.01", 20m, 0m, "Caja"),
        new PostingLine("4.1.01", 0m, 20m, "Ventas"),
        new PostingLine("5.1.01", 12m, 0m, "Costo de ventas"),
        new PostingLine("1.1.02", 0m, 12m, "Inventario"),
    ]);
```

En la compra: debe = haber = 30. En la venta completa: debe = haber = 32 (ingreso 20 y costo 12).
El documento vendido conserva su importe de 20; 32 es la suma contable de las cuatro líneas.
Este ejemplo excluye impuestos, descuentos y crédito; no es configuración fiscal de producción.

### IVA de compras y ventas

Ampliación solicitada por Noe para ACUERDO-02. Define el tratamiento de una operación al contado con IVA;
no implementa todavía el cálculo comercial, un catálogo oficial, declaraciones, retenciones ni el servicio contable.

**Responsabilidades y datos fiscales.** Compras/Ventas calculan y validan el impuesto del documento antes de
solicitar el asiento. Usan el tratamiento del artículo (`VatTreatment`) y el código SRI aplicable, resuelto en
`TaxRateCatalog.Resolve(TaxKind.Iva, sriCode, taxDate)`. `taxDate` es la fecha del hecho generador tributario
que conserva el documento; no se sustituye automáticamente por `AccountingDate`, la hora del servidor o la fecha del reintento.
El enum no es un porcentaje ni un código SRI: su correspondencia debe estar configurada y verificada.

`Standard`, `ZeroRated`, `Exempt` y `NotSubject` son tratamientos distintos. Cero, exento y no objeto no se
convierten entre sí porque su importe de impuesto sea cero. Debe conservarse la clasificación del documento.
Para una tarifa aplicable se conserva un snapshot de código, porcentaje, base, impuesto, fecha tributaria,
versión/fuente del catálogo y tratamiento. La elegibilidad del IVA de compra como recuperable también se conserva.
Esos datos son responsabilidad del documento origen; `PostingRequest` sigue enviando códigos de cuenta e importes finales.
El enlace módulo/tipo/ID permite auditar desde el asiento al desglose fiscal del documento, sin leer tablas de otro módulo.

**Tarifas y verificación.** No fijar un porcentaje general en Contabilidad, Ventas, Compras ni en el producto.
El catálogo debe aportar vigencia y fuente oficial. Una tarifa ausente produce `tax_rate_not_found`;
un mapeo fiscal ausente o una tarifa no verificada bloquean la confirmación real, sin asumir cero.
`Resolve` comprueba existencia/vigencia, pero **no comprueba por sí mismo `VerificationStatus.Verificado`**;
esa comprobación corresponde al módulo origen. Los catálogos `Sintetico` sirven únicamente para pruebas aisladas.
`ITaxRateCatalogProvider` todavía no tiene implementación y no hay un catálogo oficial cargado en este repositorio;
esta definición no presenta esa dependencia como resuelta.

**Base y redondeo propuestos para el ejemplo.** Los precios de 3 y 5 son valores antes de IVA. Compras/Ventas
deben distinguir expresamente si sus precios incluyen el impuesto; no se aplica IVA otra vez sobre un total bruto.
Para el recorrido inicial se propone base por línea e IVA por línea a dos decimales con `decimal` y
`MidpointRounding.AwayFromZero`, sumando después los importes ya redondeados. D-05 y la compatibilidad de ese
cálculo con los documentos/comprobantes del equipo quedan sujetos a revisión; no se declara una regla universal del SRI.
Contabilidad recibe esos importes finales: no recalcula IVA ni inserta una diferencia para forzar el balance.
Si el desglose no coincide con los totales del documento, el módulo origen rechaza la confirmación.

**Cuentas por empresa.** Además de las cuatro cuentas base, identificar las siguientes cuando correspondan:

| Función | Tipo del plan y naturaleza del ejemplo | Uso |
|---|---|---|
| IVA compras recuperable | Activo, deudora | Debe por el IVA de adquisición que sí corresponda reconocer como recuperable |
| IVA ventas por pagar | Pasivo, acreedora | Haber por el IVA cobrado en la venta |

No se crea una cuenta automáticamente ni se reutiliza una cuenta de otra empresa. Los códigos ficticios del
ejemplo con IVA son `1.1.03` y `2.1.01`; cada empresa debe mapear sus códigos reales y permitir movimientos.
La configuración de mapeos se debe coordinar con el equipo aunque su pantalla/tabla completa corresponda a ACC-06.

**Compra con IVA recuperable.** Sea `IP` el IVA de la compra calculado por el módulo origen.
Si corresponde recuperar todo ese IVA, el asiento es:

| Cuenta | Debe | Haber |
|---|---|---|
| Inventario | 30 | 0 |
| IVA compras recuperable | IP | 0 |
| Caja | 0 | 30 + IP |

El IVA recuperable no se suma al costo del inventario. **No se presume que toda compra da derecho a crédito.**
Compras debe determinarlo según el documento y las reglas aplicables a la empresa. Si el IVA no es recuperable,
su destino como costo o gasto debe estar definido con Contabilidad e Inventario antes de confirmar; no se envía
a la cuenta de crédito tributario. El recorrido inicial no resuelve crédito parcial/proporcional ni permite confirmar
cuando ese tratamiento esté pendiente. La valoración del inventario debe ser coherente con cualquier IVA llevado al costo.

**Venta con IVA.** Sea `IV` el impuesto de la venta. Para productos, ingreso, IVA y costo se envían juntos:

| Cuenta | Debe | Haber |
|---|---|---|
| Caja | 20 + IV | 0 |
| Ventas | 0 | 20 |
| IVA ventas por pagar | 0 | IV |
| Costo de ventas | 12 | 0 |
| Inventario | 0 | 12 |

El impuesto cobrado se distingue del ingreso por ventas. El costo de salida es el valor ya determinado por
Inventario; no se calcula nuevamente IVA sobre ese asiento de costo. Una venta de servicios conserva las
líneas de Caja, Ventas e IVA cuando aplique, sin salida/costo de mercancía.
Cuando el impuesto sea cero se omite su línea contable, porque `PostingLine` no admite debe/haber ambos cero;
la clasificación fiscal cero/exento/no objeto permanece en el documento origen.

**Ejemplo principal de Ecuador con IVA general del 15%:** para la compra de base 30, IP = 4.50,
total pagado 34.50 y debe/haber 34.50. Para la venta de base 20, IV = 3.00, cobro total 23.00
y debe/haber del asiento completo 35.00 (23.00 + costo 12).
La referencia es la [Circular SRI NAC-DGECCGC25-00000006](https://www.sri.gob.ec/o/sri-portlet-biblioteca-alfresco-internet/descargar?id=236482f4-6125-42fd-b073-62c99d08233d&nombre=NAC-DGECCGC25-00000006.pdf),
que mantiene la tarifa general del 15% hasta que se modifique por decreto. No se extiende ese porcentaje
a artículos con tarifa cero, exentos, no objeto o a regímenes/fechas con una tarifa especial aplicable.
El siguiente helper obtiene el porcentaje del catálogo suministrado; no lo fija dentro de Compras/Ventas/Contabilidad,
no invoca el servicio ni valida la elegibilidad de un contribuyente. Las pruebas ejecutables usan un catálogo aislado,
que no sustituye el proveedor/catálogo oficial pendiente.
Su escenario presupone IVA de compra totalmente recuperable y precios antes de IVA:

```csharp
using ERP.Modules.Accounting.Contracts;
using ERP.Tributario.Tax;

static (PostingRequest Purchase, PostingRequest Sale) CreateVatExample(
    TaxRateCatalog catalog, string sriCode, DateOnly taxDate, Guid purchaseId, Guid saleId)
{
    var rate = catalog.Resolve(TaxKind.Iva, sriCode, taxDate);
    var purchaseVat = decimal.Round(30m * rate.Percentage / 100m, 2, MidpointRounding.AwayFromZero);
    var saleVat = decimal.Round(20m * rate.Percentage / 100m, 2, MidpointRounding.AwayFromZero);
    var purchaseLines = new List<PostingLine> { new("1.1.02", 30m, 0m, "Inventario") };
    if (purchaseVat > 0m)
    {
        purchaseLines.Add(new("1.1.03", purchaseVat, 0m, "IVA compras recuperable"));
    }

    purchaseLines.Add(new("1.1.01", 0m, 30m + purchaseVat, "Caja"));
    var saleLines = new List<PostingLine>
    {
        new("1.1.01", 20m + saleVat, 0m, "Caja"),
        new("4.1.01", 0m, 20m, "Ventas"),
    };
    if (saleVat > 0m)
    {
        saleLines.Add(new("2.1.01", 0m, saleVat, "IVA ventas por pagar"));
    }

    saleLines.Add(new("5.1.01", 12m, 0m, "Costo de ventas"));
    saleLines.Add(new("1.1.02", 0m, 12m, "Inventario"));
    var purchase = new PostingRequest($"purchases:receipt:{purchaseId:D}", "purchases", "receipt",
        purchaseId, taxDate, "Compra de prueba con IVA recuperable", purchaseLines);
    var sale = new PostingRequest($"sales:invoice:{saleId:D}", "sales", "invoice",
        saleId, taxDate, "Venta de prueba con IVA e inventario", saleLines);
    return (purchase, sale);
}
```

El helper iguala fecha tributaria y contable únicamente para este ejemplo. El módulo real debe conservar ambas
si difieren y comprobar que la tarifa sea oficial/verificada antes de confirmar o emitir; el helper acepta catálogos
sintéticos porque es un ejemplo aislado, no una ruta de producción. Para documentos con distintas tarifas,
se conserva el desglose fiscal por línea/grupo en el origen, sin aplicar una única tarifa a toda la factura.

El IVA forma parte del contenido protegido por la misma clave de idempotencia. Un reintento usa el snapshot
original y las mismas líneas; no vuelve a resolver otra tarifa con la fecha actual. Misma clave con IVA o total
distinto es conflicto, no otro asiento. Si falta tarifa, cuenta o tratamiento de recuperabilidad, la operación completa
debe fallar dentro del flujo de documento/stock/asiento ya descrito, sin éxito parcial.

**Fuentes y alcance:** [Circular SRI NAC-DGECCGC25-00000006](https://www.sri.gob.ec/o/sri-portlet-biblioteca-alfresco-internet/descargar?id=236482f4-6125-42fd-b073-62c99d08233d&nombre=NAC-DGECCGC25-00000006.pdf)
para la continuidad de la tarifa general del 15%, y [SRI: Impuesto al Valor Agregado](https://www.sri.gob.ec/impuesto-al-valor-agregado-iva)
para base, tratamientos y crédito sujeto a condiciones; consultadas para esta ampliación el 20/11/2026.
La tarifa del ejemplo se verifica con la circular específica, no solo con el texto general de la página informativa.
No se convierte en una constante del módulo ni sustituye la verificación de normativa por fecha/documento.
Retenciones, notas de crédito, declaraciones y crédito proporcional requieren sus propios acuerdos y no se habilitan aquí.
La separación del impuesto recuperable del costo de inventario del ejemplo también sigue la referencia de
[IAS 2, párrafo 11 (IFRS Foundation, edición 2021)](https://www.ifrs.org/content/dam/ifrs/publications/pdf-standards/english/2021/issued/part-a/ias-2-inventories.pdf),
que excluye del costo de compra los impuestos recuperables. Esta referencia contable no determina por sí sola
si una empresa tiene derecho al crédito tributario en Ecuador.

### Idempotencia y solicitudes simultáneas

- Clave canónica del ejemplo: `<modulo>:<tipo>:<uuid-en-formato-D>`, conservada en todos los reintentos.
  El emisor no genera otro UUID ni clave por intento y no reutiliza la clave para una corrección.
- La unicidad se aplica a `(tenant_id, idempotency_key)`, no globalmente. La misma clave en otra empresa
  es independiente; ninguna consulta de reintento debe saltarse el tenant.
- Propuesta para contenido repetido: comparar módulo, tipo, ID, fecha, descripción y todas las líneas,
  incluidos importes, Memo y orden, tras recortar textos y normalizar códigos de cuenta según ACC-01.
  El emisor debe conservar ese orden. Misma clave con datos distintos -> conflicto 409, sin sobrescribir.
- Buscar primero un asiento ya confirmado: si el reintento coincide, devolverlo aunque después se haya cerrado
  el período o desactivado una cuenta. Eso no autoriza un asiento nuevo con esas condiciones.
- La implementación de ACC-03 resuelve dos peticiones simultáneas con la restricción única de PostgreSQL:
  un `AnyAsync` previo no garantiza idempotencia, así que la inserción va dentro de un savepoint y, si otra
  solicitud gana la restricción, se revierte al savepoint y se lee el asiento ganador para compararlo.
  Hay prueba de integración con cuatro reintentos simultáneos sobre la misma clave.

### Fallos y transacción del documento completo

| Situación | Resultado del contrato propuesto |
|---|---|
| Descripción vacía | `DomainException`, `journal_description_required`, 422 |
| Líneas insuficientes o importes inválidos | `journal_min_lines`, `journal_line_negative`, `journal_line_side` o `journal_line_scale`, 422 |
| Asiento desbalanceado | `DomainException`, `journal_unbalanced`, 422 |
| Cuenta no disponible para esa empresa | `DomainException`, `posting_account_not_available`, 422; nuevo código propuesto |
| Origen o clave no válidos | `DomainException`, `posting_source_invalid`, 422 |
| Fecha sin período contable en la empresa | `DomainException`, `period_not_found`, 422 |
| Período cerrado | `DomainException`, `period_closed`, 422 |
| Cierre bloqueado por contabilizaciones activas | `ConflictException`, `period_close_busy`, 409 |
| Misma clave con contenido distinto | `ConflictException`, `posting_idempotency_conflict`, 409 |
| Cancelación, desconexión o fallo de base | No devolver un resultado de éxito; revertir la operación o consultar/reintentar con su misma identidad si el resultado quedó incierto |

Los códigos `journal_*`, `posting_*`, `period_not_found`, `period_closed` y `period_close_busy` están
implementados y probados contra PostgreSQL real: `AccountingPostingService` resuelve primero el reintento
idempotente (devolviendo el asiento original incluso tras cerrar un período y conservando 409 ante contenido
distinto) y para asientos nuevos valida el período con `AccountingDate` bajo bloqueo compartido `FOR SHARE`
en la misma conexión y transacción compartida (#35).

### Catálogo de períodos contables (ACC-04, #36)

Noe confirmó períodos mensuales e historial de creación, cierre y reapertura. La API usa la empresa del
contexto confiable; no acepta un identificador de empresa en el cuerpo.

| Endpoint | Permiso | Comportamiento |
|---|---|---|
| `GET /api/v1/accounting/periods` | `accounting.entries.read` | Lista paginada con `page` y `pageSize`, del período más reciente al más antiguo |
| `GET /api/v1/accounting/periods/{id}` | `accounting.entries.read` | Detalle del período de la empresa activa |
| `GET /api/v1/accounting/periods/{id}/history` | `accounting.entries.read` | Historial cronológico con acción, motivo, usuario e instante UTC |
| `POST /api/v1/accounting/periods` | `accounting.periods.close` | Cuerpo `{ year, month }`; crea el mes natural abierto y devuelve 201 |
| `POST /api/v1/accounting/periods/generate-year` | `accounting.periods.close` | Cuerpo `{ year }`; completa los meses faltantes sin sobrescribir ni reabrir los existentes |
| `POST /api/v1/accounting/periods/{id}/close` | `accounting.periods.close` | Cuerpo `{ reason }`, motivo opcional; espera acotada `lock_timeout = 5s` con `FOR UPDATE` |
| `POST /api/v1/accounting/periods/{id}/reopen` | `accounting.periods.close` | Cuerpo `{ reason }`, motivo obligatorio |

Años admitidos: 2000–2100; meses: 1–12; motivos: hasta 300 caracteres. Un cuerpo inválido se rechaza con 400.
Los conflictos `period_overlaps_existing`, `period_name_duplicated`, `period_already_closed`,
`period_already_open` y `period_close_busy` devuelven 409; un período inexistente o de otra empresa
devuelve 404. La generación anual es atómica y devuelve `year`, `created`, `skipped` y `periods`; un
solapamiento incompatible no deja meses creados parcialmente. Cada transición guarda su evento en la misma
transacción.

**La validación de períodos está activa en `AccountingPostingService`.** Antes de desplegar en un entorno
existente, cada empresa debe tener cargados sus períodos mensuales (pantalla «Períodos contables» o
`POST /api/v1/accounting/periods/generate-year`): nunca se crean automáticamente al contabilizar ni se
presume abierto un período faltante. No se concede automáticamente `accounting.entries.read` al rol «Consulta».

### Balance de comprobación y asientos manuales (entrega complementaria de #36)

Aunque #36 figura cerrada en el repositorio, esta entrega complementa su alcance para revisión de Noe sin modificar
tablas ni migraciones existentes (`accounting.accounts`, `accounting.journal_entries`, `accounting.journal_entry_lines`,
`accounting.accounting_periods`):

| Endpoint / Contrato | Permiso | Comportamiento |
|---|---|---|
| `GET /api/v1/accounting/trial-balance?from=&to=&account=&includeZero=` | `accounting.entries.read` | Rango inclusivo `[from, to]`. Calcula **saldo inicial** (`< from`), **movimientos del intervalo** (`[from, to]`) y **saldo final** (`<= to`), totales de columnas y conciliación contra todos los asientos contabilizados (automáticos, manuales, ajustes, devoluciones y reversos totales/parciales). Rango invertido devuelve `422 trial_balance_date_range_invalid`; una sola fecha sin su pareja devuelve `400`. |
| `ITrialBalanceService.GetAsync(TrialBalanceQuery, CancellationToken)` | Servidor a servidor | Publicado en `ERP.Modules.Accounting.Contracts`; reutilizable directamente por los futuros estados financieros de #55. Incluye `NaturalClosingBalance`, `Totals` filtrados y `Reconciliation.LedgerTotals` globales. |
| `POST /api/v1/accounting/manual-entries` | `accounting.entries.post` | Contabiliza asientos manuales vía `IAccountingPostingService.PostAsync`. Exige `operationId` (estable ante reintentos), `accountingDate`, `description` y `lines` (`accountCode`, `debit`, `credit`, `memo`). Devuelve `201 Created` si es nuevo y `200 OK` (`alreadyProcessed: true`) en reintento idéntico incluso tras el cierre del período, o `409 posting_idempotency_conflict` si cambia el contenido. |

Reglas de seguridad y trazabilidad para asientos manuales:
- El servidor impone `TenantId` desde el contexto activo de la sesión, el origen fijo `SourceModule = "accounting"`,
  `SourceDocumentType = "manual"`, `SourceDocumentId = operationId` e `IdempotencyKey = "accounting:manual:{operationId:D}"`.
  Los campos ajenos (`tenantId`, `sourceModule`, `sourceDocumentType`) se ignoran o nunca forman parte del contrato, por lo
  que no se puede elegir empresa ni suplantar documentos de Ventas, Compras o Inventario.
- `/api/v1/journal-entries` permanece estrictamente de solo lectura (`GET` y `GET /{id}`); `POST/PUT/DELETE` sobre
  `/api/v1/journal-entries` siguen respondiendo `405 Method Not Allowed`. Los asientos contabilizados nunca se editan ni borran.

### Libro mayor y estados financieros iniciales (ACC-05, #55)

Implementado sobre `feature/accounting-mayor-estados` (partiendo de la base integrada del PR `#80`), sin
migraciones ni cambios en tablas existentes; reglas contables y ejemplos en [modulos/acc05-mayor-estados.md](modulos/acc05-mayor-estados.md):

| Endpoint / Contrato | Permiso | Comportamiento |
|---|---|---|
| `GET /api/v1/accounting/ledger?accountId=&from=&to=&page=&pageSize=` / `IGeneralLedgerService` | `accounting.entries.read` | Saldo anterior (`< from`), movimientos en orden cronológico determinista (`accounting_date, posted_at_utc, journal_entry_id, line_number`) con `RunningBalance` continuo entre páginas y saldo final (`<= to`). Incluye cuentas inactivas con histórico, reversos/devoluciones y excluye borradores; no duplica hijas en padres. `404` si la cuenta no existe o es ajena; `422 general_ledger_date_range_invalid` si `from > to`. |
| `GET /api/v1/accounting/statements/income-statement?from=&to=` / `IFinancialStatementsService` | `accounting.entries.read` | Calculado desde `ITrialBalanceService` clasificando por `AccountKind` (`Income`: Haber - Debe; `Expense`: Debe - Haber), reflejando cuentas de naturaleza contraria y utilidad/pérdida. `422 income_statement_date_range_invalid` si `from > to`. |
| `GET /api/v1/accounting/statements/balance-sheet?asOf=` / `IFinancialStatementsService` | `accounting.entries.read` | Una sola consulta a `ITrialBalanceService` con inicio del año fiscal (`1 de enero` del año de `asOf`). Separa `EquityAccountsTotal`, `PriorPeriodsNetResult` (no cerrados `< 1 de enero`) y `CurrentPeriodNetResult` (`[1 de enero, asOf]`) sin duplicarlos, cumpliendo `TotalAssets = TotalLiabilities + TotalEquity`. |

### Configuración de cuentas y transacción del documento

`posting_account_not_configured` (422) lo lanza hoy **Ventas** (#51) al faltar una función en su mapeo provisional,
**antes** de llamar a `PostAsync` y antes de mover inventario, y además **ya lo emite el contrato**
`IPostingAccountMap.ResolveAsync` de Contabilidad (primera parte de #36), que lo usará cada consumidor cuando
migre. Compras usa actualmente `purchase_posting_accounts_invalid` para su configuración ausente o inválida.
Se distingue de `posting_account_not_available`, que es de
Contabilidad y significa que el código **sí** llegó pero no sirve en el plan de la empresa activa: no existe,
está inactivo o no admite movimientos. Al **guardar** la configuración de una función, una cuenta que existe pero
está inactiva o no admite movimientos devuelve `posting_account_not_postable` (422), distinto de las dos anteriores.
Las excepciones internas no son respuestas HTTP: el host las transforma a `ProblemDetails` con `code` y `traceId`
usando el manejador común. Se mantienen 400/401/403 para empresa ausente, autenticación y autorización según
los contratos existentes. No se convierte cualquier error de infraestructura en un rechazo de negocio 422.

El caso de uso de Compras/Ventas controla el commit. Documento, movimiento de stock y asiento deben
guardarse en **una misma conexión y transacción PostgreSQL**, manteniendo la empresa durante toda la operación.
Los servicios participantes no hacen commits propios ni cambian el tenant. Ante una excepción se revierte todo;
la interfaz no confirma una venta o recepción parcialmente guardada.

La confirmación de Compras y la de Ventas abren la transacción raíz con `InSharedTenantTransactionAsync`.
Inventario y Contabilidad se incorporan mediante `UseTransactionAsync`; las llamadas reciben el mismo
`SharedTenantTransactionContext` scoped por solicitud. El interceptor fija `app.tenant_id` y `app.user_id`
al iniciar la transacción raíz; como todos usan la misma conexión PostgreSQL, RLS conserva ese contexto hasta
commit o rollback. Los servicios participantes solo guardan sus cambios y propagan errores: nunca confirman
la transacción compartida.

Ejemplo del límite del caso de uso (simplificado):

```csharp
return await salesDb.InSharedTenantTransactionAsync(sharedTransaction, async ct =>
{
    salesDb.Sales.Add(sale);
    await salesDb.SaveChangesAsync(ct);
    var movement = await inventory.RegisterAsync(movementRequest, ct);
    var posting = await accounting.PostAsync(postingRequest(movement.TotalCost), ct);
    sale.Confirm(movement.MovementId, posting.JournalEntryId);
    await salesDb.SaveChangesAsync(ct);
    return ToResponse(sale);
}, cancellationToken);
```

El `DbContext` raíz es el único que confirma; si Inventario o Contabilidad falla, su excepción sale del callback
y la transacción raíz revierte documento, movimiento y asiento. Los contratos entre módulos siguen sin depender
de EF, Npgsql ni ASP.NET.
Referencia: [transacciones entre contextos en EF Core](https://learn.microsoft.com/en-us/ef/core/saving/transactions#cross-context-transaction).

La validación de período abierto está activa en `IAccountingPostingService.PostAsync`: usa `AccountingDate`
(fecha local de Ecuador), nunca crea períodos automáticamente ni presume abierto un mes faltante, y devuelve
`period_not_found` o `period_closed` (422) para asientos nuevos (respetando reintentos idempotentes previos).
La llamada al SRI es externa y se recupera por estados, no dentro de la transacción PostgreSQL. Si se separan
bases en el futuro, se requiere otro acuerdo sobre outbox/consistencia.

### Reversos y aceptación

`ReverseAsync(...)` conserva su firma: debe generar otro asiento auditable y enlazado al original,
nunca borrarlo ni modificar sus líneas. Fecha, motivo, permiso y período deben validarse.
No se habilita esa operación hasta acordar la corrección del documento y sus efectos sobre inventario;
un reverso contable por sí solo no anula una venta ni devuelve stock.

ACC-03 y ACC-04 (períodos, balance de comprobación y asientos manuales) ya cuentan con pruebas de integración contra
PostgreSQL real para: recorrido 30/20/12 con IVA 15% y con IVA cero, reintento idéntico y con contenido distinto (incluso
tras cerrar el período), concurrencia, cierre concurrente con espera acotada y cancelable, aislamiento entre empresas,
cuentas no disponibles, inmutabilidad de asientos, **rollback completo de documento, stock y asiento en Compras y Ventas**
ante período inexistente o cerrado (#35 + #36), **balance de comprobación** (fechas límite inclusivas, saldo inicial,
movimientos, saldo final, períodos sin movimientos, reversos y devoluciones, filtro por cuenta, conciliación y totales) y
**asientos manuales** (`accounting.entries.post`, identidad estable, control de empresa/origen, validaciones y permisos).
Quedan fuera de Contabilidad la adopción de `IPostingAccountMap` por Ventas (#51) y Compras (#47) y los estados
financieros completos (#55).

## Customers/Identification (Sales)

ACUERDO con Compras (Torres): el catálogo compartido de tipos de identificación usa estos valores:

| Valor API | Texto visible | Número máximo | Normalización |
|---|---|---|---|
| `04` | RUC | 13 caracteres | Código SRI; normalización y validación por `EcuadorIdentificationCatalog` |
| `05` | Cédula | 10 caracteres | Código SRI; normalización y validación por `EcuadorIdentificationCatalog` |
| `06` | Pasaporte | 20 caracteres | Código SRI; compacta y normaliza a MAYÚSCULAS |
| `07` | Consumidor final | 13 caracteres | Código SRI; debe ser `9999999999999` |
| `08` | Identificación del exterior | longitud abierta | Código SRI; compacta espacios y guiones |

Clientes y Proveedores persisten los códigos del catálogo compartido `EcuadorIdentificationCatalog`.
La migración convierte los valores antiguos `Ruc`, `Cedula`, `Pasaporte` y `ConsumidorFinal` a
`04`, `05`, `06` y `07`, respectivamente. RUC y cédula se validan con el catálogo tributario común;
no se mantiene un enum de identificación propio de Ventas.

Reglas comunes:

- Nombre obligatorio, máximo 200 caracteres.
- Email opcional, máximo 320 caracteres y formato válido.
- Teléfono opcional, máximo 30 caracteres.
- Dirección opcional, máximo 300 caracteres.
- Baja lógica; no se elimina físicamente.
- Unicidad por `(tenant_id, identification_type, identification_number)`.
- El mismo número puede existir en otra empresa o con otro tipo.

## API CRUD de clientes

Ruta: `/api/v1/customers`.

| Operación | Ruta | Permiso |
|---|---|---|
| Listar | `GET /api/v1/customers` | `sales.customers.read` |
| Detalle | `GET /api/v1/customers/{id}` | `sales.customers.read` |
| Crear | `POST /api/v1/customers` | `sales.customers.write` |
| Editar | `PUT /api/v1/customers/{id}` | `sales.customers.write` |
| Activar/desactivar | `PATCH /api/v1/customers/{id}/status` | `sales.customers.write` |

La lista usa paginación común y búsqueda por nombre, número, email o teléfono.
Crear o editar devuelve `409` ante duplicado compuesto por empresa, tipo y número.
Los identificadores ajenos responden `404`; sin sesión `401`; sin permiso o empresa ajena `403`.

## Inventory.Contracts (Mendoza)
- `IProductCatalog.GetByIdsAsync`: **implementado** (INV-01). Solo artículos de la empresa activa; incluye `VatTreatment` (Ventas resuelve el código SRI y el porcentaje vigente con `TaxRateCatalog`), `TracksInventory` y `Barcode`; detalle en [modulos/inventario.md](modulos/inventario.md).
- `IStockQueryService` (`GetStockAsync`, `GetStocksAsync`, `GetDefaultWarehouseAsync`) e `IInventoryMovementService.RegisterAsync`:
  **implementados** en INV-03 (#15) según ACUERDO-01 (#11), abajo. Ver «Estado de la implementación».

## Inventory.Contracts — ACUERDO-01 (#11)

**Estado: acordado e implementado en INV-03 (#15).** Define cómo Compras (Torres) y Ventas (Casas)
piden una entrada o salida de stock. Reemplaza la sección «ACUERDO-04» que se integró en el PR #30: era el mismo
tema con otro número; de ella se conservan la política sin stock negativo, la idempotencia, la consulta de existencias
y el fallo completo. Los importes de costo que devuelve Inventario son los que usan los asientos de ACUERDO-02 (#12).

### Quién pide qué

| Operación | Quién llama | `Kind` | `SourceModule` / `SourceDocumentType` | Costo unitario |
|---|---|---|---|---|
| Recepción de compra al contado | Compras (PUR-02) | `Entrada` | `purchases` / `receipt` | Obligatorio: el costo de la compra, sin IVA |
| Venta de productos | Ventas (SAL-02) | `Salida` | `sales` / `invoice` | `null`: lo calcula Inventario |
| Ajuste y transferencia | Nadie en este incremento | `Ajuste`, `Transferencia` | — | Rechazados con `inventory_movement_kind_not_supported` |

**Servicios y artículos sin control de inventario no generan movimiento.** El módulo origen consulta
`IProductCatalog.GetByIdsAsync` y solo envía las líneas con `TracksInventory = true`. Si ninguna línea controla
inventario (por ejemplo, una venta solo de servicios), no llama a `RegisterAsync`. Si envía un artículo sin control,
Inventario lo rechaza con `inventory_product_not_tracked`; no lo ignora en silencio.

### Datos de la solicitud

| Dato | Contrato |
|---|---|
| Empresa y usuario | `ITenantContext` de la solicitud autenticada; no hay `TenantId` en el DTO |
| `IdempotencyKey` | `<modulo>:<tipo>:<uuid-en-formato-D>` del documento, igual que en ACUERDO-02; la misma en cada reintento |
| `SourceDocumentId` | UUID del documento de la empresa activa; queda en el kardex para saber de dónde vino cada movimiento |
| `WarehouseId` | Bodega de la empresa activa. Cada empresa tiene una **bodega principal**: INV-03 crea las bodegas y agrega `IStockQueryService.GetDefaultWarehouseAsync` para obtenerla. El documento guarda la bodega usada |
| `MovementDate` | `DateOnly` de Ecuador del documento. Los movimientos se valoran **en el orden en que se registran**; no se recalcula la historia por fechas anteriores |
| `Lines` | Al menos una; cada artículo **una sola vez** (el módulo origen agrupa). Cantidad > 0 con escala máxima 4 |

### Existencias y costo

- **Sin stock negativo.** Una salida mayor que la existencia se rechaza completa con `inventory_insufficient_stock`
  (422); no se registra una parte. Decide D-06.
- **Costo promedio ponderado móvil** por artículo y bodega. Una entrada recalcula el promedio:
  `(existencia × promedio + cantidad × costo) / (existencia + cantidad)`. Una salida usa el promedio vigente y no lo cambia.
  El costo unitario se guarda con escala 4.
- `TotalCost` se devuelve en USD con **2 decimales** (redondeo `AwayFromZero`), que es la escala de los asientos
  (D-05). Compras lo usa para el debe de Inventario y Ventas para el par Costo de ventas / Inventario.
- **Concurrencia:** dos ventas simultáneas no pueden consumir la misma última unidad. INV-03 descuenta con una
  actualización condicional o un bloqueo de la fila de existencias dentro de la transacción; una consulta previa
  con `IStockQueryService` no garantiza el stock.
- `IStockQueryService.GetStockAsync(productId, warehouseId)` solo informa la disponibilidad para mostrarla en pantalla.
  Un saldo inexistente (`null`) se interpreta como 0 disponible; el disponible es `QuantityOnHand - QuantityReserved`,
  y `QuantityReserved` es 0 porque no hay reservas. INV-03 agrega la consulta de varios artículos para la pantalla de venta.

Ejemplo de la tarea, en una sola bodega: entrada de 10 cuadernos a USD 3 → existencia 10, promedio 3, `TotalCost` 30.
Salida de 4 → existencia 6, promedio 3, `TotalCost` 12.

```csharp
using ERP.Modules.Inventory.Contracts;

var receiptId = Guid.Parse("0195a000-0000-7000-8000-000000000030");
var invoiceId = Guid.Parse("0195a000-0000-7000-8000-000000000020");
var cuaderno = Guid.Parse("0195a000-0000-7000-8000-0000000000c1");
var bodega = Guid.Parse("0195a000-0000-7000-8000-0000000000b1"); // GetDefaultWarehouseAsync()
var date = new DateOnly(2026, 11, 20);

var entrada = new InventoryMovementRequest(
    IdempotencyKey: $"purchases:receipt:{receiptId:D}",
    SourceModule: "purchases",
    SourceDocumentType: "receipt",
    SourceDocumentId: receiptId,
    WarehouseId: bodega,
    Kind: InventoryMovementKind.Entrada,
    MovementDate: date,
    Lines: [new InventoryMovementLine(cuaderno, Quantity: 10m, UnitCost: 3m)]);   // TotalCost = 30

var salida = new InventoryMovementRequest(
    IdempotencyKey: $"sales:invoice:{invoiceId:D}",
    SourceModule: "sales",
    SourceDocumentType: "invoice",
    SourceDocumentId: invoiceId,
    WarehouseId: bodega,
    Kind: InventoryMovementKind.Salida,
    MovementDate: date,
    Lines: [new InventoryMovementLine(cuaderno, Quantity: 4m, UnitCost: null)]);  // TotalCost = 12
```

### Idempotencia

Mismas reglas que ACUERDO-02, para que Compras y Ventas manejen un solo criterio:

- Unicidad por `(tenant_id, idempotency_key)`. La misma clave en otra empresa es independiente.
- Reintento con el mismo contenido (módulo, tipo, documento, bodega, tipo de movimiento, fecha y líneas en el mismo orden):
  mismo `MovementId`, `AlreadyProcessed = true` y el **`TotalCost` original**, aunque el promedio haya cambiado después.
- Misma clave con contenido distinto: `ConflictException`, `inventory_idempotency_conflict`, 409, sin sobrescribir.
- Dos solicitudes simultáneas con la misma clave se resuelven con la restricción única de PostgreSQL, no con una consulta previa.

### Errores

| Situación | Código | HTTP |
|---|---|---|
| Sin líneas, artículo repetido, cantidad ≤ 0 o con más de 4 decimales | `inventory_lines_invalid`, `inventory_duplicate_product`, `inventory_quantity_invalid` | 422 |
| Entrada sin costo, costo negativo o con más de 4 decimales; Salida con costo | `inventory_unit_cost_required`, `inventory_unit_cost_invalid`, `inventory_unit_cost_not_allowed` | 422 |
| Artículo ajeno o inexistente, inactivo o sin control de inventario | `inventory_product_not_available`, `inventory_product_inactive`, `inventory_product_not_tracked` | 422 |
| Bodega ajena, inexistente o inactiva | `inventory_warehouse_not_available` | 422 |
| Existencia insuficiente para la salida | `inventory_insufficient_stock` | 422 |
| Ajuste o transferencia | `inventory_movement_kind_not_supported` | 422 |
| Módulo, tipo o clave no válidos | `inventory_source_invalid` | 422 |
| Misma clave con contenido distinto | `inventory_idempotency_conflict` | 409 |

Son `DomainException`/`ConflictException` del dominio; el host las convierte en `ProblemDetails` con `code`, como en el resto de la API.

### Fallos y transacción

Si el movimiento falla, **la compra o la venta no se confirma a medias**. El caso de uso de Compras o Ventas controla
el commit y, dentro de una sola transacción:

1. Guarda el documento.
2. Llama a `RegisterAsync` y obtiene `TotalCost` (solo si hay líneas con control de inventario).
3. Llama a `IAccountingPostingService.PostAsync` con los importes de ACUERDO-02.
4. Confirma. Ante cualquier excepción se revierte todo: documento, movimiento y asiento.

Las validaciones de catálogo, precio y stock fallan antes de confirmar el documento. Una respuesta incierta
(por ejemplo, se cortó la conexión) se reconcilia repitiendo con la **misma clave**; nunca se crea un segundo documento.

Compras guarda primero un borrador. En `POST /api/v1/purchases`, un `dueDate` informado registra una compra
a crédito. El vencimiento debe ser igual o posterior a `purchaseDate`. Omitirlo conserva el flujo al contado.
La recepción de una compra a crédito debita Inventario y acredita Cuentas por pagar con los códigos resueltos
por `IPostingAccountMap` para la empresa activa. Compras conserva el código de la cuenta por pagar del asiento
original para aplicar los pagos al mismo pasivo si el mapeo cambia después.

`GET /api/v1/purchase-payables/documents` lista compras a crédito confirmadas con saldo pendiente, ordenadas
por vencimiento. Se puede filtrar por `supplierId`. `GET /api/v1/purchase-payables/suppliers` agrupa el saldo y el
número de documentos pendientes por proveedor. `includeSettled=true` incluye los proveedores con compras a
crédito ya liquidadas. Ambos listados son paginados y requieren permiso de consulta de compras.

`GET /api/v1/purchase-payables/suppliers/{supplierId}/statement` devuelve el total a crédito, total pagado,
saldo, antigüedad y documentos paginados del proveedor de la empresa activa. Incluye documentos liquidados.
`asOf` fija el corte inclusivo de las fechas de compra y pago. Si se omite, se usa la fecha de Ecuador.
La antigüedad distribuye el saldo por días transcurridos desde el vencimiento, con tramos vigente,
1–30, 31–60, 61–90 y más de 90 días. Un proveedor de otra empresa devuelve 404.

`POST /api/v1/purchase-payables/documents/{id}/payments` requiere permiso de registro de pagos. Recibe
`idempotencyKey` (UUID), `amount` (USD positivo, hasta dos decimales) y `paymentDate` opcional. El pago
debita la cuenta por pagar del asiento original y acredita la cuenta de origen según el medio. Pago y asiento se
confirman en la misma transacción. Un monto superior al saldo devuelve 422. La misma clave con los mismos
datos devuelve el pago y el saldo posterior originales. Si se reutiliza con datos distintos, devuelve 409.

El registro de pagos admite `method` con los valores `Cash` y `BankTransfer`. Omitirlo mantiene el pago en
efectivo y usa la cuenta `Cash`. Una transferencia requiere `bankAccountId` y `reference`, y acredita el
código contable configurado para esa cuenta bancaria activa de la empresa. Contabilidad valida el código
al registrar el asiento. Medio, banco y referencia se comparan en los reintentos.

`GET /api/v1/purchase-bank-accounts` lista las cuentas bancarias activas para seleccionar el origen del pago.
Con el permiso `treasury.banks.manage`, `POST` en esa ruta registra nombre, últimos cuatro dígitos y código
contable. `PATCH /api/v1/purchase-bank-accounts/{id}/status` cambia su estado y conserva el historial de pagos.

`POST /api/v1/purchase-bank-accounts/{id}/statements/preview` recibe el contenido de un CSV en `csv` y
requiere `treasury.banks.manage`. El encabezado es `date,reference,amount,description`. Se usa fecha
`AAAA-MM-DD`, punto decimal y montos negativos para egresos o positivos para ingresos. La vista previa
devuelve filas aceptadas y observaciones por registro, contando el encabezado como el primero. Detecta
duplicados dentro del archivo y respecto a importaciones anteriores de la misma cuenta, por fecha,
referencia sin distinguir mayúsculas y monto. El límite es 1000 movimientos y 256 000 caracteres.
La vista previa se limita a una cuenta activa de la empresa y no guarda movimientos.

`POST /api/v1/purchase-bank-accounts/{id}/statements/import` recibe el mismo CSV y vuelve a validarlo.
Las filas inválidas impiden la importación y devuelven 422. Los duplicados se omiten y la respuesta indica
cuántas filas se importaron y cuántas se omitieron. Las importaciones simultáneas de una cuenta se serializan
y el índice único protege el extracto ante reintentos. Importar registra movimientos del extracto para
su conciliación posterior.

Cada fila nueva requiere un período contable abierto para su fecha. Si alguna no lo tiene,
la importación completa se rechaza con 422. Los duplicados se omiten antes de esa validación,
de modo que un reintento de un extracto ya importado funciona después del cierre.

La conciliación bancaria usa `/api/v1/purchase-bank-accounts/{bankId}/reconciliation` y requiere
`treasury.banks.manage`. `GET /api/v1/purchase-bank-accounts/reconciliation` permite seleccionar también
cuentas inactivas que conservan movimientos históricos. `GET /movements` lista movimientos pendientes y `?reconciled=true` muestra
los asociados. `GET /payments` lista transferencias registradas para esa cuenta que siguen pendientes.
Con `?movementId={id}`, devuelve sugerencias para un egreso pendiente de esa cuenta. Filtra por importe
exacto y fechas a un máximo de siete días de distancia. Prioriza la referencia coincidente sin distinguir
mayúsculas y después la fecha más cercana. Consultar sugerencias no crea asociaciones.
Los dos listados son paginados. `POST /movements/{movementId}/match` recibe `paymentId` y registra
una asociación uno a uno. El movimiento debe ser un egreso de la misma cuenta y por el importe exacto
del pago. Las fechas y referencias se muestran para revisión manual. Un reintento con la misma pareja
devuelve el vínculo original. Reutilizar un movimiento o pago en otra asociación devuelve 409.
La conciliación utiliza el asiento que ya generó el pago.

Ventas registra cobros bancarios de ventas a crédito confirmadas con
`POST /api/v1/sales/{saleId}/collections` y permiso `sales.receivables.collect`.
Recibe `idempotencyKey`, `date`, `amount`, `bankAccountId` y `reference`. Valida el saldo,
la cuenta bancaria activa de la empresa y el período contable. El asiento debita la cuenta del
banco y acredita la cuenta por cobrar del asiento original de la venta. El cobro y el asiento
se confirman en la misma transacción. El estado de cuenta resta cobros y devoluciones.
La cancelación y la devolución de una venta con cobros requieren un flujo de reintegro.
Contabilidad identifica el asiento con origen `sales/collection` y el UUID del cobro.

`GET /movements/{movementId}/collection-candidates` sugiere cobros de la misma cuenta bancaria por
importe exacto y hasta siete días de diferencia. Prioriza referencia y fecha.
`POST /movements/{movementId}/match-collection` recibe `collectionId` y concilia el ingreso con la línea
bancaria del asiento del cobro. Ambas operaciones se limitan a la empresa activa y requieren `treasury.banks.manage`.
El vínculo al asiento permite identificar el cobro en `collectionId` sin almacenar una segunda asociación.
Una asociación nueva exige períodos abiertos para la fecha del movimiento y la fecha del pago.
El reintento de la pareja original sigue devolviendo el vínculo después del cierre.
`POST /movements/{movementId}/discard` recibe `reason` de 1 a 250 caracteres y descarta una partida
pendiente de un período abierto. Guarda el motivo, usuario y fecha del descarte. Repetir el mismo
motivo devuelve el descarte original. Descartar una partida conciliada o conciliar una descartada
devuelve 409. `GET /movements?discarded=true` lista las partidas descartadas. Sus importes siguen
formando parte del movimiento neto del extracto y el resumen las cuenta por separado.

`GET /movements/{movementId}/journal-candidates` consulta líneas contabilizadas de la cuenta del banco
con importe exacto (Debe menos Haber) y fecha a un máximo de siete días. Prioriza la referencia en
la descripción o el concepto de la línea y después la fecha más cercana. Excluye los asientos de
pagos de Compras, que se consultan como transferencias. Devuelve el identificador de asiento y el
número de línea de cada candidato, además de los datos del documento origen. La consulta no crea vínculos.

`POST /movements/{movementId}/match-journal-line` recibe `journalEntryId` y `lineNumber`. Verifica
la cuenta contable, el importe con signo y los períodos de ambas fechas. La selección manual puede
usar fechas fuera del margen de sugerencias. Solo puede asociarse una línea por partida y cada línea
puede usarse una vez por empresa. Repetir la misma asociación devuelve el vínculo original. Un
conflicto con otra conciliación o un descarte devuelve 409. La asociación no genera asientos.
La migración `PurchaseBankJournalReconciliation` agrega las columnas del vínculo y su índice único.
Para revertirla conservando la integridad de la base, primero deben resolverse los vínculos con
líneas de asiento que se hayan registrado. La restricción anterior impide revertir si aún existen.

`GET /api/v1/treasury/account-balances?asOf=AAAA-MM-DD` lista las cuentas bancarias habilitadas
con cuenta contable activa e imputable y la cuenta vigente de Caja, si está configurada y no figura ya
como banco. Los saldos acumulados se expresan como Debe menos Haber. El endpoint requiere `treasury.banks.manage`.
`GET /summary?from=AAAA-MM-DD&to=AAAA-MM-DD` bajo la ruta de conciliación devuelve el saldo contable
inicial y final, el movimiento neto contable, el movimiento neto del extracto y los conteos de
partidas conciliadas y pendientes del intervalo inclusivo. La diferencia es el movimiento neto
del extracto menos el movimiento neto contable. El CSV no contiene un saldo bancario de apertura.
`GET /movements` admite el mismo par de fechas opcional para filtrar tanto pendientes como conciliados.
Una sola fecha o un intervalo invertido devuelve 422.

Al confirmar la recepción, Compras abre la transacción y los contextos de
Inventario y Contabilidad se incorporan a ella. Si falla la recepción o el asiento, el documento queda como borrador.
El reintento de una compra confirmada devuelve los identificadores originales. Ventas también abre una transacción
compartida al confirmar; el rollback conjunto de documento, stock y asiento está cubierto por prueba de integración
en PLAT-03 (#35).
Si en el futuro se separan las bases, se necesita otro acuerdo de compensación u *outbox*; no se acepta éxito parcial.

### Fuera de este acuerdo

Devoluciones, anulaciones, ajustes, transferencias, reservas, lotes y series. Los movimientos no se editan ni se
borran: una corrección futura será un movimiento nuevo enlazado al original, igual que los reversos contables.

### Decisiones para revisar

1. Sin stock negativo (D-06).
2. Costo promedio ponderado móvil por artículo y bodega; `TotalCost` con 2 decimales.
3. Una bodega principal por empresa; Compras y Ventas guardan la bodega en su documento.
4. El módulo origen agrupa las líneas por artículo y no envía servicios ni artículos sin control.
5. Misma clave e idempotencia que ACUERDO-02.
6. Orden documento → stock → asiento en una sola transacción.

### Estado de la implementación (INV-03, #15)

`InventoryStockService` cumple este acuerdo: costo promedio móvil, bodegas con principal por empresa, los
códigos `inventory_*` de la tabla de errores, 409 ante la misma clave con otros datos y rechazo de ajustes y
transferencias. **Concurrencia:** los saldos del movimiento se bloquean (`SELECT … FOR UPDATE`, en orden de artículo)
y la misma clave se serializa con `pg_advisory_xact_lock`; la base además tiene `CHECK (quantity_on_hand >= 0)`.

Ventas ya llama con `sales:invoice:<id>`, sin costo, una línea por artículo, y usa `TotalCost` como costo de ventas.

Sigue pendiente, fuera de INV-03:

| Tema | Hoy | Dónde se resuelve |
|---|---|---|
| Transacción compartida en Ventas | Compras y Ventas abren la transacción raíz compartida; Inventario y Contabilidad se enlistan en ella. | PLAT-03 (#35) |
| Cuentas del asiento de venta | **Resuelto** (#51): códigos del plan leídos de `Sales:PostingAccounts:<tenantId>:<Function>`, validados antes de mover stock | Mapeo **provisional**; `IPostingAccountMap` ya existe (primera parte de #36) y lo reemplaza cuando Ventas y Compras migren (acc04-diseno.md §11.2) |
| Bodega de la venta | Ventas recibe `WarehouseId` en la solicitud | Usar `GetDefaultWarehouseAsync` y guardarla en el documento (SAL-02) |

## Tributario (`ERP.Tributario`)
- `EcuadorIdValidator` (sintáctico), `TaxRateCatalog` / `ITaxRateCatalogProvider` (tarifas por vigencia, nunca constantes), contratos SRI (`ISriGateway`, `IElectronicDocumentSigner`, `IAccessKeyGenerator`, `IElectronicDocumentXmlBuilder`).
  ACUERDO-03 fija simulación como nivel de esta entrega; el ambiente de pruebas y producción requieren inputs y verificaciones documentados en
  [`docs/validaciones/acuerdo-sri-nivel-entrega.md`](validaciones/acuerdo-sri-nivel-entrega.md).
- `EcuadorIdentificationCatalog` es la lista compartida por Clientes y Proveedores. Mantiene el código SRI, nombre y reglas de validación/uso para cada tipo; Ventas y Compras no deben declarar catálogos paralelos.

| Tipo | Código SRI | Regla del número | Clientes | Proveedores |
|---|---:|---|:---:|:---:|
| RUC | `04` | 13 dígitos; validación sintáctica con `EcuadorIdValidator` | Sí | Sí |
| Cédula | `05` | 10 dígitos; validación sintáctica con `EcuadorIdValidator` | Sí | Sí |
| Pasaporte | `06` | Texto de hasta 20 caracteres | Sí | Sí |
| Consumidor final | `07` | `9999999999999` | Sí | No |
| Identificación del exterior | `08` | Texto | Sí | Sí |

Normalización común: eliminar espacios y guiones antes de validar o guardar. El pasaporte además se convierte a mayúsculas. El módulo de Compras rechaza `07`, porque un proveedor siempre debe tener una identificación propia.

## Reporting ← módulos
- Cada módulo publica consultas de lectura (proyecciones) en su `*.Contracts` cuando Reporting las necesite. Prohibido el acceso directo a tablas ajenas.

Para el resumen REP-01, el escritorio consume estas proyecciones REST publicadas por los módulos:

- Ventas expone `GET /api/v1/sales/report?from=YYYY-MM-DD&to=YYYY-MM-DD&page=&pageSize=` con el total de ventas confirmadas del periodo y sus filas paginadas. La suma y el filtro por estado se calculan en Ventas, no en el escritorio.
- Inventario expone `GET /api/v1/stock?...&belowMinimum=true`; el filtro compara `OnHand` con `MinStock` en Inventario y devuelve `BelowMinimum` junto con la página de existencias.
- Ambas consultas se ejecutan con la empresa activa de la sesión y sus permisos (`sales.invoices.read` e `inventory.kardex.read`). Reporting no consulta tablas de Ventas o Inventario directamente ni conserva datos de una empresa anterior.

## Convenciones CRUD comunes (v1)

Todo módulo nuevo sigue este patrón (implementado primero en Inventario):

- Rutas: `GET /api/v1/{recurso}` (lista), `GET /{id}`, `POST`, `PUT /{id}`, `PATCH /{id}/status` `{ isActive }`. Sin borrado físico: baja lógica.
- Paginación: `page` desde 1, `pageSize` 20 por defecto y máximo 100 (valores fuera de rango se ajustan), `search` opcional. Respuesta `PagedResult<T>` (`ERP.BuildingBlocks.Paging`): `items`, `totalCount`, `page`, `pageSize`, orden estable.
- Permisos: `modulo.recurso.read` y `modulo.recurso.write`.
- Errores (`ProblemDetails` con `code` y `traceId`): 400 validación con `errors` por campo · 401 sin sesión · 403 sin permiso o empresa ajena · 404 no existe en la empresa activa · **409 duplicado o conflicto** (`ConflictException`) · 422 otra regla de negocio (`DomainException`).
- Códigos de texto (SKU, código de unidad…): recortar espacios y MAYÚSCULAS; únicos por empresa.
- Escritorio: cada módulo crea su cliente (p. ej. `InventoryApi`) sobre `ErpApiClient.GetAsync<T>` / `SendJsonAsync<T>` sin editar el cliente común.

## API pública v1 (escritorio)
| Método | Ruta | Permiso |
|---|---|---|
| GET | `/api/v1/me` | autenticado |
| GET/POST/PUT/PATCH | `/api/v1/accounts` · `/{id}` · `/{id}/status` | `accounting.accounts.read` / `.write` |
| GET | `/api/v1/tenant/current` | `platform.tenant.read` |
| GET | `/api/v1/tenant/branches` · `/{id}` | `platform.branches.read` |
| POST | `/api/v1/tenant/branches` | `platform.branches.manage` |
| GET/POST/PUT/PATCH | `/api/v1/units` · `/{id}` · `/{id}/status` | `inventory.units.read` / `.write` |
| GET/POST/PUT/PATCH | `/api/v1/categories` · `/{id}` · `/{id}/status` | `inventory.categories.read` / `.write` |
| GET/POST/PUT/PATCH | `/api/v1/products` · `/{id}` · `/{id}/status` | `inventory.products.read` / `.write` |
| GET | `/api/v1/stock?warehouseId=&page=&pageSize=&search=&belowMinimum=` | `inventory.kardex.read` |
| GET/POST/PUT/PATCH | `/api/v1/suppliers` · `/{id}` · `/{id}/status` | `purchases.suppliers.read` / `.write` |
| GET | `/api/v1/suppliers/identification-types` | `purchases.suppliers.read` |
| GET/POST/PUT/PATCH | `/api/v1/customers` · `/{id}` · `/{id}/status` | `sales.customers.read` / `.write` |
| GET | `/api/v1/sales?page=&pageSize=&search=` | `sales.invoices.read` |
| GET | `/api/v1/sales/report?from=&to=&page=&pageSize=` | `sales.invoices.read` |
| POST | `/api/v1/sales/confirm` | `sales.invoices.issue` |
| GET | `/api/v1/tenant/taxpayers` | `platform.taxpayers.read` |

Los modelos del escritorio (`ERP.Frontend.Shared/Api/ApiModels.cs`) se mantienen sincronizados manualmente con estos DTO.

### Ventas (SAL-02)

`POST /api/v1/sales/confirm` requiere `customerId`, `idempotencyKey`, `warehouseId` y `lines`; cada línea requiere
`productId` y `quantity`. `saleDate` y `discount` son opcionales. El nombre del cliente se obtiene del registro
activo de la empresa autenticada; ya no se acepta `customerName` como dato de la solicitud. El historial devuelve
`PagedResult<SaleResponse>` y permite buscar por número de venta o nombre del cliente.
La fuente temporal de los códigos contables para confirmar una venta se documenta arriba; no se buscan cuentas
por nombre ni se usan códigos universales.
En `POST /api/v1/customers`, `identificationType`, `identificationNumber` y `name` son obligatorios; los datos
de contacto son opcionales. Las pantallas del escritorio deben usar un cliente registrado y activo para confirmar.

### Ventas: secuenciales y factura simulada (SAL-03 · #37)

`POST /api/v1/sales/confirm` acepta opcionalmente `establishmentId`, `emissionPointId` y
`simulateElectronicInvoice` (por defecto `false` para mantener compatibilidad). Si se solicita la simulación,
Ventas consulta el proveedor interno `IElectronicInvoiceIssuerProvider` de `Platform.Contracts`; la empresa,
RUC y datos del emisor siempre salen del contexto y perfil del servidor. Los IDs permiten elegir una serie
habilitada; no se acepta RUC ni `tenantId` del cuerpo. Cuando hay más de una serie elegible, el cliente debe
indicar establecimiento y punto de emisión.

La respuesta `SaleResponse` agrega `invoiceSequential`, `accessKey`, `establishmentCode` y
`emissionPointCode`. Las transiciones son locales y simuladas (`SimulatedGenerated` → `SimulatedSigned` →
`SimulatedAuthorized`); no se firma criptográficamente ni se transmite al SRI. El XML validado se conserva
internamente y no se expone en el DTO. El estado final no acredita firma ni autorización tributaria.
El contador se particiona por empresa, establecimiento, punto de emisión y tipo de comprobante `01`, y se
incrementa con bloqueo dentro de la transacción compartida de confirmación. El XSD oficial 2.1.0 y su fuente
están registrados en [la matriz normativa](validaciones/matriz-normativa.md).

Clientes envía `identificationType` con los códigos SRI `04` RUC, `05` cédula, `06` pasaporte, `07`
consumidor final y `08` identificación del exterior. La migración convierte los valores enum anteriores;
el código `08` no tiene valor enum legado equivalente para revertir. Aplicar con
`dotnet ef database update --project src/Backend/ERP.Modules.Sales --startup-project src/Backend/ERP.DbMigrator --context SalesDbContext`;
revertir con `dotnet ef database update 20261202145917_SaleReturns --project src/Backend/ERP.Modules.Sales --startup-project src/Backend/ERP.DbMigrator --context SalesDbContext`.
El `Down` rechaza la reversión mientras existan clientes con identificación `08`.

## ACUERDO-04 (#34) — anulaciones y devoluciones

**Estado: propuesta para revisión de Mendoza, Casas, Torres y Romero.** Este apartado define el comportamiento
que se propone para INV-04 (#39) y sus consumidores. Su presencia no implementa las operaciones ni demuestra
la aprobación de los participantes. ACUERDO-01 y ACUERDO-02 siguen vigentes para las operaciones originales.

### Alcance y condiciones previas

La propuesta cubre la devolución parcial y la anulación del importe pendiente de una venta confirmada o una
recepción de compra confirmada, incluyendo documentos que contienen servicios. Los borradores se gestionan por
su propio módulo. Cada operación de corrección es un nuevo registro asociado al original y conserva actor, empresa,
fecha, motivo y resultado. El documento, movimiento y asiento originales permanecen consultables e inmutables.

La implementación de extremo a extremo requiere PLAT-03 (#35), períodos y cuentas por empresa de ACC-04 (#36),
INV-04 (#39) y el comportamiento de comprobantes de SAL-03 (#37). PLAT-03 ya conecta la confirmación de Ventas
con la transacción compartida. El reverso total y los ajustes de inventario verifican el período al contabilizar.
Queda por conectar las correcciones comerciales y parciales antes de habilitar la operación completa.

### Anulación total y devolución parcial

| Operación | Documento y cantidades | Inventario | Contabilidad |
|---|---|---|---|
| Anulación total, sin correcciones anteriores | Cancela todas las líneas y cantidades del documento confirmado. | Invierte los movimientos originales de artículos controlados. | Invierte el asiento original completo, enlazando ambos asientos. |
| Devolución parcial | Indica las líneas originales y cantidades positivas que se devuelven. | Registra la cantidad devuelta de cada artículo controlado. | Contabiliza los componentes con importe no nulo y conserva el vínculo al asiento original. |
| Corrección del saldo después de una devolución | Solo comprende las cantidades e importes aún no corregidos. | Invierte únicamente lo pendiente. | Compensa únicamente el saldo pendiente del asiento. |

Una devolución de venta genera entrada de inventario. Una devolución de compra genera salida de la bodega de la
recepción original. Los servicios y artículos sin control no generan movimiento de stock. Conservan su corrección
comercial y contable cuando corresponda. La confirmación debe impedir que la suma de devoluciones y anulaciones
supere la cantidad o el importe original de cada línea, incluso con solicitudes simultáneas.

La corrección conserva su propia fecha contable local de Ecuador y requiere un período abierto para esa fecha.
No se modifica el período ni los asientos originales. Si el período original está cerrado y existe uno posterior
abierto, el tratamiento y la fecha de la corrección deben ser autorizados según la política contable de la empresa.
Si no existe un período habilitado o la política aún no está definida, se rechaza con `period_closed` o el error
correspondiente de ACC-04. La reapertura no ocurre automáticamente. Esta es una regla operativa propuesta, sujeta
a revisión contable y tributaria.

### Costos, cantidades y redondeo

Cada corrección identifica empresa, documento y línea originales, bodega y línea del movimiento original. La
cantidad y el costo se obtienen del registro histórico, no del precio de venta ni del costo promedio actual.
Para una venta se restituye el costo de la salida original. Para una compra se revierte el costo de la entrada
original. Inventario registra un nuevo movimiento enlazado y entrega a Contabilidad su importe aplicado.

Se mantienen cantidades y costos unitarios de hasta cuatro decimales y asientos en USD con dos decimales según
ACUERDO-01 y ACUERDO-02. Para devoluciones parciales se propone repartir cada componente histórico por línea según
la cantidad acumulada devuelta, usando redondeo `AwayFromZero` a dos decimales. Primero se calcula el importe
acumulado correspondiente a la cantidad devuelta hasta ese momento. El importe de la corrección actual es ese
acumulado menos lo ya asignado en correcciones anteriores. Al completarse la devolución de la línea, el acumulado
coincide con su importe original y la suma no lo supera. La distribución usa también el descuento y los impuestos
históricos, conservando sus categorías y trazabilidad. El total de la corrección se obtiene de sus componentes
asignados y se comprueba que el asiento cuadre. El equipo debe definir la distribución conjunta de base,
descuento e impuesto para que cada corrección tenga importes coherentes y no negativos. ACUERDO-02 exige un
asiento con importe positivo, por lo que el tratamiento de importes cero se propone a continuación para revisión.

Ejemplo de reparto de costo: una línea de 3 unidades cuyo costo histórico total es USD 1,00 se devuelve de una
unidad en una unidad. El acumulado redondeado es USD 0,33, USD 0,67 y USD 1,00. Los importes individuales son
USD 0,33, USD 0,34 y USD 0,33. Para un total de USD 0,02 en 4 partes iguales, los importes son USD 0,01,
USD 0,00, USD 0,01 y USD 0,00. El acumulado no supera el importe original en ninguna corrección.

**Propuesta para revisión de una devolución con importe cero:** se conserva el registro de la corrección con
sus cantidades, documento de origen y clave de idempotencia. Si corresponde, Inventario registra el movimiento
físico con el costo histórico asignado. Si todos los componentes contables de la corrección son cero, se registra
la razón «sin asiento por importe cero» y la referencia al asiento original. No se crea un asiento de importe
cero. Si algún componente comercial, tributario o de costo es distinto de cero, se genera el asiento equilibrado
que corresponda. Los importes acumulados quedan disponibles para el reparto de devoluciones posteriores. Este
tratamiento requiere la revisión de Contabilidad e Inventario antes de implementarse.

La devolución de compra se rechaza si no hay existencias suficientes en la bodega original. El promedio móvil
puede haber cambiado después de la recepción: aplicar el costo original a una salida puede dejar una valoración
residual o negativa aunque la cantidad alcance. Por ejemplo, recibir 10 unidades a USD 3 y luego 10 a USD 5,
vender 10 al promedio USD 4 y devolver al proveedor las primeras 10 a USD 3 dejaría cantidad cero y valor USD 10.
No se debe descartar ese saldo ni registrar un ajuste automático para ocultarlo. Mendoza y Romero deben acordar
el tratamiento contable y de valoración antes de habilitar el caso. Mientras no exista una regla aprobada y
comprobable, se rechaza sin cambios y se comunica que requiere revisión. Como medida provisional, una devolución
que deje valor de inventario negativo o cantidad cero con valor residual se rechaza íntegramente. Mendoza y Romero
deben acordar y documentar el tratamiento antes de habilitar estos casos.

Los datos históricos también requieren revisión. INV-03 conserva costo aplicado por línea, pero los documentos
anteriores pueden no contener toda la relación por línea o el desglose fiscal necesario. Cuando no se pueda
reconstruir el origen y los importes de forma verificable, se rechaza la corrección automática y se presenta una
salida para revisión autorizada. No se inventan valores históricos.

### Asiento y comprobante

Para una anulación total sin correcciones previas, el servicio contable debe crear un asiento nuevo que intercambie
debe y haber de las líneas originales, conserve la referencia al asiento y documento de origen y use una clave
de idempotencia propia. `ReverseAsync` recibe el identificador del asiento, la fecha del reverso, el motivo y
la clave de idempotencia. El reverso usa las mismas cuentas históricas, intercambia debe y haber y apunta al
asiento original mediante `accounting/reversal`. Se limita a un reverso total por asiento y exige que su fecha
no sea anterior a la original y tenga un período abierto. Un reintento idéntico recupera el resultado aunque
el período se haya cerrado. El módulo llamador autoriza la corrección comercial y coordina la transacción.

Una devolución parcial con componentes contables no nulos requiere un asiento compensatorio por sus importes
históricos y costo devuelto. Para el caso en que todos los componentes sean cero se aplica la propuesta anterior.
El equipo
debe acordar su solicitud y vínculo en `Accounting.Contracts`. Se necesita una operación específica para la parte
devuelta. El asiento debe cuadrar, conservar sus cuentas y
permitir rastrear correcciones previas. Los efectos de cobros y pagos, saldos y eventuales reintegros requieren
un acuerdo con Ventas, Compras y Contabilidad para identificar y registrar los movimientos correspondientes.

SAL-03 (#37) y ACUERDO-03 delimitan este incremento a **simulación local**. Para una devolución de venta se
propone una nota de crédito simulada vinculada a la venta, por el importe corregido. En Compras se registra la
referencia a la nota de crédito del proveedor, o su representación simulada cuando el escenario lo requiera. En
ambos casos se conserva el vínculo entre documento original y corrección. Los estados simulados deben identificarse
en pantalla y no representan autorización del SRI. La emisión o anulación tributaria real requiere validación
separada con la normativa y los servicios vigentes.

### Transacción, concurrencia e idempotencia

Compras o Ventas es dueño del caso de uso. Dentro de una única conexión y transacción PostgreSQL compartida:

1. Verifica identidad, empresa activa, permiso vigente y formato suficiente para identificar la solicitud.
2. Serializa la clave idempotente por empresa y busca un resultado confirmado. Si el contenido coincide,
   devuelve el resultado guardado. Si la clave ya existe con otro contenido, responde con conflicto.
3. Para una corrección nueva valida estado, motivo, período, cantidades e importes pendientes. Bloquea el
   documento original y los saldos necesarios en un orden estable.
4. Registra la corrección comercial y solicita el movimiento inverso a Inventario, cuando corresponda.
5. Solicita el asiento a Contabilidad cuando corresponda y registra el comprobante simulado aplicable. Si todos
   los componentes contables son cero, registra la razón y referencia descritas arriba.
6. Confirma todo junto. Si cualquiera de los pasos falla, revierte documento, stock, asiento y estado simulado.

La operación tiene un identificador y una clave de idempotencia estables y propios por empresa y corrección.
Un reintento con el mismo contenido devuelve los identificadores y valores confirmados. La misma clave con
contenido distinto produce conflicto. La consulta de un resultado confirmado precede la comprobación del período
para operaciones nuevas. Así, un reintento idéntico devuelve el mismo resultado si el período se cerró después
de la confirmación. Se siguen exigiendo autenticación, membresía y permisos vigentes. Una nueva corrección con
fecha en período cerrado se rechaza. Dos correcciones distintas de la misma línea deben serializar la lectura
y actualización de lo pendiente dentro de la transacción. Una consulta previa sin bloqueo no evita sobrepasar
el original. El acceso a otra empresa o la falta de permiso debe rechazarse sin exponer datos de terceros.

### Casos que deben probarse antes de cerrar la implementación

- Compra de 10 unidades a USD 3 y venta de 4. Devolver 2 de la venta deja 8 unidades y repone USD 6 de costo.
  Los movimientos y asientos de corrección apuntan a sus originales.
- Anular la venta completa sin devoluciones previas devuelve las 4 unidades y revierte su asiento una sola vez.
  Si ya se devolvieron 2, solo quedan 2 por corregir.
- Dos devoluciones parciales concurrentes no pueden superar juntas la cantidad vendida o recibida.
- Un reintento idéntico devuelve el mismo resultado. La misma clave con otro contenido produce conflicto.
- Tras confirmar una corrección y cerrar su período, un reintento idéntico autorizado devuelve los mismos
  identificadores e importes. Una corrección nueva en ese período se rechaza. Una clave existente con contenido
  distinto produce conflicto, y sin autorización vigente se rechaza el acceso al resultado.
- Una devolución de compra sin existencias suficientes, o con valoración pendiente de resolución, no modifica datos.
- Una devolución que dejaría valor negativo o cantidad cero con valor residual se rechaza sin modificar datos
  hasta que exista un tratamiento contable aprobado.
- Un servicio se corrige sin movimiento de inventario. Una venta mixta corrige solo el stock aplicable.
- Una corrección nueva en período cerrado, la falta de permiso, una empresa ajena o datos históricos insuficientes
  rechazan la operación sin cambios.
- Una falla en Inventario, Contabilidad o el comprobante simulado revierte todo el caso de uso.
- La suma de devoluciones parciales, incluidos descuentos, impuestos y centavos, no supera los importes originales.
- Al devolver en cuatro partes una línea con costo total USD 0,02, las asignaciones acumuladas nunca exceden USD 0,02
  y la suma final coincide con el original. Se prueba también el cuadre de los componentes comerciales e impuestos.
- Una devolución con todos sus componentes contables en cero conserva su vínculo al origen y el movimiento físico
  aplicable, con la razón «sin asiento por importe cero». Si algún componente tiene importe, se contabiliza.
- Una línea con descuento se procesa según la regla aprobada, sin producir importes negativos, asientos
  descuadrados ni pérdidas de trazabilidad.

### Revisión pendiente

Mendoza revisa costos y kardex. Casas revisa ventas y comprobantes simulados. Torres revisa compras y devoluciones
al proveedor. Romero revisa períodos, asientos, redondeo y valoración residual. Cada responsable debe confirmar
los casos que afecten a su módulo. El acuerdo se considera aceptado cuando el equipo documente esas revisiones y
resuelva las decisiones pendientes. INV-04 y los módulos consumidores podrán entonces implementar lo acordado.

## Centros de costos y presupuesto (PRES-01, #66)

`PostingLine` añade `Guid? CostCenterId = null` al final del contrato. Los consumidores existentes
pueden seguir sin enviar centro. Solo se admite en cuentas `Income`/`Expense` de la empresa activa,
con centro activo; no se admite en bancos, IVA, inventario ni orígenes de inventario. El centro forma
parte de la idempotencia, y las correcciones copian el centro histórico sin exigir que siga activo.
No hay edición posterior de líneas contabilizadas. Las líneas antiguas permanecen «sin centro».

`IBudgetExecutionService.GetAsync(BudgetExecutionQuery)` permite a Reportes consultar presupuesto,
ejecución y variación por año, mes, cuenta y centro (incluido «sin centro»), sin acceder a tablas
de Accounting. Los importes son finales: ingresos = haber - debe; costos/gastos = debe - haber;
variación = real - presupuesto. Se conservan signos de cuentas correctoras y se publican ingresos,
gastos y resultado separados, con resumen mensual y conciliación global asignado + sin centro.

El presupuesto se guarda por empresa/año/mes/cuenta/centro. La regla conservadora confirmada por
Joel bloquea altas y modificaciones en meses cerrados o con cualquier ejecución contabilizada.
Los bloqueos mensuales compartidos de contabilización y exclusivos de presupuesto evitan carreras;
la escritura de presupuesto requiere READ COMMITTED para leer los commits posteriores a la espera.
Permisos propios: `accounting.cost-centers.read/.write` y `accounting.budgets.read/.write`.
Ver [reglas, API y migración](modulos/pres01-centros-presupuesto.md).

## Producción (PROD-01, #71)

La API `/api/v1/production` publica recetas versionadas, órdenes con disponibilidad/faltantes,
cierre único con consumos e indirectos reales y anulación enlazada. Andy consume estos contratos en #75;
permisos `inventory.production.read`, `.write`, `.complete` y `.cancel` del módulo Inventory.
Los cuerpos y respuestas están en `ERP.Modules.Inventory/Dtos/ProductionDtos.cs`; ejemplos y reglas en
[prod01-produccion.md](modulos/prod01-produccion.md).

`IProductionAccountingService` (Accounting.Contracts) valida cuentas explícitas por versión de receta y
capitaliza el costo real. No cambia las funciones cerradas de `IPostingAccountMap`. La cuenta de indirectos
es un gasto ya devengado; la capitalización no genera pagos ni obligaciones nuevos.
El cierre comparte una sola transacción de Inventory con Accounting mediante #35 y comprueba el período
antes de mover stock. Las entradas/salidas privadas de Producción reutilizan costo promedio, bloqueos e
idempotencia de Inventory; el contrato público de Compras/Ventas conserva sus orígenes anteriores.

Orígenes: `production / consumption` y `production / finished`, documento `order.id`; asiento
`production / order`. Las anulaciones enlazan ambos movimientos originales y usan `ReverseAsync`.
Las versiones y órdenes no se borran. Los reintentos preservan `id`/`operationId` y el contenido original,
y se resuelven antes de validar nuevamente período, cuentas o receta activa. Cambiar contenido devuelve 409.


## Retenciones recibidas de clientes

`GET` y `POST /api/v1/sales/{id}/received-withholdings` consultan y registran comprobantes de retención vinculados a una venta. El registro requiere fecha, autorización e importes de renta e IVA. Repetir una autorización con los mismos datos devuelve el registro existente. Si cambian los datos para esa misma venta y autorización, la API responde con 409.

`GET /api/v1/reporting/ats/preview` incluye estas retenciones en el mes de su fecha, con `kind = saleWithholding` y `originDocumentId` igual al identificador de la venta. El registro tiene alcance tributario para el ATS.

## Nómina (PAY-01, #70)

Platform expone `/api/v1/payroll` para empleados, conceptos, parámetros versionados, novedades, roles y obligaciones. El tenant siempre procede de `ITenantContext`; los identificadores personales y valores salariales requieren permisos específicos `payroll.*`. Las entidades tenant-scoped tienen `tenant_id`, claves compuestas y RLS.

Los conceptos y cuentas son configuración de cada empresa; deben coincidir con el plan de cuentas que valida Contabilidad. No se precargan tasas laborales. Cada versión de parámetro requiere modo, valor, vigencia, fuente y fecha de la fuente. El primer alcance no presenta planillas al IESS ni calcula impuesto a la renta. Para evitar asumir una norma no acordada, los empleados con ingreso o salida parcial del mes bloquean la generación hasta acordar una regla de prorrateo.

Ejemplo de flujo: registrar un empleado (`POST /employees`), crear el concepto `BASE_SALARY` con sus códigos de cuenta (`POST /concepts`), registrar novedades soportadas (`POST /novelties`) y generar el borrador (`POST /runs/generate`). Consultar el desglose en la respuesta o `GET /runs/{id}`. El cálculo no crea asientos. Solo tras revisión explícita, llamar `POST /runs/{id}/post`; el caso de uso inicia una transacción compartida Platform/Accounting y delega el asiento a `IAccountingPostingService`. Las claves de idempotencia son estables por rol. Si hay que rectificar un asiento ya publicado, crear una revisión enlazada con `POST /runs/{id}/corrections` indicando la nueva fecha contable y los importes corregidos por línea, revisar el nuevo borrador y contabilizarlo; el asiento original se revierte con `ReverseAsync` en la misma transacción. Un período cerrado o cuentas inválidas impiden el commit y no dejan cambios parciales.

`GET /obligations` presenta importes contabilizados pendientes de pago por empleado y período; Tesorería no forma parte de este alcance ni se registra aquí la liquidación bancaria.

## Trazabilidad de lotes y series (INV-06, #68)

El catálogo expone `TrackingMode` con los valores `None`, `Lot` y `Serial`. Las migraciones asignan
`None` a los artículos existentes. Se puede configurar el modo de un artículo con control de inventario
antes de registrar su primer movimiento. Compras puede enviar la bodega de recepción y, por línea,
lotes con cantidad y vencimiento o un número de serie por unidad. La serie es única por empresa y artículo.

En ventas, si se omiten los lotes, Inventario confirma en orden de vencimiento y luego por código de
lote. El vencimiento se compara con la fecha del movimiento. Si Ventas envía lotes explícitos, Inventario
verifica vigencia y saldo de cada lote en la bodega. Los artículos serializados requieren series explícitas
en el despacho. Las devoluciones referencian la línea comercial y conservan la asignación del movimiento
original. Las anulaciones revierten la asignación completa si sigue disponible.

INV-03 sigue siendo la base de valoración contable por artículo y bodega. El costo de recepción de una
serie y el costo medio de recepción de un lote son datos de trazabilidad. El reporte de lotes valoriza
las existencias con el promedio vigente del artículo en la bodega. El kardex conserva el costo aplicado
y el detalle trazable de cada movimiento. Las devoluciones usan el costo histórico del movimiento, con
el redondeo acumulado de ACUERDO-04.

Consultas bajo `/api/v1/products/{productId}`: `lots`, `serials` y `fefo`. La propuesta FEFO puede
cambiar hasta que se confirma la operación y se bloquean sus saldos.

## Kits, variantes y listas de precios (INV-07, #74)

- Cuando una venta comparte un componente por lote entre varias líneas, Inventario confirma un único despacho FEFO por artículo. Ventas reparte esa asignación en el orden de las líneas y la guarda en cada una. Las devoluciones consumen el saldo de esa asignación histórica y registran qué lotes se devolvieron por línea, incluso cuando el movimiento de Inventario vuelve a agruparlos por artículo.
- `ProductSummary` (`ERP.Modules.Inventory.Contracts`) agrega al final `IsKit = false` y `KitComponents = null` (`KitComponentSummary`), manteniendo compatibilidad posicional con consumidores previos. Cuando `IsKit = true`, `TracksInventory = false` en la ficha comercial del kit y Ventas expande sus componentes hacia `IInventoryMovementService.RegisterAsync` y conserva el snapshot en `sales.sale_line_components` para devoluciones parciales (`IInventoryReturnService.RegisterReturnAsync`) y anulaciones.
- `IPriceListCatalog` (`ERP.Modules.Inventory.Contracts`) publica `GetByIdAsync`, `GetByIdsAsync`, `ResolveSuggestedPriceAsync` y `ResolveSuggestedPricesAsync` alistándose en la transacción compartida cuando existe. Ventas valida la pertenencia y estado de `PriceListId` al guardar clientes (`customer_price_list_not_available`, `customer_price_list_inactive`) y resuelve el precio sugerido en `GET /api/v1/sales/suggested-price` y `POST /api/v1/sales/confirm`.
- Permisos nuevos: `inventory.pricelists.read` (incluido también en el rol de sistema `Consulta`), `inventory.pricelists.write` y `sales.prices.override`. Si una solicitud de venta envía `unitPrice` distinto del precio sugerido sin contar con `sales.prices.override`, la API rechaza la operación con `403 sale_price_override_forbidden` antes de mover inventario o contabilizar. No se implementan promociones automáticas ni reglas combinables de descuentos.
