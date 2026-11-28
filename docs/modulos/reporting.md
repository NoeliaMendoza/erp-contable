# Módulo Reporting — resumen REP-01

Responsable: **Andy** · Rama: `feature/reporting-inicio`

## Pantalla registrada

`ReportingDashboardView` se registra mediante `PageFactory.ReportingDashboard`, `ViewLocator` y la entrada de menú del shell. Solo aparece para la empresa activa cuando el módulo `reporting` está habilitado y el usuario tiene permiso de lectura del dashboard.

## Consultas consumidas

Reporting no accede a tablas de otros módulos. Usa los clientes REST propietarios:

| Consulta | Propietario | Permiso | Uso en pantalla |
|---|---|---|---|
| `GET /api/v1/sales/report?from=&to=&page=&pageSize=` | Ventas | `sales.invoices.read` | Total y ventas confirmadas por periodo |
| `GET /api/v1/stock?...&belowMinimum=true` | Inventario | `inventory.kardex.read` | Existencias bajo el mínimo |

Los totales, el estado confirmado, el cálculo de mínimo y la paginación se resuelven en el servidor. El escritorio solo presenta los DTO recibidos y formatea USD/fechas para Ecuador.

## Estados de la pantalla

- Carga y error recuperable: `FeedbackBar` con reintento.
- Periodo vacío o sin ventas: `EmptyState` y paginación del resultado del servidor.
- Sin alertas de stock: `EmptyState`.
- Cambio de empresa: cada carga reemplaza las colecciones; no se reutilizan datos de la empresa anterior.

## Pruebas

`tests/ERP.UnitTests/Frontend/ReportingFrontendTests.cs` comprueba la serialización del rango, la carga de ventas y stock desde la API simulada y la paginación.
