# PROD-01 (#71): recetas, órdenes y costeo de producción

Responsable: Joel (`joel1251`). Rama: `feature/production-costing`.
La API y persistencia están en Inventario; Contabilidad publica el contrato de capitalización.
Andy conecta las pantallas de la #75 a estos endpoints. No se modifica su navegación ni se utilizan datos simulados en la API.

## Flujo y estados

1. Configurar productos con control de inventario, una bodega activa y las cuentas contables.
2. Crear una receta activa con producto terminado, rendimiento base, componentes, merma e indirectos.
3. Crear una orden `Draft` que fija la versión de receta, cantidad prevista, bodega y fecha.
4. Consultar disponibilidad y faltantes; son informativos, no constituyen reservas de stock.
5. Revisar cantidades terminadas, consumos e indirectos reales y confirmar una sola operación de cierre.
6. Una orden `Completed` conserva consumos, entrada, costos, asiento y auditoría. Su anulación pasa a `Cancelled`
   mediante movimientos inversos y asiento de reverso; no se borran ni reescriben originales.

No hay cierres parciales, recetas anidadas ni conversión automática de unidades en este incremento.
Cada componente utiliza la unidad de su propio producto. La cantidad terminada real puede diferir de la prevista;
la orden se da por terminada una sola vez y expone esa diferencia.

## Recetas versionadas

Un código normalizado identifica una familia de recetas por empresa. `id` identifica una versión concreta;
`familyId`, `previousVersionId` y `version` permiten reconstruir su historia. Solo una versión de cada código
puede estar activa. Crear una versión desactiva la anterior dentro de la misma transacción.

La definición no se edita: desde la última versión se crea otra con un `id` nuevo. Se puede desactivar
sin perder recetas ni órdenes históricas. Desactivar impide crear órdenes nuevas con esa versión, pero una
orden ya creada conserva su receta y puede terminarse si productos, bodega, cuentas y período siguen disponibles.
Activar una versión exige que no haya otra activa del mismo código.

La receta admite hasta 100 componentes distintos, sin incluir al propio producto terminado. Todos deben ser
productos activos que controlan inventario en la empresa de la sesión, incluidos el terminado y sus componentes.
Las cuentas guardadas en la versión son códigos del plan de esa empresa, no nombres libres ni cuentas creadas automáticamente.

## Cantidades, merma y costos

El componente de una receta indica la cantidad **neta** necesaria para el rendimiento base. Para la orden:

```text
consumo previsto = componente neto × (cantidad prevista / rendimiento) / (1 − merma % / 100)
indirectos previstos = indirectos por rendimiento base × (cantidad prevista / rendimiento)
```

La merma prevista es global para la receta y está entre 0 y menos de 100 %. Cantidades y porcentajes admiten
hasta cuatro decimales; el consumo previsto se redondea a cuatro con `AwayFromZero`. Se rechazan escalas que
produzcan cantidades cero o fuera del rango de Inventario. Los importes admiten dos decimales, sin aceptar negativos.

La orden fija un presupuesto preliminar al crearse: cantidades previstas, promedio entonces disponible y costo
previsto por componente, más indirectos previstos. Si faltaba saldo, el costo estimado del componente es cero
y se muestra el faltante; no se presenta esa estimación como costo definitivo.

Al cerrar, Inventario calcula cada consumo real al promedio móvil vigente bajo bloqueo. El cliente no envía
precios de materiales ni un costo unitario definitivo. Debe enviar todos los componentes de la orden (cero si no
utilizó uno), sin sustituciones ni agregados; al menos uno debe tener consumo positivo.

```text
costo total real = suma de costos reales de salida de materiales + indirectos reales
costo unitario terminado = costo total real / cantidad terminada real
variación de costo = costo total real − costo total previsto al crear la orden
variación de cantidad = cantidad terminada real − cantidad prevista
variación de consumo por componente = consumo real − consumo previsto
merma real por componente = máximo(0, consumo real − necesidad neta para la cantidad terminada real)
```

Los costos de salida usan el redondeo de Inventario a dos decimales. La entrada del terminado conserva el
**valor total exacto** capitalizado; el costo unitario visible y el promedio se expresan con cuatro decimales.
Si las cantidades/costos no permiten conservar ese valor con la precisión del promedio existente, se rechaza
el cierre con `production_valuation_precision` y se revierte todo. No se pierde valor ni se crea una cuenta
de redondeo implícita. El costo total de una producción debe ser positivo.

## Cuentas y asiento

`ProductionAccounts` configura por versión de receta:

| Campo | Tipo de cuenta | Uso |
| --- | --- | --- |
| `materials` | Asset activa, de movimiento | Haber: consumo de materias primas |
| `finishedGoods` | Asset activa, de movimiento | Debe: costo total terminado |
| `overhead` | Expense activa, de movimiento | Haber: indirectos previamente devengados que se capitalizan |

