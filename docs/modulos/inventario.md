# Módulo Inventario

Responsable: **Mendoza** · Esquema PostgreSQL: `inventory`

## Ficha avanzada y toma física (INV-05)

- **Búsqueda y valorización por producto y bodega.** `GET /api/v1/stock` y `GET /api/v1/products` permiten buscar por SKU, nombre y código de barras (`barcode`), exponiendo en existencias el código de barras, cantidad disponible, costo promedio móvil y valor total en USD por artículo y por bodega.
- **Registro de conteos físicos.** `POST /api/v1/stock/physical-counts` (`inventory.movements.register`) captura para una bodega activa y un artículo activo con control de inventario la cantidad registrada (`recorded`), la cantidad contada (`counted`), la diferencia (`counted - recorded`), el costo unitario promedio vigente y la secuencia del saldo (`balanceSequence`), con clave de idempotencia `countId` por empresa.
- **Consulta y revisión previa.** `GET /api/v1/stock/physical-counts?warehouseId=&productId=&pending=&page=&pageSize=` y `GET /api/v1/stock/physical-counts/{id}` (`inventory.kardex.read`) permiten consultar los conteos de una bodega o de un artículo específico y revisar las diferencias antes de confirmarlas.
- **Aplicación y vínculo con ajuste, kardex y asiento.** `POST /api/v1/stock/physical-counts/{id}/apply` (`inventory.movements.register`) bloquea el saldo con `FOR UPDATE` y verifica que `last_sequence` coincida con `balance_sequence` (si hubo movimientos intermedios devuelve `409 physical_count_stale`).
  - Cuando existe diferencia positiva (`counted > recorded`), registra un ajuste de entrada con el costo unitario indicado (o el promedio capturado) y recalcula el costo promedio móvil.
  - Cuando existe diferencia negativa (`counted < recorded`), registra un ajuste de salida valorado estrictamente al costo promedio vigente (rechaza costos manuales con `422 inventory_unit_cost_not_allowed`).
  - Cuando la diferencia es cero (`counted == recorded`), cierra el conteo como confirmado sin generar ajuste ni asiento.
  - Reutiliza `StockAdjustmentService` dentro de `InSharedTenantTransactionAsync`, conservando en `inventory.physical_counts` los identificadores `adjustment_id`, `movement_id` y `journal_entry_id` junto con `adjustment_cost`. La tabla aplica RLS por empresa, claves foráneas compuestas, restricciones `CHECK` de integridad y revocación de `DELETE` al rol de ejecución.
- **Escritorio (Avalonia).** En **Existencias y toma física** (`StockView`), cada fila incluye la acción **Conteo**, que abre el panel de toma física con el saldo y valorización actuales, formulario de conteo, historial paginado, revisión previa de diferencias (fecha contable, cuenta de contrapartida y costo en sobrantes) y acceso a la página del kardex que contiene el movimiento vinculado. El conteo conserva el costo promedio registrado y el costo unitario aplicado.

## Ajuste con asiento (INV-04)

`POST /api/v1/stock/adjustments` registra una entrada o salida de un artículo en la bodega indicada.
Requiere el permiso `inventory.movements.register`, un UUID de ajuste estable para reintentos,
fecha en un período abierto, motivo y código de la cuenta de contrapartida. La cuenta de inventario
se obtiene de Cuentas por operación. En una entrada se indica el costo unitario. En una salida se usa
el promedio vigente. Si la valorización no permite un asiento de importe positivo, se rechaza el ajuste.
La respuesta contiene los identificadores del movimiento y del asiento. Ambos se confirman juntos y
se pueden rastrear por el identificador de ajuste. El motivo se conserva en el asiento.

## Devoluciones de stock (INV-04)

`IInventoryReturnService` registra el movimiento inverso dentro de la transacción compartida del módulo
origen. La solicitud identifica la corrección, el movimiento original y la cantidad por artículo.
El kardex guarda el identificador del movimiento original como referencia de `stock-return`.
La clave de la corrección permite recuperar el resultado sin mover stock otra vez.

