# Módulo Reporting (escritorio)

El dashboard REP-01 muestra ventas confirmadas y existencias bajo mínimo de la empresa activa. Las consultas llegan desde los módulos propietarios mediante `SalesApi` e `InventoryApi`; el escritorio solo presenta y pagina los resultados.

1. Crear ViewModels heredando de `ViewModelBase` (ERP.Frontend.Shared.Mvvm).
2. Registrar el par VM → Vista en `ViewLocator.cs` y la página en `Shell/PageFactory.cs`.
3. Consumir solo la API REST mediante clientes de módulo (`SalesApi` e `InventoryApi`) sobre `ErpApiClient` (ERP.Frontend.Shared).
4. Ocultar acciones según permisos es solo UX: la API valida todo.

Endpoints usados por el dashboard:

- `GET /api/v1/sales/report?from=&to=&page=&pageSize=` para el total y las ventas confirmadas del periodo.
- `GET /api/v1/stock?...&belowMinimum=true` para los productos bajo su mínimo.

Ver `docs/contratos-modulos.md` y `docs/guia-estilo.md`.