Los indirectos reales son un importe revisado por el usuario, no un porcentaje tributario ni un pago nuevo.
La contrapartida supone **gastos ya devengados**; no registra nómina, facturas ni obligaciones adicionales.
Noe debe revisar la selección de estas cuentas antes de usar la operación con datos reales.
`overhead` puede omitirse si no hay indirectos previstos ni reales. Si el cierre incluye indirectos y falta
su cuenta, se rechaza antes de mover stock. Las dos cuentas de inventario pueden ser la misma si el plan
utiliza una sola cuenta de existencias; el kardex conserva los productos y los movimientos diferenciados.

`IProductionAccountingService` valida y contabiliza sin exponer tablas de Accounting a Inventario. No amplía
el enum cerrado `PostingAccountFunction` ni cambia las ocho funciones que utilizan Ventas y Compras.
La contabilización utiliza `IAccountingPostingService`; origen `production / order`, documento `order.id`.
No se asignan centros a líneas de inventario y no se genera comprobante tributario por esta transformación interna.

## Transacción, reintentos y anulación

El cierre abre la transacción compartida de la #35 en `InventoryDbContext`, exige período abierto para la fecha
contable y valida cuentas antes de registrar movimientos. Bloquea orden y saldos de todos los componentes y
del terminado en un orden común, y conserva los bloqueos hasta el commit raíz. Registra:

- Salida `production / consumption`, con `sourceDocumentId = order.id`.
- Entrada `production / finished`, con el mismo documento.
- Asiento de capitalización y cambio de estado de la orden.

El movimiento público de Compras/Ventas sigue aceptando solo sus orígenes anteriores. El camino interno de
Producción exige transacción compartida; no puede confirmar stock por separado.
Un fallo de stock, valoración, período o Contabilidad revierte los dos movimientos, los saldos, el asiento y
la terminación. Las pruebas incluyen un fallo contable provocado **después** de registrar ambas partes del stock.

El cliente conserva `id` al crear receta/orden y `operationId` al cerrar/anular. Un reintento idéntico devuelve
los identificadores originales y `alreadyProcessed: true`, incluso si después se cerró el período o se desactivó
la receta. Cambiar el contenido con la misma identidad devuelve 409. Decimales equivalentes y distinto orden
de componentes no alteran la identidad de un cierre. Una orden ya terminada no vuelve a producir con otro ID.

Anular exige fecha no anterior al cierre y período abierto. Se comprueba que exista suficiente terminado para
retirar su cantidad original. Se retira al valor histórico de su entrada, se restituyen materiales a sus costos
históricos y se enlaza `ReverseAsync` con el asiento original. Todo comparte transacción. Si el retiro dejaría
stock negativo o una valoración no representable, se rechaza y no se devuelve material ni se revierte el asiento.
La anulación conserva todos los datos originales y añade motivo, actor, fecha y enlaces inversos. No requiere
que las cuentas o productos históricos sigan activos, igual que ACUERDO-04.

## API para Andy

Base: `/api/v1/production`. Empresa y actor provienen de la sesión; no se envían en el cuerpo.
El módulo habilitado es `inventory`; no hace falta registrar un nuevo módulo en la configuración compartida.

| Método y ruta relativa | Permiso | Resultado |
| --- | --- | --- |
| `GET /options` | `inventory.production.read` | Productos elegibles, bodegas activas y cuentas elegibles de la empresa |
| `GET /recipes?page=&pageSize=&search=&isActive=&familyId=` | `.read` | `PagedResult<ProductionRecipeResponse>`; incluye versiones |
| `GET /recipes/{id}` | `.read` | Definición y componentes de esa versión |
| `POST /recipes` | `inventory.production.write` | Crear receta; 201, o 200 al reintentar |
| `POST /recipes/{id}/versions` | `.write` | Crear desde la última versión, con nuevo `id` |
| `PATCH /recipes/{id}/status` | `.write` | `{ "isActive": false }`; el campo es obligatorio |
| `GET /orders?page=&pageSize=&status=&from=&to=` | `.read` | Resúmenes; `Draft`, `Completed`, `Cancelled` |
| `GET /orders/{id}` | `.read` | Orden, materiales, variaciones, costos y trazas |
| `GET /orders/{id}/availability` | `.read` | Mismo detalle actualizado; disponibilidad/faltantes solo en `Draft` |
| `POST /orders` | `.write` | Crear borrador; 201, o 200 al reintentar |
| `POST /orders/{id}/complete` | `inventory.production.complete` | 200: cierre confirmado o reintento reconocido |
| `POST /orders/{id}/cancel` | `inventory.production.cancel` | 200: anulación confirmada o reintento reconocido |

`.read`/`.write` en la tabla abrevia el prefijo completo `inventory.production`.
Los selectores de `/options` no requieren permisos adicionales de lectura del plan o del catálogo: se
autorizan como parte de la función Producción. Para abrir detalles contables o kardex desde otra pantalla,
se respetan los permisos existentes de esos endpoints.

### Ejemplos de solicitudes