El costo de cada devolución se obtiene repartiendo el importe histórico por cantidad acumulada,
con redondeo a dos decimales. El saldo se recalcula a partir del valor en centavos y el promedio
se conserva a cuatro decimales. Si una devolución de compra dejaría valor negativo o valor residual
con cantidad cero, se rechaza. El módulo origen todavía debe coordinar la corrección comercial,
la validación del período, el asiento correspondiente y el comprobante aplicable.

Compras conecta este contrato a `POST /api/v1/purchases/{id}/cancel` para anular en su totalidad una compra
al contado confirmada. La solicitud requiere el identificador de corrección, motivo, referencia de la nota de
crédito del proveedor y confirmación de que el reintegro ya ocurrió. La fecha se limita al período mensual
original y el período debe estar abierto para confirmar una corrección nueva. La referencia de la nota queda
en el asiento de reverso. La respuesta enlaza el movimiento inverso y el reverso al documento de compra.

`POST /api/v1/purchases/{id}/returns` admite devoluciones parciales al contado. La solicitud agrega la lista
de líneas originales de compra y sus cantidades. El asiento compensatorio usa las cuentas históricas de
la recepción y el costo aplicado por Inventario. Los acumulados de cantidad e importe se limitan al original.
Las devoluciones cuyo costo redondea a cero requieren un flujo de auditoría separado y todavía se rechazan.

Ventas conecta `POST /api/v1/sales/{id}/cancel` para anular una venta al contado confirmada sin emisión
electrónica solicitada. Requiere motivo, reintegro confirmado y fecha en el mismo período mensual abierto.
Revierte el movimiento original completo cuando existe. Los servicios se incluyen en el reverso contable.
La respuesta contiene una nota de crédito simulada con los importes de la venta. Su referencia se conserva
en el asiento de reverso y se recupera al repetir la solicitud.

Para la devolución parcial de Ventas, `SaleReturnAllocation` distribuye por cantidad acumulada la base neta,
el IVA y el descuento de cada línea confirmada. Calcula el bruto como base neta más descuento y conserva los
centavos de la operación original al devolver el saldo. El prorrateo también admite líneas de servicio.

La migración `SaleReturns` prepara el almacenamiento de correcciones con clave por empresa, motivo, fecha y
resultado. Cada línea se vincula a la venta original y guarda su cantidad e importes. La migración aplica
aislamiento por empresa y restringe cambios a los registros confirmados.

`POST /api/v1/sales/{id}/returns` registra la devolución por línea, valida el saldo bajo un bloqueo por
venta y coordina la nota simulada, el movimiento histórico y el asiento compensatorio en una transacción.
Si base, IVA y costo son cero se conserva la devolución y se omite el asiento. Un reintento devuelve el
resultado registrado aun después del cierre del período.

En el escritorio, el botón **Corregir** del historial de Compras o Ventas abre el formulario del documento.
Para devolver solo una parte, se ingresan las cantidades por línea. Para una anulación se marca la opción
de documento completo. Compras pide la referencia de la nota del proveedor. Ventas muestra la referencia
de la nota simulada y el importe en la confirmación. Si la respuesta es incierta, el formulario conserva
la solicitud enviada para volver a intentarla con la misma clave.

## Alcance de esta entrega

| Incluye | NO incluye todavía |
|---|---|
| Unidades de medida (CRUD + baja lógica) | Existencias / stock |
| Productos y servicios (CRUD + baja lógica) | Kardex, entradas y salidas |
| Búsqueda, filtro por tipo, paginación | Bodegas, reservas, costeo |
| Contrato `IProductCatalog` para Ventas | Impuestos, precios históricos |

> **El catálogo no calcula existencias.** No hay un campo "stock" editable a propósito: el stock es el
> resultado de los movimientos de inventario (INV-03), nunca un número digitado.

