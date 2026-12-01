# ACC-03 ↔ Ventas: códigos de cuenta para confirmar una venta

**Para:** Casas (Ventas, SAL-02) y Noe (integración). **De:** Romero (Contabilidad, ACC-03 / #17).
**Estado: RESUELTO el 28/11/2026.** Michael aplicó el cambio en el **PR #51** (`fix(sales): use configured
posting account codes`): `SaleService` ya envía **códigos** tomados de un mapeo provisional por empresa, y la
confirmación de ventas funciona contra `AccountingPostingService` sin relajar ninguna validación.
Contabilidad **no** modificó `ERP.Modules.Sales`; el cambio es de Ventas.

> **Lo que sigue pendiente es distinto de este bloqueo:** la atomicidad entre módulos es **PLAT-03 (#35, Reyes)**
> y **no** la resuelve el PR #51 (ver «Lo que el PR #51 no resuelve»). El contrato definitivo
> `IPostingAccountMap` de **#36** ya existe (primera parte de #36, rama `feature/accounting-configuracion`),
> pero Ventas **aún no lo consume**: el mapeo que usa este documento sigue siendo provisional.

## Qué cambió en Contabilidad

`AccountingPostingService` ya valida, como define ACUERDO-02, que cada línea apunte a una cuenta que:

1. exista en el plan de **la empresa activa**,
2. esté **activa**, y
3. **admita movimientos** (`allows_posting`).

`PostingLine.AccountCode` es un **código del plan** (`^[A-Z0-9._-]{1,40}$`, normalizado como en ACC-01),
no un nombre de cuenta ni un identificador universal entre empresas.

## Cómo quedó resuelto (PR #51)

`SaleService.ConfirmAsync` **ya no usa nombres de cuenta.** Resuelve los códigos de un mapeo provisional por
empresa leído de la configuración, con la misma forma que el de Compras:

```
Sales:PostingAccounts:<tenantId>:<Function>
```

con las funciones `Cash`, `Revenue`, `VatPayable`, `CostOfGoodsSold` e `Inventory`. Los valores se normalizan
con `Trim().ToUpperInvariant()` y se exigen **sólo** las funciones que la venta necesita de verdad:
`VatPayable` nada más si hay IVA, y el par costo/inventario nada más si la venta mueve existencias.

Dos propiedades del cambio que importan a Contabilidad:

1. **La configuración se valida antes de mover inventario.** Si falta una cuenta, `SaleService` lanza
   `posting_account_not_configured` (422) **antes** de llamar a `InventoryStockService.RegisterAsync`, así que
   no queda stock descontado por una configuración incompleta. Es exactamente el orden que pide
   [acc04-diseno.md](acc04-diseno.md) §4.2.
2. **Contabilidad no cedió nada.** Los códigos siguen validándose contra el plan de la empresa activa: cuenta
   existente, activa y que admita movimientos. No se adivina por nombre, no se crean cuentas y no se relajó
   ninguna validación para que la venta pasara.

La tabla de abajo es, por tanto, **historia**: así enviaba Ventas antes del PR #51.

| Lo que enviaba Ventas antes | Resultado con ACC-03 |
|---|---|
| `"Caja"`, `"Ventas"`, `"IVA por pagar"`, `"Costo de ventas"`, `"Inventario"` | rechazados con `posting_account_not_available` (422) |

Un nombre con espacios no puede normalizarse a un código válido. El comportamiento de Contabilidad era el
acordado: no adivinar una cuenta por su nombre ni crear cuentas por omisión.

## Lo que el PR #51 **no** resuelve

Para no leer este cambio como más de lo que es:

- **No demuestra rollback completo de Ventas.** `SaleService.ConfirmAsync` sigue usando
  `db.InTenantTransactionAsync(...)`, una transacción **local** de Ventas; **no** adopta
  `InSharedTenantTransactionAsync` como ya hizo Compras. `InventoryStockService.RegisterAsync` sigue abriendo
  su **propia** transacción sobre su propio contexto, así que un fallo **después** de mover stock —por ejemplo
  un descuadre, o una cuenta desactivada entre la validación y la contabilización— puede dejar el movimiento de
  salida y el costo promedio ya confirmados sin venta ni asiento. Validar la configuración antes de tocar
  inventario **reduce** el caso más probable; no lo convierte en atomicidad.
  La atomicidad entre módulos es **PLAT-03 (#35), de Reyes**, y sigue **pendiente**.
  **Este documento no debe citarse como evidencia de rollback entre módulos.**
- **No es el contrato definitivo.** `Sales:PostingAccounts:<tenantId>` es un mapeo **provisional** en
  configuración, igual que `Purchases:PostingAccounts:<tenantId>`. El contrato `IPostingAccountMap` de
  **#36 ya existe** y está implementado (ver [acc04-diseno.md](acc04-diseno.md) §11), pero **Ventas todavía no
  lo consume**: los pasos para migrar están en §11.2 de ese documento. Mientras siga en configuración, cambiar una cuenta exige editar ajustes y
  redesplegar, no una pantalla, y nada valida que el código configurado exista en el plan hasta el momento de
  contabilizar.
- **No toca los períodos contables.** `period_closed` sigue declarado y **no** evaluado (#36).

## Cambio mínimo que necesita Ventas

Los códigos del recorrido del acuerdo (ya usados en las pruebas de ACC-03) son:

| Operación de la venta | Código | Nombre sugerido | Tipo / naturaleza |
|---|---|---|---|
| Cobro al contado | `1.1.01` | Caja | Asset / Debit |
| Salida de inventario | `1.1.02` | Inventario | Asset / Debit |
| IVA cobrado | `2.1.01` | IVA ventas por pagar | Liability / Credit |
| Ingreso por ventas | `4.1.01` | Ventas | Income / Credit |
| Costo de la mercancía vendida | `5.1.01` | Costo de ventas | Expense / Debit |

Dos opciones, en orden de preferencia; **el PR #51 aplicó la segunda** (códigos provisionales, pero leídos de
configuración por empresa en vez de compilados):

1. **Mapeo configurable por empresa (preferida; la configuración es #36).** #36 publica en
   `ERP.Modules.Accounting.Contracts` el contrato para consultar las cuentas configuradas de la empresa
   (Caja, Ventas, Inventario, Costo de ventas, IVA en compras, IVA por pagar, CxC, CxP) y, según su
   descripción, incluye reemplazar los nombres fijos de `SaleService.cs` por esa configuración, coordinado
   con Casas y Torres. Ventas resuelve el código desde ahí y falla con un error de negocio propio si falta,
   antes de llamar a Contabilidad. Así cada empresa puede usar su propia codificación.
2. **Constantes provisionales (lo aplicado en el PR #51).** Sustituir los cinco nombres por códigos
   configurados por empresa, documentando que es provisional. Desbloquea la demostración y, al estar la clave
   indexada por `tenantId`, **no** obliga a que toda empresa use la misma codificación; lo que falta es que
   esos códigos se administren desde una pantalla y se validen al guardarlos, que es #36.

En ambos casos la empresa debe tener esas cuentas creadas, activas y con movimientos habilitados; hoy el
seeder de desarrollo **no** crea plan de cuentas, así que hay que crearlas por ACC-01 (API o pantalla) antes de confirmar.

## Lo que Contabilidad no va a hacer

- No se acepta un nombre de cuenta como código: eliminaría el aislamiento por empresa y la validación del plan.
- No se crean cuentas automáticamente al contabilizar.
- No se relaja la validación para "dejar pasar" la confirmación.

## Criterio de aceptación conjunto

- **CUMPLIDO.** Confirmar una venta deja un asiento cuadrado con las líneas del acuerdo
  (caja, ventas, IVA cuando aplica, costo e inventario) y la clave `sales:invoice:{id}`.
  Verificado por `SalesApiTests.Confirmar_descuenta_stock_contabiliza_costo_reintenta_sin_duplicar_lineas_y_lista_venta`,
  que crea las cuentas reales por ACC-01, confirma y comprueba el stock final y el costo.
- **CUMPLIDO.** Reintentar la confirmación del mismo documento devuelve el mismo asiento y el mismo
  movimiento, sin duplicar líneas; lo cubre la misma prueba.
- **CUMPLIDO.** Si falta una cuenta del mapeo, la venta **no** queda confirmada, el error indica qué funciones
  faltan y **el stock no se mueve**. Lo cubre
  `SalesApiTests.Confirmar_sin_configuracion_contable_rechaza_antes_de_mover_inventario`, que comprueba que las
  existencias quedan intactas. Esa prueba es la garantía del orden «validar antes de mover inventario» y
  **debe conservarse**.
- **NO CUMPLIDO.** Documento, movimiento de stock y asiento en una sola transacción: sigue dependiendo de
  **PLAT-03 (#35)**, que no forma parte de #17 y hoy **no** se cumple. Ventas aún usa transacción local.

## Pendientes relacionados, para no confundirlos con este bloqueo

- **PLAT-03 (#35)**: conexión y transacción compartidas entre módulos.
- **#36 ([ACC-04])**: cuentas configurables por empresa, períodos contables y asientos manuales.
  Mientras no exista el catálogo de períodos, `period_closed` está declarado pero **no** se evalúa.
- **#34 ([ACUERDO-04] Anulaciones y devoluciones)**: `ReverseAsync` sigue deshabilitado
  (`journal_reverse_pending`) hasta acordar la corrección del documento y su efecto en inventario.
