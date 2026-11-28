# Módulo Reporting (escritorio)

El dashboard REP-01/REP-02 muestra ventas confirmadas, existencias bajo mínimo, libro diario y libro mayor de la empresa activa. Las consultas llegan desde los módulos propietarios mediante sus contratos HTTP; el escritorio solo presenta, pagina y exporta los resultados.

1. Crear ViewModels heredando de `ViewModelBase` (ERP.Frontend.Shared.Mvvm).
2. Registrar el par VM → Vista en `ViewLocator.cs` y la página en `Shell/PageFactory.cs`.
3. Consumir solo la API REST mediante clientes de módulo (`SalesApi`, `InventoryApi` y `JournalReportApi`) sobre `ErpApiClient` (ERP.Frontend.Shared).
4. Ocultar acciones según permisos es solo UX: la API valida todo.

Endpoints usados por el dashboard:

- `GET /api/v1/sales/report?from=&to=&page=&pageSize=` para el total y las ventas confirmadas del periodo.
- `GET /api/v1/stock?...&belowMinimum=true` para los productos bajo su mínimo.
- `GET /api/v1/journal-entries?from=&to=&page=&pageSize=` para el libro diario de la empresa activa, publicado por ACC-03.

El libro mayor agrupa las líneas recibidas del libro diario por código de cuenta. El filtro y la paginación del diario se resuelven en el servidor; el cliente recorre las páginas para preparar el mayor y el libro Excel.

El botón **Exportar Excel** genera un `.xlsx` sin dependencias externas y contiene ventas, existencias, diario y mayor del periodo seleccionado. La exportación recupera todas las páginas permitidas por los endpoints, sin cambiar la empresa activa ni recalcular reglas de negocio.

Ver `docs/contratos-modulos.md` y `docs/guia-estilo.md`.