## Bodegas, existencias y kardex (INV-03)

Reglas completas en ACUERDO-01 ([contratos-modulos.md](../contratos-modulos.md)). Resumen:

- **Bodegas.** Cada empresa tiene una bodega principal (`PRINCIPAL`), que se crea sola la primera vez y no se desactiva.
  Se pueden crear más con código único por empresa.
- **Movimientos.** Solo Compras (entrada) y Ventas (salida) los registran, con `IInventoryMovementService`. No hay endpoint
  para digitarlos. No se editan ni se borran.
- **Costo promedio ponderado móvil** por artículo y bodega, con 4 decimales. El costo de una salida (`TotalCost`) va con 2.
- **Sin stock negativo**, también en la base (CHECK). Dos ventas simultáneas esperan una a la otra (bloqueo de la fila del saldo).

| Endpoint | Permiso |
|---|---|
| `GET /api/v1/warehouses` | `inventory.kardex.read` |
| `POST /api/v1/warehouses` · `PUT /{id}` · `PATCH /{id}/status` | `inventory.warehouses.manage` |
| `GET /api/v1/stock?warehouseId=&search=&isActive=` | `inventory.kardex.read` |
| `GET /api/v1/products/{id}/kardex?warehouseId=&from=&to=` | `inventory.kardex.read` |

Sin `warehouseId` se usa la bodega principal. Las existencias incluyen los artículos sin movimientos (con 0).
Un artículo está **bajo el mínimo** cuando su existencia es menor que `minStock`.

## Reglas

| Regla | Detalle |
|---|---|
| Código de unidad | Texto de 1 a 10 caracteres (`A-Z 0-9 . _ -`). Se recortan espacios y se guarda en MAYÚSCULAS. Único por empresa |
| SKU | Texto de 1 a 40 caracteres, mismas reglas de normalización. Único por empresa. El mismo SKU puede existir en otra empresa |
| Tipo | `Product` (producto/mercadería) o `Service` (servicio) |
| Unidad | Obligatoria **también para servicios** (p. ej. `HORA`, `SERV`): política uniforme |
| Precio | Precio de venta en USD, `decimal` / `numeric(18,4)`, máximo 4 decimales, no negativo. **No se redondea en silencio**: más decimales → error 400 |
| Unidad de otra empresa | Se rechaza (422 `unit_not_available`) aunque su ID exista. Además, una FK compuesta `(tenant_id, unit_id)` lo impide en la base |
| Unidad inactiva | No se asigna a artículos nuevos (422 `unit_inactive`). Un artículo existente puede conservarla |
| Desactivar una unidad | Prohibido si la usan artículos **activos** (409 `unit_in_use`): primero se desactivan o cambian esos artículos |
| Reactivar un artículo | Exige que su unidad esté activa |
| Borrado | No existe. Solo baja lógica (`isActive`) para conservar el historial |
| Auditoría | `created_at_utc`, `created_by`, `updated_at_utc`, `updated_by` en cada fila |

## API (v1)

Encabezado `X-Tenant-Id` obligatorio. `TenantId` nunca viaja en el cuerpo: lo fija el servidor.

| Método | Ruta | Permiso |
|---|---|---|
| GET | `/api/v1/units?page&pageSize&search&isActive` | `inventory.units.read` |
| GET | `/api/v1/units/{id}` | `inventory.units.read` |
| POST | `/api/v1/units` `{ code, name }` | `inventory.units.write` |
| PUT | `/api/v1/units/{id}` `{ code, name }` | `inventory.units.write` |
| PATCH | `/api/v1/units/{id}/status` `{ isActive }` | `inventory.units.write` |
| GET | `/api/v1/products?page&pageSize&search&kind&isActive` | `inventory.products.read` |
| GET | `/api/v1/products/{id}` | `inventory.products.read` |
| POST | `/api/v1/products` `{ sku, name, kind, unitId, price }` | `inventory.products.write` |
| PUT | `/api/v1/products/{id}` `{ sku, name, kind, unitId, price }` | `inventory.products.write` |
| PATCH | `/api/v1/products/{id}/status` `{ isActive }` | `inventory.products.write` |

