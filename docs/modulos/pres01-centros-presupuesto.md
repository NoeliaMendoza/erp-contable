# PRES-01: centros de costos y presupuesto (#66)

Responsable: Joel (`joel1251`). Rama: `feature/accounting-centros-presupuesto`.
Base: #36, #55 y #40 integradas. Esta entrega no incluye producción (#71).

## Centros e histórico

Cada empresa administra su catálogo de centros: código normalizado único, nombre, estado y auditoría
de creación/actualización (fecha UTC y usuario cuando está disponible). La baja es lógica.
Las claves foráneas compuestas con `tenant_id` impiden enlazar un centro de otra empresa, tanto en
presupuestos como en líneas del diario. No hay endpoints de borrado físico.

`PostingLine.CostCenterId` y el campo equivalente del asiento manual son opcionales. Una solicitud
antigua que no envíe centro conserva su comportamiento y queda como **Sin centro**. No se reescriben
asientos anteriores ni se completan centros por inferencia.

Solo las cuentas de movimiento `Income` y `Expense` admiten centro en operaciones nuevas. Los
activos (incluidos caja/bancos e inventario), pasivos (incluido IVA), patrimonio y los asientos cuyo
origen es `inventory` quedan sin centro. El servidor valida empresa, estado y tipo de cuenta.
Desactivar un centro impide asignaciones nuevas, pero no oculta el histórico. Los reversos y las
devoluciones conservan el centro de cada línea original, aunque esté desactivado.

El centro integra la comparación de contenido idempotente: repetir la misma operación conserva
el asiento; cambiar el centro usando la misma clave devuelve conflicto. Un reintento idéntico se
resuelve antes de comprobar el estado actual del centro o período.

## Presupuestos

El presupuesto anual se registra en importes mensuales por `(empresa, año, mes, cuenta, centro)`.
El centro puede ser nulo para planificar **Sin centro**. Dos índices únicos parciales evitan
duplicados tanto con centro como sin él. Guardar la misma combinación actualiza su importe;
las dimensiones no se trasladan silenciosamente a otro mes o cuenta.

Los años coinciden con el calendario existente (2000–2100). Se requiere un período abierto para
todo el mes. Solo se utilizan cuentas activas de movimiento de ingresos o costos/gastos y centros
activos de la misma empresa. Los importes admiten hasta 16 enteros y dos decimales, sin redondeo.
Se permiten importes negativos para representar presupuestos correctores, con la misma convención
de signos que la ejecución. Cero conserva el registro y su auditoría.

### Política de edición confirmada por Joel

Se adopta la regla conservadora: **no se puede crear o modificar ningún importe de un mes cerrado
o que ya tenga cualquier asiento contabilizado en la empresa**, aunque la ejecución corresponda
a otra cuenta/centro o sus reversos hayan dejado saldo neto cero. No basta con buscar un saldo
distinto de cero: se comprueba la existencia de ejecución. Se deja esta política explícita para
revisión de Noe en el PR. No se habilitan excepciones ni autorizaciones implícitas.

No se crean períodos automáticamente. La falta de calendario se comunica mediante la validación
ya existente; debe prepararse desde Períodos contables antes de registrar el presupuesto.

## Ejecución, signos y conciliación

La ejecución lee exclusivamente líneas contabilizadas del diario, incluidos manuales, documentos,
ajustes y reversos. Se agrupa por cuenta exacta, mes y centro, sin sumar otra vez cuentas padre.
Las cuentas y centros desactivados con histórico siguen presentes.

- Ingresos: `real = haber - debe`.
- Costos/gastos: `real = debe - haber`.
- Variación por fila: `real - presupuesto`.
- Favorable: ingresos reales mayores o iguales al presupuesto; gastos reales menores o iguales.
- Resultado: ingresos menos costos/gastos. Se muestran ambos grupos separados antes del neto.

Las cuentas correctoras conservan su signo; no se aplican valores absolutos. Los meses sin
movimientos conservan su presupuesto y ejecución cero; el resumen anual contiene los doce meses.
Los filtros admiten año, mes, cuenta, centro específico y **Sin centro**. La conciliación global
se informa antes de los filtros de cuenta/centro y distingue asignado y no asignado:

`todas las cuentas/centros = con centro + sin centro`, por separado para ingresos y gastos,
tanto en presupuesto como en real. Filtrar una cuenta no cambia el significado del total global.

`IBudgetExecutionService` publica el informe para Reportes sin acceder a sus tablas ni modificar
el dashboard de Andy. La consulta utiliza una sola sentencia SQL (planes + movimientos + catálogo)
para conservar una instantánea coherente también dentro de transacciones compartidas.