Los UUID de ejemplo deben sustituirse por IDs reales de la empresa. Los códigos son ejemplos, no se crean automáticamente.

```json
{
  "id": "11111111-1111-4111-8111-111111111111",
  "code": "REC-001",
  "name": "Producto terminado",
  "productId": "22222222-2222-4222-8222-222222222222",
  "yield": 10,
  "wastePercent": 20,
  "indirectCost": 10,
  "accounts": { "materials": "1.01", "finishedGoods": "1.02", "overhead": "5.01" },
  "components": [ { "productId": "33333333-3333-4333-8333-333333333333", "quantity": 20 } ]
}
```

`POST /orders`:

```json
{
  "id": "44444444-4444-4444-8444-444444444444",
  "recipeId": "11111111-1111-4111-8111-111111111111",
  "warehouseId": "55555555-5555-4555-8555-555555555555",
  "date": "2026-12-03",
  "quantity": 10
}
```

`POST /orders/{id}/complete`, después de mostrar el resumen y pedir confirmación al usuario:

```json
{
  "operationId": "66666666-6666-4666-8666-666666666666",
  "date": "2026-12-03",
  "quantity": 8,
  "overheadCost": 12,
  "materials": [ { "productId": "33333333-3333-4333-8333-333333333333", "quantity": 26 } ]
}
```

Con promedio de materiales de USD 2: consumo previsto 25, costo previsto total 60, consumo real 26,
costo real de materiales 52, indirectos reales 12, terminado 8, costo total 64 y unitario 8.
Variación de costo +4, de cantidad terminada −2 y de consumo +1. No se envía el promedio ni esos totales en el cierre.

`POST /orders/{id}/cancel`:

```json
{ "operationId": "77777777-7777-4777-8777-777777777777", "date": "2026-12-03", "reason": "Corregir orden" }
```

### Respuestas, errores y enlaces

La respuesta de orden contiene `order` (resumen), `materials`, costos/variaciones y auditoría.
`consumptionMovementId`, `receiptMovementId` y `journalEntryId` identifican los originales;
`consumptionReturnId`, `receiptReturnId` y `reversalJournalEntryId` identifican la anulación.
Una orden anulada conserva su costo original como histórico; su estado no debe contarse como producción vigente.

- Kardex: `/api/v1/products/{productId}/kardex?warehouseId={warehouseId}&movementId={movementId}`.
- Asiento: `/api/v1/journal-entries/{journalEntryId}`.

En el kardex, `movementId` selecciona la página que contiene el movimiento; no elimina los demás
registros de esa página. Andy puede resaltar la fila cuyo `movementId` coincide con el enlace.

- 400: cuerpo incompleto o formato inválido; 401/403: sesión o permiso; 404: documento inexistente o ajeno.
- 409: identidad repetida con otro contenido, orden ya terminada con otro cierre, código duplicado,
  versión no vigente para editar o dos versiones activas.
- 422: `production_product_not_available`, `production_warehouse_not_available`,
  `production_account_not_configured`, `production_recipe_inactive`, `inventory_insufficient_stock`,
  `production_valuation_precision`, `inventory_return_valuation_requires_review`, `period_closed`, `period_not_found`
  o validación de cantidades/costos/fechas. El cuerpo sigue `ProblemDetails` y expone `code`.

Ante timeout se conserva la misma identidad y el mismo cuerpo; se consulta la orden antes de ofrecer otro cierre.
No cambiar automáticamente `operationId` al reintentar. Mantener borradores ante errores y no anunciar éxito en cancelaciones.

## Migración y despliegue

`20261203154725_InventoryProduction` crea cuatro tablas en `inventory`: `production_recipes`,
`production_recipe_components`, `production_orders` y `production_order_materials`. Incluye claves compuestas
por empresa, RLS forzada, restricciones de estados/valores y una versión activa por código. El rol runtime no
puede borrar estas tablas ni editar componentes de una versión. No se modifican migraciones anteriores.

Con conexión migradora local configurada según el [README](../../README.md):

```sh
dotnet run --project src/Backend/ERP.DbMigrator -- migrate
dotnet ef migrations has-pending-model-changes --project src/Backend/ERP.Modules.Inventory --startup-project src/Backend/ERP.DbMigrator --context InventoryDbContext --configuration Release --no-build
```

En el entorno compartido integra y aplica Noe. Debe asignar los cuatro permisos a los roles autorizados
y recargar la sesión. La semilla `seed-dev` sincroniza Administrador únicamente en los datos ficticios locales.
La reversión al destino `20261202234231_PreservePhysicalCountCosts` elimina recetas y órdenes: requiere respaldo,
aplicación detenida y coordinación de Noe si existen datos. No se ejecuta automáticamente.

```sh
dotnet ef migrations script 20261202234231_PreservePhysicalCountCosts 20261203154725_InventoryProduction --project src/Backend/ERP.Modules.Inventory --startup-project src/Backend/ERP.DbMigrator --context InventoryDbContext
```