Ejemplo de respuesta de listado:

```json
{
  "items": [
    { "id": "…", "sku": "CUAD-001", "name": "Cuaderno universitario 100 hojas", "kind": "Product",
      "unitId": "…", "unitCode": "UND", "unitName": "Unidad", "price": 5.0000, "isActive": true }
  ],
  "totalCount": 1, "page": 1, "pageSize": 20
}
```

Errores: 400 validación (con `errors` por campo) · 401 sin sesión · 403 sin permiso o empresa ajena ·
404 no existe en la empresa activa · 409 duplicado o unidad en uso · 422 regla de negocio (unidad inactiva/ajena).

## Para Ventas (Casas): contrato `IProductCatalog`

```csharp
// ERP.Modules.Inventory.Contracts
Task<IReadOnlyList<ProductSummary>> GetByIdsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct);
// ProductSummary(ProductId, Code = SKU, Name, IsService, UnitCode, IsActive)
```

Devuelve solo artículos de la empresa activa; IDs ajenos o inexistentes no aparecen. Ventas debe tomar
el precio de la venta desde su propio documento (el precio del catálogo es una sugerencia) y rechazar
artículos inactivos. Un servicio (`IsService = true`) no generará salida de stock.

## Pantallas (Avalonia)

- **Productos y servicios**: búsqueda, filtro por tipo, incluir inactivos, paginación, formulario con
  selector de unidades activas, precio con coma o punto, errores junto al campo y confirmación antes de
  activar/desactivar.
- **Unidades**: mismo patrón.
- Aparecen en el menú si la empresa tiene el módulo `inventory` habilitado y el usuario tiene permiso de lectura;
  los botones de escritura se ocultan sin permiso (solo UX: la API valida igual).

## Pruebas

- `tests/ERP.IntegrationTests/Api/InventoryApiTests.cs`: duplicados, mismo SKU en otra empresa, precio
  negativo o con más de 4 decimales, tipo inválido, unidad ajena o inactiva, unidad en uso, baja lógica,
  filtro por tipo, aislamiento por ID (GET/PUT/PATCH), rol de consulta, 401/400, paginación y búsqueda con comodines.
- `tests/ERP.IntegrationTests/Security/RowLevelSecurityTests.cs`: RLS con el rol real en `inventory.*` y FK cruzada.
- `tests/ERP.UnitTests/Inventory/InventoryModelTests.cs` y `tests/ERP.UnitTests/Frontend/InventoryFrontendTests.cs`.

## Datos de demostración

`seed-dev` crea en **Comercial Andina Demo**: unidades `UND` y `HORA`; artículos `CUAD-001` (producto, USD 5)
y `SRV-INST` (servicio, USD 25). En bases ya sembradas, `seed-dev` también agrega los permisos nuevos a los roles
del sistema (Administrador y Consulta).

## Siguiente entrega (propuesta)

Entradas, salidas y existencias con trazabilidad al documento (INV-02/03); valoración por promedio móvil a
acordar con Romero; coordinación con Torres (recepción) y Casas (venta). Verificación del ejemplo:
entrada 10, salida 4, saldo 6 y costo de salida 12.

## Ficha del artículo (paquete 1)