## Concurrencia y transacciones

La comprobación de ejecución se protege con bloqueos transaccionales PostgreSQL por empresa/mes.
Las contabilizaciones nuevas toman un bloqueo compartido, compatible entre ellas. La escritura
de presupuestos toma el mismo bloqueo exclusivo. Ambos caminos bloquean primero el período y
después el mes, conservando el orden. Si hay un asiento en vuelo, el presupuesto espera y rechaza
la modificación al ver su ejecución confirmada. Si el presupuesto entra primero, el asiento espera
y ambos confirman en orden. Los bloqueos se mantienen hasta el commit/rollback raíz.

La escritura de presupuesto exige READ COMMITTED (el aislamiento predeterminado de la API), para
leer los commits confirmados después de la espera. Si un llamador intenta escribir desde una
instantánea REPEATABLE READ antigua se rechaza explícitamente, evitando validar sobre datos obsoletos.

Los centros y las cuentas utilizados se leen bajo bloqueo compartido para impedir su desactivación
durante una asignación nueva. La transacción local o compartida existente se conserva; ningún
contrato contable confirma por su cuenta un caso de uso de otro módulo.

## API y permisos

Empresa y actor proceden de la sesión del servidor.

| Operación | Ruta | Permiso |
| --- | --- | --- |
| Listado, búsqueda y detalle de centros | `GET /api/v1/accounting/cost-centers[/{id}]` | `accounting.cost-centers.read` |
| Crear/editar centro | `POST /api/v1/accounting/cost-centers`, `PUT /{id}` | `accounting.cost-centers.write` |
| Activar/desactivar | `PATCH /api/v1/accounting/cost-centers/{id}/status` | `accounting.cost-centers.write` |
| Cuentas elegibles y centros activos para presupuestos | `GET /api/v1/accounting/budgets/options` | `accounting.budgets.read` |
| Informe de ejecución | `GET /api/v1/accounting/budgets?year=&month=&accountId=&costCenterId=&withoutCenter=` | `accounting.budgets.read` |
| Guardar importe mensual | `PUT /api/v1/accounting/budgets` | `accounting.budgets.write` |

Las lecturas incluyen los datos necesarios para su función sin exigir además lectura del plan
de cuentas. El formulario manual solo ofrece el selector de centros a quien puede leerlos;
el endpoint de contabilización sigue validando toda asignación recibida.

La migración no amplía los permisos de los roles existentes. Después de integrar, Noe debe
asignar los permisos nuevos a los roles autorizados desde la administración de roles y recargar
la sesión para actualizar el menú. En **Docker con datos ficticios**, el comando de desarrollo
`dotnet run --project src/Backend/ERP.DbMigrator -- migrate seed-dev` también sincroniza los
permisos del rol de demostración Administrador; no se utiliza esa semilla en entornos reales.

## Migración y alcance compartido

Una migración propia de Accounting crea `cost_centers` y `budget_lines`, añade `cost_center_id`
nullable al diario e instala RLS forzada, grants y claves compuestas. No concede UPDATE/DELETE
sobre los asientos y conserva los datos históricos. Se valida en PostgreSQL efímero de Docker;
la integración en Neon corresponde a Noe según la guía del repositorio.

Los cambios compartidos del escritorio se limitan a PageFactory, ShellViewModel y ViewLocator.
No se modifican servicios de Ventas, Compras, Inventario, ni el módulo Reporting. Los consumidores
actuales pueden seguir enviando solicitudes sin centro.

### Aplicación y reversión del esquema

La migración es `20261203103121_AccountingCostCentersBudgets`; parte de
`20261129001052_AccountingPeriods`. Con la conexión del rol migrador configurada según
el [README](../../README.md), se aplica en Docker local mediante:

```sh
dotnet run --project src/Backend/ERP.DbMigrator -- migrate
```

Antes de aplicarla se puede revisar solo su SQL, sin conectar ni modificar la base:

```sh
dotnet ef migrations script 20261129001052_AccountingPeriods 20261203103121_AccountingCostCentersBudgets --project src/Backend/ERP.Modules.Accounting --startup-project src/Backend/ERP.DbMigrator --context AccountingDbContext
```

Una reversión elimina presupuestos, centros y sus asignaciones en las líneas del diario;
**requiere respaldo y coordinación de Noe** si ya hay datos. No se ejecuta automáticamente.
En una base local descartable, con la aplicación detenida y la conexión migradora configurada,
el destino anterior es:

```sh
dotnet ef database update 20261129001052_AccountingPeriods --project src/Backend/ERP.Modules.Accounting --startup-project src/Backend/ERP.DbMigrator --context AccountingDbContext
```
