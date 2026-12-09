# ACUERDO-03 — nivel de facturación electrónica

**Fecha:** 2026-11-20

**Participantes:** Reyes (seguridad/identidad) y Casas (ventas/comprobantes)
**Nivel acordado para esta entrega:** **Simulación local**

La simulación identifica el recorrido completo del ERP, pero no representa un comprobante autorizado por el SRI.
No se habilita envío a servicios reales ni se declara producción.

## Decisión

| Nivel | Estado |
|---|---|
| Simulación | **Acordado e implementado como alcance documental de esta entrega** |
| Ambiente de pruebas del SRI | Pendiente de certificado, XSD, clave de acceso y endpoints verificados |
| Producción | Bloqueada hasta acreditar pruebas y aprobar habilitación por el titular |

La elección cumple la separación del proyecto:

- Ventas calcula totales y conserva el estado comercial.
- Tributario conserva los contratos de clave de acceso, XML, firma y gateway.
- Reyes controla configuración y secretos de certificados.
- Casas integra el estado de emisión con la venta.
- Ninguna respuesta simulada se presenta como autorización tributaria.

## Qué implementa esta entrega

1. Define formalmente que el nivel inicial es simulación.
2. Conserva el estado interno de comprobantes:
   `Borrador`, `ListoParaEnvio`, `Enviado`, `Recibido`, `Devuelto`,
   `Pendiente`, `Autorizado`, `Rechazado`.
3. Mantiene `ElectronicStatus = NotRequested` hasta que exista una solicitud real o simulada
   registrada por el flujo acordado.
4. Establece que solo una respuesta verificable puede cambiar el estado a `Autorizado`.
5. Identifica como sintéticos los datos de IVA, certificados y claves usados por pruebas.
6. Define que un reintento consultará o reconciliará el resultado antes de reenviar.

No se añade un adaptador real en esta entrega: las interfaces existentes siguen siendo contratos
sin implementaciones que emitan o autoricen comprobantes.

## Requisitos para avanzar al ambiente de pruebas

Antes de conectar el servicio oficial se deben disponer y verificar los siguientes elementos:

| Requisito | Responsabilidad | Criterio de entrada |
|---|---|---|
| Certificado de firma | Reyes | Certificado válido, referencia secreta por tenant, nunca en Git ni logs |
| Esquemas XSD | Casas/Reyes | Versión vigente descargada y su hash/versión registrados |
| Clave de acceso | Casas | Algoritmo oficial de 49 dígitos, módulo 11 verificado y pruebas de vector |
| Recepción de comprobantes | Reyes | WSDL/endpoint real del ambiente de pruebas verificado |
| Autorización de comprobantes | Reyes | WSDL/endpoint real del ambiente de pruebas verificado |
| Credenciales de acceso | Reyes | Configuración fuera del repositorio y por ambiente |
| Casos de respuesta | Casas/Reyes | Recibido, Devuelto, Pendiente, Autorizado y Rechazado probados |

## Qué queda para la siguiente entrega

- Descargar y fijar la ficha técnica vigente usada.
- Implementar el XML de factura contra el XSD confirmado.
- Implementar acceso seguro al certificado PKCS#12.
- Implementar el generador oficial de clave de acceso.
- Crear adaptador para recepción y consulta de autorización del ambiente de pruebas.
- Registrar clave, ambiente, XML firmado, respuestas y correlación en la venta.
- Consultar autorización ante respuestas inciertas; nunca duplicar el envío.
- Ejecutar pruebas reproducibles sin validez tributaria.
- Mantener producción deshabilitada.

## Criterios de aceptación de esta entrega

- Existe una decisión escrita con alcance, responsables y límites.
- Se distingue claramente simulación, pruebas y producción.
- No se promete autorización real ni se usa el PDF/RIDE como sustituto.
- Se declara qué falta para pruebas.
- Se conserva una ruta técnica separada entre cálculo comercial, XML/firma y gateway.
- Los estados visibles se explican sin exponer certificados, claves ni detalles técnicos al usuario.

## Fuentes oficiales consultadas

- Portal SRI, [Facturación Electrónica](https://www.sri.gob.ec/facturacion-electronica).
- Ficha técnica enlazada por el portal: Comprobantes Electrónicos, esquema off-line.

La versión exacta de ficha/XSD y los endpoints concretos deben fijarse en una revisión posterior;
consultar el portal sin completar ese dato no habilita la emisión.

## Adenda FLU-02 — ficha y servicios oficiales consultados

Consulta realizada el **2026-12-08** al portal oficial del SRI. El portal identifica la ficha
off-line **v2.34**, actualizada en julio de 2026. Se consultaron en esa ficha §§4.3, 6.1–6.8 y
7.2–7.4: la firma requerida es XAdES-BES; el documento lista RSA-SHA1 y PKCS#12, y el ambiente
de certificación exige solicitar el alta del emisor y probar XSD, firma y servicios. La ficha
publica estos WSDL de certificación:

- `https://celcer.sri.gob.ec/comprobantes-electronicos-ws/RecepcionComprobantesOffline?wsdl`
- `https://celcer.sri.gob.ec/comprobantes-electronicos-ws/AutorizacionComprobantesOffline?wsdl`

Los métodos son `validarComprobante(xml)` y `autorizacionComprobante(claveAccesoComprobante)`;
los estados documentados de autorización son PPR, AUT y NAT. Un timeout al transmitir no autoriza
a reenviar a ciegas: primero se consulta la clave. En esta rama el destino de certificación está fijo.
La verificación criptográfica de la firma queda bloqueada por defecto hasta configurar un validador
XAdES auditado. No se implementa firma con RSA-SHA1 porque el algoritmo indicado por la ficha es
obsoleto para las políticas criptográficas actuales; requiere decisión de seguridad y pruebas de
certificación con un contribuyente autorizado. No se habilita producción.

Fuente principal: [Ficha técnica SRI v2.34, esquema off-line](https://www.sri.gob.ec/o/sri-portlet-biblioteca-alfresco-internet/descargar/f8d9bb36-5632-4f96-b463-b9265b55338c/FICHA%20TE%CC%81CNICA%20COMPROBANTES%20ELECTR%C3%93NICOS%20ESQUEMA%20OFFLINE%20Versi%C3%B3n%202.34.pdf), publicada desde el [portal de Facturación Electrónica](https://www.sri.gob.ec/web/intersri/facturacion-electronica).

## Adenda SAL-03 (#37)

Para la simulación de Ventas se verificó el portal SRI el 2026-12-03: la ficha off-line 2.34
indica actualización a julio de 2026; el portal publica los XSD de factura 1.0.0, 1.1.0, 2.0.0
y 2.1.0 (febrero de 2022). SAL-03 fija la validación local del XML con el XSD 2.1.0 adjunto y
la generación de la clave de 49 dígitos con módulo 11. El flujo "generado → firmado → autorizado"
de esta tarea es únicamente simulado: no realiza firma criptográfica ni conexión al SRI, y su estado
no acredita autorización ni validez tributaria. La ficha 2.34 debe revisarse completa antes de habilitar
un ambiente de pruebas real.