| Campo | Regla |
|---|---|
| IVA (`vatTreatment`) | **Obligatorio**: `Standard` (gravado, tarifa general), `ZeroRated` (0 %), `Exempt` (exento), `NotSubject` (no objeto). No se guarda ningún porcentaje: Ventas resuelve código SRI y porcentaje vigente a la fecha de la factura con `TaxRateCatalog` |
| Categoría (`categoryId`) | Opcional. Debe ser de la misma empresa (422 `category_not_available`) y estar activa (422 `category_inactive`). FK compuesta `(tenant_id, category_id)` |
| Código de barras (`barcode`) | Opcional, máx. 25 (igual que el código auxiliar del SRI), MAYÚSCULAS, único por empresa (409 `product_barcode_duplicated`). La búsqueda también lo usa |
| Descripción | Opcional, máx. 300 (igual que la descripción del detalle de la factura) |
| Costo (`cost`) | Opcional, USD, ≥ 0, máx. 4 decimales. Solo referencial (margen); el costo real vendrá del kardex |
| Controla inventario (`tracksInventory`) | Por defecto: producto sí, servicio no. Un servicio **nunca** controla inventario |
| Stock mínimo (`minStock`) | Opcional, ≥ 0, solo si controla inventario |

Categorías: `GET/POST/PUT/PATCH /api/v1/categories` (`inventory.categories.read` / `.write`). Nombre único por empresa sin
distinguir mayúsculas (409 `category_name_duplicated`); no se desactiva si la usan artículos activos (409 `category_in_use`).
La base repite las reglas con CHECK (`ck_products_*`), RLS en `inventory.categories` e índice único `upper(name)`.
Migración: `InventoryProductSheet` (las filas existentes quedan con IVA `Standard` solo como dato de demostración).

## Producción (PROD-01, #71)

Recetas versionadas y órdenes con disponibilidad, cierre único con consumos reales, promedio móvil e
indirectos explícitos. El cierre y la anulación comparten transacción con Accounting y conservan kardex,
asiento, costos y auditoría; no se reescriben movimientos. Las cantidades usan la unidad propia de cada SKU.
La API `/api/v1/production` y sus permisos `inventory.production.*` están documentados con ejemplos para
las pantallas de Andy (#75) en [prod01-produccion.md](prod01-produccion.md).

## Kits, variantes y listas de precios (INV-07, #74)

- **Kits comerciales (`kind = "Kit"`).** Se componen exclusivamente de productos normales existentes con control de stock (no admiten servicios, kits anidados ni referencias cíclicas). No tienen saldo propio: `GET /api/v1/products/{id}/kit-availability?warehouseId=&asOf=` (`inventory.products.read`) calcula la cantidad máxima armable a partir de las existencias vigentes de sus componentes y el costo unitario estimado al promedio móvil. Al confirmar una venta, Ventas descuenta cada componente, calcula el costo de ventas con el promedio móvil vigente y guarda los componentes enlazados en `sales.sale_line_components` para que las devoluciones parciales y anulaciones reviertan exactamente las cantidades históricas consumidas.
- **Variantes de producto.** `POST /api/v1/products/variants/generate` (`inventory.products.write`) genera el producto cartesiano de los atributos seleccionados (p. ej. `Talla`, `Color`) creando artículos independientes en `inventory.products` agrupados por `variantGroupId` con sus pares en `inventory.product_variant_attributes`. Cada variante exige SKU único por empresa, admite datos comerciales propios (precio, costo, código de barras) y mantiene su propio saldo, kardex y trazabilidad por lote o serie.
- **Listas de precios y asignación a clientes.** `GET/POST/PUT/PATCH /api/v1/price-lists` (`inventory.pricelists.read` / `.write`) administra listas con vigencia opcional (`validFrom`, `validTo`) y escalas de precio por artículo y cantidad mínima (`minQuantity`). Los clientes guardan su `priceListId` opcional en `sales.customers`. `GET /api/v1/price-lists/suggested-price` y `GET /api/v1/sales/suggested-price` resuelven la escala aplicable más alta dentro de la vigencia o caen al precio base de la ficha. En `POST /api/v1/sales/confirm`, modificar el precio sugerido exige el permiso `sales.prices.override` (de lo contrario responde `403 sale_price_override_forbidden`) y la línea congela `priceListId`, `priceListCode`, `suggestedUnitPrice`, `unitPrice` y `priceOverridden`.
