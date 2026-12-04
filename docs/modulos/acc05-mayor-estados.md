# Contabilidad: ACC-05 — Libro mayor y estados financieros

Responsable: Joel (`joel1251`). Issue [#55](https://github.com/NoeliaMendoza/erp-contable/issues/55).
Rama de trabajo: `feature/accounting-mayor-estados`. Revisión prevista: Noe / Codex.

> **Base de integración:** el PR `#80` (asientos manuales y `ITrialBalanceService` / `TrialBalanceService`) ya quedó integrado; `#55` parte de esa base en `feature/accounting-mayor-estados` sin añadir migraciones ni modificar tablas existentes.

## 1. Alcance implementado (solo consulta)

- **Libro mayor** (`IGeneralLedgerService`, `GET /api/v1/accounting/ledger`, pantalla «Libro mayor»)
- **Estado de resultados** (`IFinancialStatementsService.GetIncomeStatementAsync`, `GET /api/v1/accounting/statements/income-statement`, pantalla «Estado de resultados»)
- **Estado de situación financiera** (`IFinancialStatementsService.GetBalanceSheetAsync`, `GET /api/v1/accounting/statements/balance-sheet`, pantalla «Situación financiera»)
- **Navegación / trazabilidad en el escritorio:**
  - Desde «Balance de comprobación», «Estado de resultados» y «Situación financiera» -> botón **Ver mayor** (abre «Libro mayor» filtrado en cuenta y período).
  - Desde «Situación financiera» -> **Ver estado de resultados** del ejercicio corriente.
  - Desde «Libro mayor» -> **Ver asiento** (`GET /api/v1/journal-entries/{id}`) y **Consultar origen** (`GET /api/v1/sales/{id}`, `GET /api/v1/purchases/{id}` o asiento original en `accounting/reversal` / `partial-reversal`), respetando permisos del usuario.
- **Fuera de alcance:** no se generan asientos automáticos de cierre, no se modifican períodos ni saldos comerciales, no se tocan `#66` o `#71` y no se alteran los reportes ni el cálculo existente de Andy en Reporting (`LedgerReportCalculator`, `ReportingDashboardViewModel`).

---

## 2. Reglas contables para revisión de Noe

### 2.1 Libro mayor (`GeneralLedgerService`)

1. **Origen de movimientos:** lee exclusivamente líneas contabilizadas (`e.Status != JournalEntryStatus.Draft`) de `accounting.journal_entry_lines` unidas a `accounting.journal_entries` para la empresa activa (RLS). Incluye asientos automáticos, manuales, ajustes de inventario, devoluciones parciales y reversos totales o parciales (#78).
2. **Sin doble conteo jerárquico:** cada línea referencia por FK `(tenant_id, account_id)` a su cuenta exacta. Consultar una cuenta padre de agrupación no vuelve a sumar líneas de sus cuentas hijas.
3. **Cuentas inactivas con histórico:** no se filtran por `IsActive`; si una cuenta fue desactivada tras registrar operaciones, conserva sus movimientos y saldos.
4. **Saldo anterior (`Opening`):** suma de movimientos con `accounting_date < From`. Expresado según naturaleza de la cuenta (`NormalBalance`):
   - `Debit`: `OpeningBalance = OpeningDebit - OpeningCredit`
   - `Credit`: `OpeningBalance = OpeningCredit - OpeningDebit`
5. **Orden determinista y saldo acumulado paginado:** en `[From, To]` las líneas se ordenan por `(accounting_date, posted_at_utc, journal_entry_id, line_number)`. El saldo acumulado (`RunningBalance`) se calcula en PostgreSQL con `SUM(...) OVER (... ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)` antes de aplicar `LIMIT/OFFSET`, por lo que la página `k > 1` continúa exactamente desde el saldo acumulado real de las filas previas.
6. **Instantánea consistente y conciliación:** se ejecuta en una sola consulta SQL y abre `IsolationLevel.RepeatableRead` cuando no existe transacción previa (participando también en transacciones activas o compartidas). Los totales `OpeningDebit`, `PeriodDebit`, `PeriodCredit` y `ClosingBalance` concilian 1:1 con `TrialBalanceService`.

### 2.2 Estado de resultados (`IncomeStatement`)

Se calcula exclusivamente sobre **`ITrialBalanceService.GetAsync(From, To)`** sin mantener cálculos paralelos:

- **Clasificación exclusiva por `AccountKind`:** jamás se clasifican cuentas por nombre ni por código fijo.
- **Ingresos (`AccountKind.Income`):** `Amount = PeriodCredit - PeriodDebit`.
  - Si una cuenta de ingreso tiene naturaleza `Debit` (p. ej. descuentos o devoluciones sobre ventas registradas como cuenta correctora de ingresos), su saldo resulta negativo (`IsContraNature = true`) y reduce `TotalIncome`.
- **Costos y gastos (`AccountKind.Expense`):** `Amount = PeriodDebit - PeriodCredit`.
  - Si una cuenta de gasto tiene naturaleza `Credit` (p. ej. bonificaciones o contra-gastos), resulta negativo (`IsContraNature = true`) y reduce `TotalExpenses`.
- **Resultado del período:** `NetIncome = TotalIncome - TotalExpenses` (`IsProfit` si `> 0`, `IsLoss` si `< 0`).

### 2.3 Estado de situación financiera (`BalanceSheet`)

Se calcula en **una sola llamada** a `ITrialBalanceService.GetAsync(From = 1 de enero del año de AsOfDate, To = AsOfDate)`:

1. **Cuentas de balance (`Closing` acumulado hasta `AsOfDate`):**
   - `Asset`: `Amount = ClosingDebit - ClosingCredit` (cuentas `Asset` con `NormalBalance = Credit`, como depreciación acumulada o deterioro, quedan negativas con `IsContraNature = true` y restan de `TotalAssets`).
   - `Liability`: `Amount = ClosingCredit - ClosingDebit` (contra-pasivos con naturaleza `Debit` restan de `TotalLiabilities`).
   - `Equity`: `Amount = ClosingCredit - ClosingDebit` (`EquityAccountsTotal`; cuentas de patrimonio contabilizadas).
2. **Resultados no cerrados y prevención de doble conteo en Patrimonio:**
   Como este caso de uso no crea asientos automáticos de cierre de ejercicio:
   - **`PriorPeriodsNetResult`** (`accounting_date < 1 de enero`): $\sum_{\text{Income}}(\text{OpeningCredit} - \text{OpeningDebit}) - \sum_{\text{Expense}}(\text{OpeningDebit} - \text{OpeningCredit})$.
   - **`CurrentPeriodNetResult`** (`[1 de enero, AsOfDate]`): $\sum_{\text{Income}}(\text{PeriodCredit} - \text{PeriodDebit}) - \sum_{\text{Expense}}(\text{PeriodDebit} - \text{PeriodCredit})$ (coincide con el Estado de resultados acumulado del año).
   - **`TotalEquity`:** `EquityAccountsTotal + PriorPeriodsNetResult + CurrentPeriodNetResult`.
3. **Por qué no se duplica cuando existe un cierre manual previo:** si el contador registró un asiento de cierre al 31 de diciembre trasladando ingresos/gastos anteriores a una cuenta `Equity` («Resultados acumulados»), las cuentas `Income` y `Expense` anteriores quedan saldadas a cero en `Opening`, por lo que `PriorPeriodsNetResult = 0` y el resultado acumulado figura únicamente dentro de `EquityAccountsTotal`.
4. **Ecuación contable:** al provenir todas las cifras de una misma instantánea del balance de comprobación, se cumple algebraicamente:

   $$\text{TotalAssets} = \text{TotalLiabilities} + \text{TotalEquity} \quad (\text{Difference} = 0)$$

### 2.4 Ejemplos numéricos verificados en pruebas

| Caso | Datos | Resultado verificado |
|---|---|---|
| **Naturaleza contraria e inactivas** | Activo `1000`, Depreciación acumulada (`Asset`/`Credit`) `150`, Ventas (`Income`, luego desactivada) `900`, Descuentos (`Income`/`Debit`) `100`, Gasto `300`, Contra-gasto `50`, Capital `300`. | `TotalIncome = 800`, `TotalExpenses = 250`, `NetIncome = 550`; `TotalAssets = 850`, `TotalEquity = 300 + 550 = 850` (`Difference = 0`). |
| **Pérdida sin cierre previo vs. cierre previo** | Año previo: Ingreso `200`, Gasto `350` (`-150`); año actual: Ingreso `100`, Gasto `180` (`-80`); Activo `170`, Pasivo `100`, Capital `300`. | Sin cierre previo: `EquityAccounts = 300`, `PriorPeriods = -150`, `Current = -80`, `TotalEquity = 70`. Con cierre previo a `Equity`: `EquityAccounts = 150`, `PriorPeriods = 0`, `Current = -80`, `TotalEquity = 70` (sin duplicar `-150`). |

---

## 3. Contratos, API, permisos y fechas predeterminadas

- Todos los endpoints reutilizan `accounting.entries.read` (sin permisos nuevos) y fijan empresa y fechas por defecto en hora local de Ecuador (`America/Guayaquil`).
- `GET /api/v1/accounting/ledger?accountId=&from=&to=&page=&pageSize=` (`400` si falta `accountId` o una sola fecha; `404` si la cuenta no existe o es de otra empresa; `422 general_ledger_date_range_invalid` si `from > to`).
- `GET /api/v1/accounting/statements/income-statement?from=&to=` (`400` si solo se envía una fecha; `422 income_statement_date_range_invalid` si `from > to`).
- `GET /api/v1/accounting/statements/balance-sheet?asOf=` (sin `asOf` usa hoy en Ecuador).

---

## 4. Cambios en archivos compartidos (coordinación con Andy)

Únicamente registros mínimos de navegación en el host del escritorio, sin tocar módulos ajenos ni `Reporting`:
- [PageFactory.cs](../../src/Frontend/ERP.Frontend/Shell/PageFactory.cs): alta de `AccountingGeneralLedger`, `AccountingIncomeStatement`, `AccountingBalanceSheet` y del delegado interno `OpenShellPage` para abrir el mayor o estado de resultados al navegar desde los saldos y conservar la pantalla origen al pulsar «Volver».
- [ShellViewModel.cs](../../src/Frontend/ERP.Frontend/Shell/ShellViewModel.cs): asignación de `pages.OpenShellPage = page => Content = page;` y tres entradas de menú (`Libro mayor`, `Estado de resultados`, `Situación financiera`) bajo `accounting` + `accounting.entries.read`.
- [ViewLocator.cs](../../src/Frontend/ERP.Frontend/ViewLocator.cs): registro de las tres nuevas parejas VM -> Vista.
