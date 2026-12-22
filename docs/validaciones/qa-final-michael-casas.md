# QA final — Ferretería La Concordia

Resultados de la ejecución local de desarrollo. Fecha según el equipo local 22 de diciembre de 2026. Empresa seleccionada mediante su identificador de inquilino. Los datos de las contrapartes son datos de práctica con identificadores de formato y dígito verificador válidos, sin verificación de identidad ante el SRI.

## Verificación por API

| Área | Resultado observado |
| --- | --- |
| Configuración | Razón social y RUC configurados, 2 sucursales y usuario con rol Consulta. Una petición de escritura con ese rol devolvió HTTP 403. |
| Contabilidad | Plan y cuentas por operación disponibles, 2 centros de costos, asiento de apertura de USD 20.000 y presupuesto anual. |
| Inventario | 12 productos, 3 bodegas y kit eléctrico con 2 componentes. Lista mayorista con cemento de 50 kg, mínimo 10 SAC y USD 8,90 por saco. |
| Compras y tesorería | 3 proveedores, 5 compras confirmadas, pagos registrados y 4 movimientos bancarios conciliados. Diferencia bancaria USD 0. |
| Ventas y cartera | 6 clientes, 13 ventas, 6 a crédito y 7 al contado. Cobro registrado. |
| Pedidos | 2 pedidos vinculados a proformas, con 2 y 3 entregas respectivamente. |
| Emisión SRI | 2 comprobantes en estado `SimulatedAuthorized`, con XML disponible. No se transmitieron comprobantes reales. |
| Nómina | 2 empleados y rol mensual contabilizado. |
| Balance de comprobación | Debe y haber del período USD 24.337,78. Conciliado. |
| Estado de resultados | Ingresos USD 514,60, gastos USD 1.762,25 y resultado USD -1.247,65. |
| Situación financiera | Diferencia USD 0. |
| Resumen de ventas | 13 ventas, base USD 514,60, IVA USD 77,18 y total USD 591,78. |

## Reproducción local

Con Docker, migraciones y API de desarrollo en ejecución, desde la raíz del proyecto y PowerShell 7

```powershell
pwsh -File .\scripts\qa-ferreteria-local.ps1
```

El script comprueba el nombre de la empresa y reutiliza registros existentes. Su primera ejecución puede registrar una cuenta adicional mediante el flujo normal de registro, que crea su propia empresa. La contraseña aleatoria de esa cuenta se guarda en los User Secrets de `ERP.DbMigrator` con la clave `Qa:ConsultaPassword`.

## Revisión visual pendiente

Iniciar sesión en Orvix con la cuenta de Michael, seleccionar Ferretería La Concordia y revisar Pedidos, Emisión electrónica SRI, Cartera, Lista de precios y los reportes. La revisión anterior se realizó por API. Las capturas deben tomarse después del inicio de sesión y sin mostrar credenciales. La emisión fue simulada y no acredita autorización real del SRI.
