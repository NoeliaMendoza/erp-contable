# Módulo Sales (escritorio)

# Módulo Ventas

La pantalla confirma ventas de contado y crédito desde `/api/v1/sales/confirm`.

- Valida sesión y permiso `sales.invoices.issue` en el servidor.
- Toma el precio vigente del catálogo; no permite precios enviados desde el escritorio.
- Previene doble envío por estado local e `IdempotencyKey`.
- Muestra borrador/confirmada y referencia técnica en los errores de API.
- El estado electrónico empieza en `NotRequested`. ACUERDO-03 limita esta entrega a simulación;
  no debe mostrarse como autorización del SRI hasta tener una respuesta verificable real.
- Permite preparar varias líneas y revisar cantidad, precio, descuento, IVA y total antes de confirmar.
- Las ventas a crédito requieren vencimiento; el asiento debita Cuentas por cobrar y la venta de contado debita Caja.
- La cartera y antigüedad por cliente se consulta en `/api/v1/sales/customers/{customerId}/statement` con
  `sales.receivables.read`. El saldo refleja documentos de crédito confirmados.
- Historial acepta filtros `customerId` y `status`, además de búsqueda y paginación.

## Clientes (CRUD)

- Pantalla conectada a `/api/v1/customers`.
- Permisos `sales.customers.read` y `sales.customers.write`.
- Tipos: RUC, cédula, pasaporte y consumidor final.
- Validación ecuatoriana mostrada como advertencia; no bloquea el registro.
