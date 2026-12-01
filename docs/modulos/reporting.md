# Módulo Reporting — REP-01 y REP-02

Responsable: **Andy** · Rama: `feature/reporting-reportes`

## Pantalla registrada

`ReportingDashboardView` se registra mediante `PageFactory.ReportingDashboard`, `ViewLocator` y la entrada de menú del shell. Solo aparece para la empresa activa cuando el módulo `reporting` está habilitado y el usuario tiene permiso de lectura del dashboard.

## Consultas consumidas

Reporting no accede a tablas de otros módulos. Usa los clientes REST propietarios:

| Consulta | Propietario | Permiso | Uso en pantalla |
|---|---|---|---|
| `GET /api/v1/sales/report?from=&to=&page=&pageSize=` | Ventas | `sales.invoices.read` | Total y ventas confirmadas por periodo |
| `GET /api/v1/stock?...&belowMinimum=true` | Inventario | `inventory.kardex.read` | Existencias bajo el mínimo |
| `GET /api/v1/journal-entries?from=&to=&page=&pageSize=` | Contabilidad (ACC-03) | `accounting.entries.read` | Libro diario y líneas contables |

Los totales, el estado confirmado, el cálculo de mínimo y la paginación se resuelven en el servidor. El escritorio solo presenta los DTO recibidos y formatea USD/fechas para Ecuador.

## Reportes y exportación (REP-02)

- El periodo seleccionado se aplica a ventas y al libro diario con `DateOnly`; las fechas visibles usan `dd/MM/yyyy` y los importes `USD` con dos decimales usando `es-EC`.
- El stock bajo mínimo se consulta con el cálculo del servidor y se recupera por páginas.
- El libro mayor se agrupa por cuenta a partir de las líneas del diario; no modifica ni recalcula documentos de Ventas, Inventario o Contabilidad.
- **Exportar Excel** crea un `.xlsx` con ventas, existencias, libro diario y mayor. La consulta de exportación recorre las páginas del servidor para no limitar el archivo a la página visible.
- Al cambiar de empresa se construye un nuevo `ShellViewModel` y cada carga limpia las colecciones antes de consultar; no se reutilizan datos de la empresa anterior.

ACC-03 (#17) debe estar fusionado para que el diario y el mayor estén disponibles. Mientras su endpoint no exista, Reporting conserva las ventas/existencias y muestra un mensaje de dependencia pendiente, sin bloquear la pantalla.

## Estados de la pantalla

- Carga y error recuperable: `FeedbackBar` con reintento.
- Periodo vacío o sin ventas: `EmptyState` y paginación del resultado del servidor.
- Sin alertas de stock: `EmptyState`.
- Cambio de empresa: cada carga reemplaza las colecciones; no se reutilizan datos de la empresa anterior.

## Pruebas

`tests/ERP.UnitTests/Frontend/ReportingFrontendTests.cs` comprueba la serialización del rango, la carga de ventas/stock desde la API simulada y la paginación. Las pruebas de Reporting también cubren el agrupado del mayor y la estructura XLSX exportada.
