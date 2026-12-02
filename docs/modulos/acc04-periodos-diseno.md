# ACC-04 · Diseño de períodos contables (#36, segunda entrega)

**Autor:** Romero (joel1251) · **Fecha:** 28/11/2026 · **Actualizado:** 02/12/2026 · **Estado:** catálogo,
contrato `IAccountingPeriodService`, validación en `AccountingPostingService`, espera acotada y rollback entre
módulos **implementados y probados**

> **Qué está implementado y qué queda pendiente en #36.**
>
> - **Implementado (PR A #62 + este bloque PR B):** catálogo mensual, historial auditable, pantalla,
>   contrato `IAccountingPeriodService` en `ERP.Modules.Accounting.Contracts`, conexión obligatoria a
>   `AccountingPostingService` (`period_not_found` y `period_closed` 422), lectura fresca bajo `FOR SHARE`
>   (sin valores antiguos del `ChangeTracker`), cierre coordinado con `FOR UPDATE` y `lock_timeout` acotado
>   (5 s por defecto, `period_close_busy` 409) y cancelable, reintentos preservados antes de validar período
>   y pruebas de rollback conjunto en Compras y Ventas (#35 ya integrado en `d4ba11e`).
> - **Pendiente fuera de este bloque:** asientos manuales y balance de comprobación (segundo bloque de #36,
>   después de revisar/publicar esta entrega), adopción de `IPostingAccountMap` por Michael (Ventas) y Torres
>   (Compras), y reversos (`ReverseAsync`, #34).
>
> Complemento de [acc04-diseno.md](acc04-diseno.md), que cubre la configuración de cuentas por empresa.
> **Fuera de este documento:** anulaciones/reversos (**#34**) y estados financieros (**#55**).

## 1. Punto de partida comprobado

| Hecho | Estado |
|---|---|
| `JournalEntry.Post(nowUtc, isPeriodOpen)` **ya recibe** el estado del período y lanza `period_closed` | **EXISTE** (dominio) |
| Prueba unitaria `Periodo_cerrado_bloquea_la_contabilizacion` | **EXISTE** (`JournalEntryTests`) |
| `period_closed` → 422 en el catálogo de errores del contrato | **EXISTE** (docs/contratos-modulos.md:336) |
| Permiso `accounting.periods.close`, descrito como «Cerrar y reabrir períodos contables» | **EXISTE** (`AccountingModule.cs:54`, declarado en `GetPermissions()` en la línea 73) |
| Catálogo de períodos, tabla, historial, servicio, API y pantalla | **IMPLEMENTADO (PR A)**, ver §9 |
| El camino de persistencia (`AccountingPostingService` → `JournalEntryEntity`) **no** evalúa el período | **EXISTE así hoy**, y es la brecha que cierra esta entrega |

> **Precisión importante:** el dominio ya sabe rechazar un período cerrado, pero el servicio que de verdad
> contabiliza (#17) usa `JournalEntryEntity` y **nunca** consulta el período. Por eso el contrato dice que
> `period_closed` está *«declarado pero no se evalúa»*. Esta entrega **no inventa** la regla: le da una fuente
> de datos y la conecta al camino de persistencia.

## 2. Períodos por empresa (PROPUESTO)

### 2.1 Definición

| Campo | Tipo | Regla |
|---|---|---|
| `TenantId` | `uuid` | Empresa dueña; aislamiento por RLS |
| `StartDate` | `date` | Primer día **incluido** |
| `EndDate` | `date` | Último día **incluido** |
| `Status` | `text` | `Open` o `Closed` |
| `Name` | `text` | Etiqueta para mostrar, p. ej. «2026-11» |

- **Límites inclusivos en ambos extremos.** Un período 2026-11-01 → 2026-11-30 contiene el 1 y el 30.
  Se escribe así en la comprobación para no dejarlo a interpretación: `StartDate <= fecha AND fecha <= EndDate`.
  En SQL, `accounting_date BETWEEN start_date AND end_date`, que en PostgreSQL es inclusivo.
- `StartDate <= EndDate` como **restricción de base** (`ck_accounting_periods_range`), no sólo validación C#.
- Se usan `DateOnly`/`date`, nunca `timestamptz`: un período es un rango de **fechas contables**, no de instantes.

### 2.2 Períodos mensuales — **confirmado por Noe (D-1)**

Noe respondió expresamente: «**Sí, mensuales y con historial**». Los períodos son **mensuales**, alineados al
mes natural, con generación por año para la empresa, **como organización contable** y no como obligación
tributaria.

Razones, todas de organización interna:

- Un período corto acota el daño de un error: se cierra el mes revisado y se sigue trabajando en el siguiente.
- El nombre del período es evidente («2026-11») y la comprobación de superposición resulta trivial.
- Coincide con el corte con el que el equipo ya revisa cifras.

> **No se justifica por el IVA.** El SRI contempla declaraciones de IVA **mensuales y también semestrales**
> según el tipo de contribuyente y sus operaciones, así que no existe un «ciclo mensual» universal del que
> derivar la duración del período contable. La frecuencia de declaración de cada empresa es un dato aparte y el
> diseño no la deduce ni la impone.
> Fuente: <https://www.sri.gob.ec/impuesto-al-valor-agregado-iva>

El diseño **sigue sin depender** de que sean mensuales: la tabla guarda rangos arbitrarios. La regla mensual
vive en la API (`POST /periods` recibe `year` y `month`, y el servidor calcula el mes natural) y en
`AccountingPeriod.ForMonth`; `AccountingPeriod.Create` acepta cualquier rango válido. Cambiar la duración más
adelante no toca el esquema ni la validación de fechas, sólo quién crea las filas.

### 2.3 Prohibición de superposición

Dos períodos de la **misma empresa** no pueden compartir ni un solo día.

Mecanismo propuesto, en la base y no sólo en C#:

```sql
-- Requiere btree_gist HABILITADA en esta base (ver más abajo), no sólo presente en la imagen.
ALTER TABLE accounting.accounting_periods
  ADD CONSTRAINT ex_accounting_periods_no_overlap
  EXCLUDE USING gist (
    tenant_id WITH =,
    daterange(start_date, end_date, '[]') WITH &&
  );
```

- `'[]'` declara el rango **inclusivo en ambos extremos**, coherente con §2.1.
- `tenant_id WITH =` limita la exclusión a cada empresa: dos empresas **sí** pueden tener el mismo noviembre.
- Una restricción de exclusión resuelve además la carrera de dos altas simultáneas, que una comprobación
  `SELECT` previa en C# no evita.
#### Habilitar `btree_gist` en cada base (requisito, no sólo disponibilidad)

Que la imagen `postgres:17-alpine` **traiga** el módulo no basta: una extensión se instala **en cada base de
datos** donde se vaya a usar, y mientras no se instale, la restricción de exclusión falla al crearse porque la
clase de operadores `gist` no existe para `uuid`.

La migración que cree la tabla debe, por tanto, **habilitar la extensión antes** de la restricción:

```sql
CREATE EXTENSION IF NOT EXISTS btree_gist;
```

- `IF NOT EXISTS` la hace idempotente: no falla si otra migración o la plantilla ya la instaló.
- La instalación afecta **sólo la base actual**, así que hace falta en *cada* base: `production`, `development`
  y **cada base temporal** que levanten las pruebas con Testcontainers. Las bases efímeras se crean vacías, de
  modo que sin esta sentencia las pruebas de superposición fallarían aunque en el entorno real funcionara.
- **Permisos del migrador:** en PostgreSQL 17, `btree_gist` **sí es una extensión de confianza** (*trusted*).
  Puede instalarla un usuario no superusuario con permiso `CREATE` sobre la base actual. Si ya está
  habilitada, se reutiliza. No se propone dar privilegios de superusuario al rol que ejecuta `ERP.DbMigrator`.
  Referencias: <https://www.postgresql.org/docs/17/btree-gist.html> y
  <https://www.postgresql.org/docs/17/sql-createextension.html>.

> **A verificar antes de implementar:** comprobar si la extensión ya está habilitada y, si falta, si el rol
> de migración tiene `CREATE` sobre esa base y el proveedor admite su instalación. Si faltan permisos,
> coordinar su habilitación con el integrador antes del despliegue; no elevar el rol de la aplicación.
> Sólo si la extensión no puede habilitarse se evalúa la alternativa. No se ha comprobado este requisito
> en Neon ni se propone modificar bases compartidas durante el diseño. Avisar al equipo antes de generar
> la migración, como exige la guía del repositorio.

- Si el equipo no puede habilitar `btree_gist`, la alternativa por validar es comprobar el solapamiento en
  todas las escrituras dentro de transacciones `SERIALIZABLE`, con reintentos por fallos de serialización.
  Un índice único sobre `(tenant_id, start_date)` no impide por sí solo todos los solapamientos.
  **Recomiendo la restricción de exclusión** por expresar la regla directamente en la base (decisión D-2).

### 2.4 Fecha sin período: se rechaza, no se presume abierta

Si la `AccountingDate` de una contabilización **nueva** no cae en ningún período de la empresa:

- **Se rechaza** con `period_not_found` (422, §3.3). **No se presume abierto.**
- **No se crea el período automáticamente**, igual que no se crean cuentas automáticamente.

Razón: presumir abierto convierte un olvido de configuración en asientos silenciosos en fechas que nadie
pensaba contabilizar —un asiento con fecha 2019 o 2031 por un error de captura—. Que falle es la respuesta
segura, y el mensaje debe decir qué falta para que el contador lo arregle en un paso.

Esto es coherente con lo que el contrato ya afirma: *«no se presume abierto por ausencia de catálogo»*.

> **Nota de despliegue (D-3):** al activar esta regla, una empresa sin períodos cargados **no podrá contabilizar
> nada**. Hace falta decidir cómo se siembran los períodos de las empresas existentes antes de activarla.
> Propongo que la pantalla ofrezca «generar los doce meses de un año» y que la regla se active **después** de
> que cada empresa tenga su año en curso cargado.

## 3. Abrir, cerrar y reabrir (PROPUESTO)

### 3.1 Estados y transiciones

Sólo dos estados, `Open` y `Closed`, y dos transiciones, ambas reversibles:

```
  Open  ──cerrar(motivo opcional)──▶  Closed
  Open  ◀──reabrir(motivo OBLIGATORIO)──  Closed
```

**No hay un tercer estado «bloqueado» ni un cierre definitivo en #36** (§3.3).

### 3.2 Permisos y auditoría

**Cerrar y reabrir ya tienen permiso, y no hace falta inventar otro.**

| Acción | Permiso | Estado |
|---|---|---|
| Cerrar un período | `accounting.periods.close` | **EXISTE** (`AccountingModule.cs:54`) |
| Reabrir un período | `accounting.periods.close`, **el mismo** | **EXISTE**: su descripción declarada ya es «Cerrar y reabrir períodos contables» |
| Crear un período | `accounting.periods.close` (reutilizado) | **PROPUESTO** reutilizarlo |
| Listar períodos | `accounting.entries.read` (**EXISTE**) | **PROPUESTO** reutilizarlo |

- **No propongo `accounting.periods.write` ni `accounting.periods.read`.** El permiso de escritura ya existe y
  su descripción cubre explícitamente ambas transiciones; añadir un segundo nombre para lo mismo dejaría dos
  permisos que hay que asignar juntos siempre, y a quien configure roles no le quedaría claro cuál manda.
- **Crear** un período se agrupa con cerrar y reabrir bajo `accounting.periods.close` porque es la misma
  responsabilidad —definir el calendario contable— y la ejerce el mismo rol. El nombre del permiso queda algo
  más estrecho que su alcance; aun así prefiero reutilizarlo antes que añadir `accounting.periods.manage`,
  salvo que el equipo prefiera la precisión del nombre (decisión **D-6**).
- **Listar** reutiliza `accounting.entries.read` («Consultar asientos y libros»): quien consulta el libro diario
  necesita ver en qué período cae cada asiento, y un permiso de sólo lectura aparte no protegería nada que ese
  no proteja ya.
- Sigue siendo un permiso **distinto** del plan de cuentas (`accounting.accounts.write`) y del mapeo de cuentas:
  cerrar un período frena la operación de Ventas y Compras de toda la empresa.
- Cada transición registra **quién, cuándo y por qué**:

| Campo | Regla |
|---|---|
| `ClosedAtUtc` / `ClosedBy` | Instante UTC y usuario del cierre |
| `ReopenedAtUtc` / `ReopenedBy` | Instante UTC y usuario de la última reapertura |
| `Reason` | **Obligatorio al reabrir**, opcional al cerrar |

- **Decisión D-4, confirmada por Noe («con historial») e implementada:** los campos anteriores son un atajo de
  lectura con **la última** transición; la verdad auditable está en `accounting.accounting_period_events`, una
  fila por transición (creación, cierre y reapertura) con empresa, usuario del contexto confiable, instante UTC
  y motivo. La fila del período y su evento se guardan **en la misma transacción**, así que no puede existir un
  cierre sin su evento ni un evento sin su cierre.
- Los instantes de auditoría **sí** son `timestamptz` UTC: son hechos del sistema, no fechas contables (§3.4).

### 3.3 Cierre operativo frente a cierre contable definitivo

| | **Cierre operativo** (lo que entra en #36) | **Cierre contable definitivo** (fuera de #36) |
|---|---|---|
| Qué hace | Impide **nuevas** contabilizaciones con fecha del período | Declara el ejercicio terminado e irreversible |
| Reversible | **Sí**, reabriendo con motivo | No |
| Requiere | Permiso `accounting.periods.close` (**EXISTE**) | Asientos de cierre de resultados, validación del balance, bloqueo del ejercicio |
| Estado en #36 | **PROPUESTO aquí** | **No se diseña ni se implementa** |

**#36 entrega sólo el cierre operativo.** El cierre definitivo arrastra asientos de cierre de resultados y
traspaso a patrimonio, que son un proceso contable completo y no están en los criterios de aceptación de #36.
Mezclarlos aquí ampliaría la tarea sin acuerdo. Queda anotado como tarea futura, no como deuda de #36.

### 3.4 Cerrar o reabrir **no toca ningún asiento**

- Cerrar un período **no modifica, no recalcula y no marca** los asientos que ya contiene. Es una regla sobre lo
  que se puede escribir **después**, no sobre lo ya escrito.
- Reabrir **no revive, no reabre y no altera** asientos. Sólo vuelve a permitir asientos nuevos con esa fecha.
- Los asientos y sus líneas siguen siendo **inmutables** (`JournalImmutabilityTests`, **EXISTE**). Corregir algo
  ya contabilizado es un **reverso**, que es **#34**.
- Las líneas conservan el `AccountCode` del momento de contabilizar, así que el libro diario de un período
  cerrado se lee igual antes y después del cierre (ver acc04-diseno.md §4.4, **EXISTE**).

## 4. Contrato y conexión con el servicio contable (PROPUESTO — pendiente de acuerdo)

> Las firmas de este apartado **no están acordadas**. El consumidor principal es mi propio
> `AccountingPostingService`, así que aquí hay menos coordinación externa que en el mapeo de cuentas, pero
> **Michael y Torres deben confirmar los códigos de error**, porque sus módulos los van a recibir como 422.

### 4.1 Firmas propuestas

```csharp
namespace ERP.Modules.Accounting.Contracts;

public enum AccountingPeriodStatus { Open, Closed }

/// <param name="Id">Identificador del período en la empresa activa.</param>
/// <param name="Name">Etiqueta para mostrar, p. ej. «2026-11».</param>
/// <param name="StartDate">Primer día incluido.</param>
/// <param name="EndDate">Último día incluido.</param>
public sealed record AccountingPeriodInfo(
    Guid Id,
    string Name,
    DateOnly StartDate,
    DateOnly EndDate,
    AccountingPeriodStatus Status);

/// <summary>
/// Consulta de períodos de la empresa activa. La empresa se toma del <c>ITenantContext</c> confiable
/// del servidor: ningún parámetro la recibe, igual que en <c>IPostingAccountMap</c>.
/// </summary>
public interface IAccountingPeriodService
{
    /// <summary>
    /// Período que contiene esa fecha contable, o null si ninguno la contiene.
    /// Sólo consulta: no crea períodos ni presume estado.
    /// </summary>
    Task<AccountingPeriodInfo?> FindByDateAsync(DateOnly accountingDate, CancellationToken cancellationToken);

    /// <summary>
    /// Exige un período abierto para esa fecha y lo <b>bloquea para lectura</b> hasta el fin de la
    /// transacción en curso, de modo que un cierre concurrente no pueda colarse (§4.4).
    /// Lanza <c>period_not_found</c> si no hay período y <c>period_closed</c> si está cerrado; ambos 422.
    /// </summary>
    Task<AccountingPeriodInfo> RequireOpenForPostingAsync(DateOnly accountingDate, CancellationToken cancellationToken);

    /// <summary>Listado para la pantalla, ordenado por fecha inicial descendente.</summary>
    Task<IReadOnlyList<AccountingPeriodInfo>> ListAsync(int page, int pageSize, CancellationToken cancellationToken);
}
```

### 4.2 Se valida `AccountingDate`, nunca la fecha UTC del servidor

- La fecha evaluada es **`PostingRequest.AccountingDate`**, un `DateOnly` que el módulo origen envía y que el
  contrato ya define como *«fecha contable (fecha local Ecuador, no instante UTC)»* (**EXISTE**).
- **Nunca** `clock.GetUtcNow()`. Un asiento contabilizado a las 20:00 de Ecuador cae en el día siguiente en UTC;
  usar el reloj del servidor movería asientos de período cerca del fin de mes.
- `TimeProvider` sigue usándose sólo para `CreatedAtUtc` y la auditoría de cierres, que **sí** son instantes.

### 4.3 Errores: cerrado y inexistente son distintos

| Situación | Código | HTTP | Mensaje orientado a la acción |
|---|---|---|---|
| Hay período y está cerrado | `period_closed` (**EXISTE** en el dominio y en el contrato) | **422** | «El período contable de 2026-10-15 está cerrado.» |
| No hay período para esa fecha | `period_not_found` (**PROPUESTO**, nuevo) | **422** | «No hay período contable que contenga 2026-10-15 en esta empresa.» |

Separarlos importa porque la acción del usuario es distinta: ante `period_closed` se reabre el período o se
corrige la fecha del documento; ante `period_not_found` se crea el período que falta. Un solo código obligaría
a Ventas y Compras a mostrar un mensaje ambiguo.

Ninguno de los dos revela datos de otra empresa.

### 4.4 Orden obligatorio: el reintento se resuelve **antes** de mirar el período

Éste es el punto donde un cierre podría romper algo que ya estaba bien:

1. **Primero**, buscar el asiento por `(tenant_id, idempotency_key)`. Si existe y el contenido coincide,
   **devolver el asiento existente** y terminar. **No se consulta el período.**
2. Si la clave existe con contenido distinto → `posting_idempotency_conflict` (409). Tampoco se mira el período.
3. **Sólo para un asiento nuevo** se llama a `RequireOpenForPostingAsync`.

Consecuencia: **cerrar un período no rompe el reintento** de un documento contabilizado mientras estaba abierto.
Repetir la confirmación de una venta de octubre sigue devolviendo su asiento aunque octubre ya esté cerrado.

Esto **no es nuevo**: #17 ya resuelve el reintento antes de validar cuentas, y su propio comentario lo dice —
*«un asiento ya confirmado se devuelve aunque después se desactive una cuenta, pero eso no autoriza un asiento
nuevo»*. El período se inserta en **el mismo lugar** de la secuencia, justo después del reintento y junto a la
resolución de cuentas. No cambia el orden existente.

### 4.5 Carrera entre contabilizar y cerrar — mecanismo concreto

**El problema.** Sin protección, esta intercalación deja un asiento en un período cerrado:

```
Sesión A (venta)                  Sesión B (cierre)
  lee período 2026-11 → Open
                                    UPDATE ... SET status='Closed'
                                    COMMIT
  INSERT asiento del 2026-11-20
  COMMIT                            ← asiento nuevo en período cerrado
```

Una comprobación `SELECT` suelta no sirve: entre leer y escribir no hay nada que impida el cierre.

**Mecanismo propuesto: bloqueo de fila sobre el período, dentro de la transacción que contabiliza.**

`RequireOpenForPostingAsync` no hace un `SELECT` cualquiera, sino un **bloqueo compartido** de la fila del
período que durará hasta el commit:

```sql
SELECT id, name, start_date, end_date, status
FROM accounting.accounting_periods
WHERE accounting_date_contained(...)         -- start_date <= @date AND @date <= end_date
FOR SHARE;
```

Y el cierre toma el bloqueo **exclusivo** de la misma fila:

```sql
SELECT id FROM accounting.accounting_periods WHERE id = @id FOR UPDATE;
UPDATE accounting.accounting_periods SET status = 'Closed', ... WHERE id = @id;
```

Por qué funciona:

- `FOR SHARE` y `FOR UPDATE` son **incompatibles**: mientras la transacción que contabiliza mantiene el bloqueo
  compartido, el cierre **espera**. El asiento termina de insertarse y sólo entonces se cierra el período.
- Al revés también: si el cierre llegó primero, la contabilización **espera** y, al obtener el bloqueo, lee
  `status = 'Closed'` y devuelve `period_closed`. **Nunca lee un estado obsoleto.**
- Varias contabilizaciones concurrentes **no se estorban** entre sí: `FOR SHARE` es compartido. Sólo el cierre,
  que es poco frecuente, serializa.
- Funciona en el nivel de aislamiento por defecto (`READ COMMITTED`): **no** exige `SERIALIZABLE` ni reintentos
  por fallo de serialización.

Requisitos y encaje con lo que ya existe:

- Exige que **la contabilización ocurra dentro de una transacción**, que es justo lo que #17 ya garantiza:
  `PostAsync` corre en `InTenantTransactionAsync` y exige una transacción activa para el contexto de empresa.
- En una confirmación de Compras, el bloqueo vive en la **transacción compartida** que abre
  `InSharedTenantTransactionAsync` (**EXISTE**), así que cubre documento, movimiento y asiento.
  En Ventas, mientras no llegue **#35**, el bloqueo sólo cubre la transacción de Contabilidad: protege el período
  pero **no** aporta atomicidad entre módulos. **Este documento no debe citarse como evidencia de rollback
  entre módulos.**
#### La espera del cierre es limitada y cancelable (no «milisegundos»)

Un cierre puede **esperar** a que terminen las contabilizaciones en vuelo: eso es el comportamiento correcto,
pero **no se puede prometer cuánto durará**. `FOR UPDATE` espera a que las transacciones que ya tienen el
bloqueo **terminen**, y su duración depende de ellas, no del cierre: una confirmación de compra lenta, una
transacción compartida de #35 que abarca varios módulos, un cliente que abrió transacción y quedó colgado, o
una sesión detenida en un punto de interrupción pueden retener la fila indefinidamente.
Referencia: <https://www.postgresql.org/docs/17/explicit-locking.html>

Por eso el cierre **no espera sin límite**. Mecanismo propuesto:

| Medida | Qué hace |
|---|---|
| `SET LOCAL lock_timeout = '5s'` al inicio de la transacción de cierre | Si el bloqueo no se obtiene en ese plazo, PostgreSQL aborta **sólo esa** sentencia y la transacción de cierre se deshace; **ninguna** contabilización en curso se interrumpe |
| `CancellationToken` propagado hasta el comando | Si quien cerró abandona la pantalla o cae la petición, la espera se cancela en lugar de seguir ocupando una conexión |
| Error de negocio al agotarse el plazo | `period_close_busy` (**PROPUESTO**, 409): «Hay operaciones contabilizando en este período. Vuelve a intentarlo.» |

- El plazo concreto es ajustable y es parte de la decisión **D-5**; propongo **5 s** como punto de partida:
  suficiente para no fallar ante la contabilización normal, corto para no dejar la pantalla bloqueada ni la
  conexión ocupada.
- `lock_timeout` es preferible a `FOR UPDATE NOWAIT`: `NOWAIT` falla de inmediato ante cualquier
  contabilización simultánea, lo que haría el cierre poco fiable en horario de trabajo.
- **Reintentar el cierre es seguro**: la transacción abortada no dejó cambios y el estado del período no se tocó.
- Lo que **nunca** ocurre, con o sin plazo agotado: un asiento nuevo dentro de un período ya cerrado. Si el
  cierre se rinde, el período sigue **abierto**; el fallo es del cierre, no de la regla contable.

## 5. Pantalla de períodos (PROPUESTO, boceto)

Nueva entrada **«Períodos contables»** en `ShellViewModel`, junto a «Plan de cuentas», «Libro diario» y
«Cuentas por operación». Reutiliza **sólo componentes que ya existen**: `controls:FeedbackBar`,
`controls:FormField`, `controls:PaginationBar`, `controls:EmptyState`, `controls:ConfirmationDialog`,
`CalendarDatePicker` (ya usado en `JournalView`) y las clases `card`, `h1`, `h2`, `muted`, `primary`.

```
┌─ Períodos contables ──────────────────────────────── (h1) ─┐
│ [FeedbackBar: IsBusy / ErrorMessage / SuccessMessage]      │
│ Empresa activa: Comercial Andina        (muted small)      │
│                                                            │
│ ┌─ card ──────────────────────────────────────────────────┐│
│ │ Período   Desde        Hasta        Estado    Acciones  ││
│ │ 2026-11   01/11/2026   30/11/2026   Abierto   [Cerrar]  ││
│ │ 2026-10   01/10/2026   31/10/2026   Cerrado   [Reabrir] ││
│ │ 2026-09   01/09/2026   30/09/2026   Cerrado   [Reabrir] ││
│ └─────────────────────────────────────────────────────────┘│
│ [PaginationBar]                                            │
│                                                            │
│ ┌─ card · Nuevo período ──────────────────────────────────┐│
│ │ [FormField Nombre] [FormField Desde ▾] [FormField Hasta ▾]││
│ │                                   [ Crear ] (primary)   ││
│ │ Las fechas incluyen ambos extremos.        (muted small)││
│ └─────────────────────────────────────────────────────────┘│
└────────────────────────────────────────────────────────────┘
```

- **Fechas siempre visibles** en la fila, no sólo el nombre: el nombre es una etiqueta, el rango es el dato.
- **Acciones según permisos:** sin `accounting.periods.close` las columnas de acción no se muestran y la tarjeta
  «Nuevo período» no aparece; la lista sigue visible con `accounting.entries.read`. Mismo criterio que ya usa
  `AccountsView` con lectura y escritura.
- **Cerrar** abre `ConfirmationDialog` indicando la consecuencia: «Se cerrará 2026-11. No se podrán registrar
  asientos nuevos con fechas del 01/11/2026 al 30/11/2026. Los asientos existentes no se modifican.»
  Campo de motivo **opcional**.
- **Reabrir** abre el mismo diálogo con un `FormField` de **motivo obligatorio**; el botón permanece
  deshabilitado hasta que haya texto.
- Si no hay períodos, `EmptyState` con la acción «Generar los doce meses de 2026» (§2.4, nota de despliegue).
- Endpoints **PROPUESTOS**: `GET /api/v1/accounting/periods`,
  `POST /api/v1/accounting/periods`, `POST /api/v1/accounting/periods/{id}/close`,
  `POST /api/v1/accounting/periods/{id}/reopen`, siguiendo las convenciones CRUD v1.

## 6. Plan de pruebas

> **Estado:** los casos de **fechas límite, superposición (incluida la concurrente), aislamiento, permisos,
> transiciones, historial y generación anual** están implementados y pasan
> (`AccountingPeriodTests`, `AccountingPeriodApiTests`, `PeriodsFrontendTests`). Los casos **12 a 15, 19 a 23,
> 26 y 27** dependen de conectar la regla a la contabilización y quedan para el **PR B**, porque hoy cerrar un
> período no rechaza ningún asiento.

**Fechas límite y rangos** (unitarias + integración)

1. El **primer día** del período se acepta (`StartDate` incluido).
2. El **último día** se acepta (`EndDate` incluido).
3. El día **anterior** a `StartDate` y el **posterior** a `EndDate` no caen en el período.
4. Período de **un solo día** (`StartDate == EndDate`): ese día se acepta.
5. `StartDate > EndDate` se rechaza, y lo rechaza también la **restricción de base**, no sólo C#.

**Superposición**

6. Crear un período que solapa parcialmente otro de la misma empresa → rechazado.
7. Solape de **un solo día** en el borde → rechazado (es el caso que una comparación mal escrita deja pasar).
8. Un período **contenido** en otro → rechazado.
9. Períodos **contiguos** sin solape (termina el 31/10, empieza el 01/11) → **aceptados**.
10. Dos altas **simultáneas** que solaparían: una gana, la otra falla por la restricción de exclusión.
11. La **misma** 2026-11 en dos empresas distintas → aceptada en ambas.

**Inexistente y cerrado**

12. Contabilizar con fecha **sin período** → 422 `period_not_found`, y **no** se inserta nada.
13. Contabilizar en período **cerrado** → 422 `period_closed`.
14. Los dos códigos son **distintos** en la respuesta `ProblemDetails`, no un error genérico.
15. Contabilizar en período **abierto** → correcto (evita que la regla rechace todo).

**Aislamiento y permisos**

16. La empresa B no ve ni usa los períodos de A; sin contexto de empresa no se lee ninguna fila
    (patrón de `AccountingRlsTests`).
17. Cerrar un período de otra empresa se rechaza aunque se envíe su `id`.
18. `accounting.entries.read` **no** autoriza crear, cerrar ni reabrir; sin sesión se rechaza.
18-bis. `accounting.periods.close` autoriza **tanto** cerrar como reabrir, sin un segundo permiso.

**Reintento tras cerrar**

19. Confirmar un documento en período abierto, **cerrar** el período y **reintentar** con la misma clave →
    devuelve el **mismo** `JournalEntryId`, **no** da `period_closed` y no crea un segundo asiento.
20. Tras ese cierre, un documento **nuevo** con fecha del período cerrado **sí** da 422.
21. Reintento con la misma clave y **contenido distinto** en período cerrado → `posting_idempotency_conflict`
    (409), no `period_closed`: el reintento se resuelve antes (§4.4).

**Carrera contabilización/cierre**

22. Contabilización y cierre **simultáneos** sobre el mismo período: al terminar, o el asiento existe y el
    período quedó cerrado **después**, o el asiento fue rechazado con `period_closed`. **Nunca** un asiento
    nuevo dentro de un período ya cerrado. Patrón de `Reintentos_simultaneos_con_la_misma_clave_dejan_un_solo_asiento`.
23. Varias contabilizaciones concurrentes en el mismo período abierto **no se bloquean** entre sí ni fallan.

**Auditoría y conservación**

24. Cerrar registra `ClosedAtUtc` y `ClosedBy`; reabrir registra `ReopenedAtUtc`, `ReopenedBy` y el motivo.
25. Reabrir **sin motivo** se rechaza.
26. Cerrar y reabrir **no cambia ni una fila** de `journal_entries` ni de `journal_entry_lines`: se compara el
    contenido completo antes y después.
27. El libro diario de un período cerrado devuelve **los mismos** asientos, líneas y `AccountCode` que antes
    del cierre.

## 7. Decisiones pendientes, con recomendación

| # | Decisión | Opciones | **Recomiendo** | Razón |
|---|---|---|---|---|
| **D-1** ✅ **decidida** | Duración del período | Mensual · quincenal · semestral · anual · libre | **Mensual** — **confirmado por Noe** («Sí, mensuales y con historial») e implementado | Un período corto acota el daño de un error y coincide con el corte con que ya se revisan cifras. **No se deriva del IVA:** el SRI contempla declaraciones mensuales **y semestrales**, así que no hay un ciclo único del que deducirlo. La tabla guarda rangos libres, así que cambiarlo después no toca el contrato. |
| **D-2** ✅ **implementada** | Cómo se impide la superposición | `EXCLUDE USING gist` + `btree_gist` · comprobación transaccional con `SERIALIZABLE` y reintentos | **`EXCLUDE USING gist`**, con la extensión habilitada en cada base | `btree_gist` es *trusted* en PostgreSQL 17: un usuario no superusuario con `CREATE` sobre la base puede instalarla. **Comprobado en Docker local:** el rol `erp_migrator`, dueño de la base, la crea sin ser superusuario, y una prueba lee `pg_extension` para confirmarlo (§9.4). **Neon y las bases compartidas siguen sin verificar.** Si el proveedor impide habilitarla, validar la alternativa transaccional. |
| **D-3** | Qué pasa con las empresas sin períodos al activar la regla | Activar y que falle · sembrar antes · presumir abierto | **Sembrar antes de activar**, con «generar doce meses» en la pantalla | Presumir abierto contradice el contrato. Activar sin sembrar deja a las empresas sin poder facturar. |
| **D-4** ✅ **decidida** | Alcance de la auditoría de cierres | Última transición en la fila · tabla de eventos | **Tabla de eventos** — **confirmado por Noe** («con historial») e implementado | Es la opción auditable y se decidió antes de la migración. `accounting_period_events` guarda una fila por transición y se escribe en la misma transacción que la transición (§3.2, §9.1). |
| **D-5** | Qué hace un cierre con operaciones en vuelo, y cuánto espera | Esperar sin límite · **esperar con `lock_timeout`** · fallar ya (`NOWAIT`) | **Esperar con plazo limitado y cancelable**, propongo `lock_timeout = 5s` y `period_close_busy` (409) | La duración de la espera **no es predecible**: depende de las transacciones que tengan la fila, y una transacción colgada la retendría indefinidamente. `NOWAIT` falla ante cualquier contabilización simultánea. El plazo exacto es lo que conviene acordar. Al agotarse, el período sigue **abierto** y el reintento es seguro. |
| **D-6** | ¿Hace falta un permiso nuevo para períodos? | Reutilizar `accounting.periods.close` para crear/cerrar/reabrir · añadir `accounting.periods.manage` | **Reutilizar el existente**, con motivo obligatorio al reabrir y auditoría | `accounting.periods.close` **ya existe** y su descripción declarada ya es «Cerrar y reabrir períodos contables», así que reabrir no necesita nada nuevo. Para **crear** el nombre queda algo estrecho frente a su alcance: ésa es la única parte a confirmar. Un permiso más que siempre se asigna junto al primero sólo añade configuración ambigua. |
| **D-7** | ¿Cierre contable definitivo en #36? | Incluirlo · dejarlo fuera | **Dejarlo fuera** | Arrastra asientos de cierre de resultados y traspaso a patrimonio: es un proceso completo que no está en los criterios de aceptación de #36. |

## 9. Estado de la implementación (PR A integrado + PR B en `feature/accounting-completar-36`)

> **Implementado ahora:** `IAccountingPeriodService` en `ERP.Modules.Accounting.Contracts`, validación
> obligatoria en `AccountingPostingService` (`period_not_found` y `period_closed`, 422), reintentos
> resueltos antes del período, bloqueo compartido `FOR SHARE` con `.AsNoTracking()`, cierre coordinado con
> `FOR UPDATE` + `set_config('lock_timeout', ...)` (5 s por defecto → `period_close_busy`, 409) y
> cancelable vía `CancellationToken`, siembra explícita del año en curso en `DevelopmentSeeder`, mensajes
> actualizados en la pantalla «Períodos contables» y pruebas de integración incluyendo rollback completo en
> `SalesApiTests` y `PurchasesApiTests`.
>
> **Pendiente fuera de este bloque:** asientos manuales y balance de comprobación (segundo bloque de #36),
> consumo de `IPostingAccountMap` en Ventas y Compras, y reversos (#34).

### 9.1 Piezas entregadas

| Pieza | Archivo |
|---|---|
| Contrato público de períodos (`IAccountingPeriodService`, `AccountingPeriodInfo`, `AccountingPeriodStatus`) | `ERP.Modules.Accounting.Contracts/IAccountingPeriodService.cs` |
| Dominio del período (rango inclusivo, `ForMonth`, `Close`, `Reopen`) | `Models/AccountingPeriod.cs` |
| Historial auditable | `Models/AccountingPeriodEvent.cs` |
| Modelo y restricciones | `Data/AccountingDbContext.cs` |
| Migración con RLS, grants, FK compuesta y exclusión | `Data/Migrations/20261129001052_AccountingPeriods.cs` |
| Servicio (catálogo, generación anual, transiciones + historial, `RequireOpenForPostingAsync` con `FOR SHARE`, cierre con `lock_timeout` cancelable) | `Services/AccountingPeriodService.cs` |
| Validación en contabilización (reintentos primero, luego `RequireOpenForPostingAsync`) | `Services/AccountingPostingService.cs` |
| DTOs y validadores | `Dtos/AccountingPeriodDtos.cs`, `Validators/AccountingPeriodValidators.cs` |
| API | `Controllers/AccountingPeriodsController.cs` |
| Pantalla Avalonia | `Modules/Accounting/PeriodsApi.cs`, `ViewModels/PeriodsViewModel.cs`, `Views/PeriodsView.axaml` |
| Registro mínimo de la pantalla | `Shell/PageFactory.cs`, `Shell/ShellViewModel.cs`, `ViewLocator.cs` |
| Siembra explícita del año en curso en desarrollo | `ERP.DbMigrator/DevelopmentSeeder.cs` |

### 9.2 API

| Endpoint | Permiso | Notas |
|---|---|---|
| `GET /api/v1/accounting/periods` | `accounting.entries.read` | Paginado (contrato CRUD v1), del más reciente al más antiguo |
| `GET /api/v1/accounting/periods/{id}` | `accounting.entries.read` | 404 si no es de la empresa activa |
| `GET /api/v1/accounting/periods/{id}/history` | `accounting.entries.read` | Historial del más antiguo al más reciente |
| `POST /api/v1/accounting/periods` | `accounting.periods.close` | Cuerpo `{ year, month }`; el servidor calcula el mes natural |
| `POST /api/v1/accounting/periods/generate-year` | `accounting.periods.close` | Doce meses del año, sin resultados parciales |
| `POST /api/v1/accounting/periods/{id}/close` | `accounting.periods.close` | Motivo **opcional** |
| `POST /api/v1/accounting/periods/{id}/reopen` | `accounting.periods.close` | Motivo **obligatorio** |

Códigos de error estables: `period_month_invalid`, `period_name_invalid`, `period_range_invalid`,
`period_reason_required`, `period_reason_invalid` (422); `period_overlaps_existing`, `period_name_duplicated`,
`period_already_closed`, `period_already_open` (409); período de otra empresa o inexistente, 404.

**Reutilización de permisos, sin códigos nuevos (D-6).** Consultar usa `accounting.entries.read`, el mismo
permiso del libro diario; administrar usa `accounting.periods.close`, que ya estaba declarado. **El rol
«Consulta» no incluye hoy `accounting.entries.read`**, así que no verá esta pantalla: concederlo es una decisión
del equipo y **no se ha modificado automáticamente**. Las pruebas de integración lo conceden sólo en la base de
pruebas para comprobar la reutilización.

### 9.3 Generación anual: qué ocurre con un año a medias

- Un mes que **ya existe** se deja **intacto**: no se sobrescribe, no se renombra y **no se reabre** si estaba
  cerrado. La respuesta informa `created` y `skipped`, y devuelve los doce meses.
- Si algún mes **choca** con un período de otro rango (por ejemplo uno que cruza dos meses), la operación
  responde 409 `period_overlaps_existing` y **no se crea ninguno**: toda la generación va en una sola
  transacción, así que no queda un año a medias. Probado con un período sembrado del 15/03 al 20/04.
- La generación y el alta toman un **bloqueo por empresa** (`pg_advisory_xact_lock`) que se libera al terminar
  la transacción, y aun así la garantía final es la restricción de exclusión: dos altas simultáneas del mismo
  mes dejan **un** período y **un** evento de creación.

### 9.4 `btree_gist` comprobada de verdad con el rol migrator

La migración ejecuta `CREATE EXTENSION IF NOT EXISTS btree_gist` **antes** de crear la tabla, porque el
`EXCLUDE USING gist` compara `tenant_id` por igualdad y el operador `=` de `uuid` sólo está disponible en gist a
través de esa extensión. En Docker local el rol `erp_migrator` es **dueño** de la base de pruebas, de modo que
la crea sin ser superusuario; una prueba de integración lo verifica leyendo `pg_extension` y
`pg_constraint`, además de que RLS quede **habilitada y forzada** en ambas tablas.

**No se ha verificado en Neon ni en ninguna base compartida** (esta entrega no las toca). Si el proveedor
impidiera habilitar la extensión, habría que volver a **D-2** y usar la alternativa transaccional.

### 9.5 Carga previa de períodos antes de desplegar y comportamiento de concurrencia

- **Carga explícita por empresa antes de desplegar (D-3):** al activar la validación, toda empresa sin
  períodos cargados recibirá 422 `period_not_found`. Nunca se crean períodos automáticamente al contabilizar
  ni se presume abierto un mes ausente. Procedimiento de despliegue por empresa activa:
  1. Para empresas de desarrollo/pruebas locales, `ERP.DbMigrator -- migrate seed-dev` ya siembra de forma
     idempotente los doce meses del año en curso para `Comercial Andina Demo S.A.` y `Servicios Pacífico Demo`.
  2. En entornos compartidos (`development` / `production`), antes o inmediatamente al desplegar, el usuario
     con `accounting.periods.close` de **cada** empresa activa abre la pantalla **Períodos contables** y
     pulsa **«Generar los 12 meses»** para el año operativo (o llama a
     `POST /api/v1/accounting/periods/generate-year` con `{ "year": 2026 }`, encabezado `X-Tenant-Id` de esa
     empresa). La operación es idempotente: conserva cerrados o existentes sin sobrescribirlos y crea solo
     los meses faltantes.
- **Espera acotada y cancelable al cerrar:** `AccountingPeriodService.TransitionAsync` fija
  `set_config('lock_timeout', '<ms>ms', true)` (5 000 ms por defecto, configurable mediante
  `Accounting:PeriodCloseLockTimeoutMs` entre 50 y 60 000 ms) antes de tomar `pg_advisory_xact_lock` y
  `SELECT ... FOR UPDATE`, y propaga el `CancellationToken` de la solicitud hasta los comandos Npgsql/EF.
  - Si hay contabilizaciones en curso reteniendo `FOR SHARE` que terminan dentro del plazo, el cierre espera
    y cierra al terminar ellas.
  - Si el plazo vence (`55P03`), PostgreSQL aborta solo la transacción de cierre y el servicio responde
    **409 `period_close_busy`**: el período queda `Open` sin historial de cierre y las contabilizaciones en
    curso **no** se interrumpen.
  - Si el cliente cancela la petición, la espera se aborta con `OperationCanceledException` y el período
    permanece `Open`.
- **Integración con #35 y `ChangeTracker`:** `RequireOpenForPostingAsync` exige una transacción activa del
  `DbContext` o un `SharedTenantTransactionContext` activo (lanza `InvalidOperationException` si se invoca
  fuera de transacción, mientras `FindByDateAsync` sigue disponible para lecturas independientes) y ejecuta
  `SELECT ... FOR SHARE` con `.AsNoTracking()` dentro de esa misma conexión y transacción; nunca reutiliza
  entidades cacheadas en el `ChangeTracker`. Los casos 12 a 15, 19 a 23, 26 y 27 de §6 y el rollback conjunto
  de Ventas y Compras quedan cubiertos por pruebas de integración en `AccountingPeriodApiTests`,
  `SalesApiTests` y `PurchasesApiTests`.

## 8. Referencias

- docs/contratos-modulos.md — catálogo de errores (`period_closed`, 422) y «Fallos y transacción del documento completo».
- docs/modulos/acc04-diseno.md — configuración de cuentas por empresa; §4.4 conservación de códigos y §4.5 orden del reintento.
- docs/modulos/acc03-integracion-ventas.md — por qué `period_closed` está declarado y no se evalúa.
- `src/Backend/ERP.Modules.Accounting/Models/JournalEntry.cs` — `Post(nowUtc, isPeriodOpen)`, guarda ya existente.
- docs/contribucion-git.md — §Migraciones y §Archivos compartidos.
