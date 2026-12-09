# Matriz normativa Ecuador

Estados: **Verificado (portal)** = consultado en el sitio oficial en la fecha indicada (aún debe leerse el documento fuente completo antes de implementar) · **Pendiente** = no verificado; no se usa ningún valor en código.

| # | Requisito / dato | Fuente oficial | Versión / fecha | Revisado | Estado | Módulo | Prueba | Responsable |
|---|---|---|---|---|---|---|---|---|
| 1 | Transmisión **inmediata** de comprobantes de venta, retención y documentos complementarios desde 2026-01-01 | [SRI noticia 1239](https://www.sri.gob.ec/detalle-noticias?idnoticia=1239&marquesina=1); Res. NAC-DGERCGC25-00000014 (30-jun-2025), reformada por NAC-DGERCGC25-00000017 (30-jul-2025) | Noticia 30-dic-2025 | 2026-11-13 | Verificado (portal) | SRI/Ventas | Diseño: sin colas diferidas como vía normal | Int. 3 |
| 2 | Ficha técnica de comprobantes electrónicos esquema off-line | [SRI facturación electrónica](https://www.sri.gob.ec/web/intersri/facturacion-electronica) | v2.34 (portal indica actualización jul-2026) | 2026-12-03 | Verificado (portal); contenido **pendiente** de lectura integral | SRI | SRI-01 | Int. 3 |
| 3 | XSD factura (1.0.0, 1.1.0, 2.0.0, 2.1.0), nota de crédito (1.0.0, 1.1.0), nota de débito (1.0.0), liquidación de compra (1.0.0, 1.1.0), guía de remisión (1.0.0, 1.1.0), retención (1.0.0, 2.0.0) | [ZIP de esquemas XSD y XML de factura, publicado por el SRI](https://www.sri.gob.ec/o/sri-portlet-biblioteca-alfresco-internet/descargar/05546998-6f29-4870-be3b-62650f312a6c/XML%20y%20XSD%20Factura.zip) | Factura 2.1.0 (portal: feb-2022); copia en `docs/validaciones/sri-factura-V2.1.0.xsd`, SHA-256 `5F2C37BC1A58BB40E8BBBC366CABE05D5DC199598AEEA1561137370F8BD4EACE` | 2026-12-03 | XSD oficial descargado; ficha principal v2.34 de julio-2026 | SRI | SRI-02 | Int. 3 |
| 4 | Ambientes de pruebas (sin validez tributaria) y producción | Ídem | — | 2026-11-20 | Verificado (portal); entrega inicial limitada a **simulación** | SRI | Adaptadores separados; producción deshabilitada | Int. 1/3 |
| 5 | Endpoints de servicios web de recepción/autorización | [Ficha técnica SRI v2.34](https://www.sri.gob.ec/o/sri-portlet-biblioteca-alfresco-internet/descargar/f8d9bb36-5632-4f96-b463-b9265b55338c/FICHA%20TE%CC%81CNICA%20COMPROBANTES%20ELECTRO%CC%81NICOS%20ESQUEMA%20OFFLINE%20Versio%CC%81n%202.34.pdf), §7.2 | WSDL pruebas: `celcer.sri.gob.ec`, recepción y autorización Offline | 2026-12-08 | URLs verificadas en fuente oficial; falta validar disponibilidad y respuestas con emisor certificado | SRI | `SriTestGatewayTests` | Int. 3 |
| 6 | Clave de acceso (49 dígitos, campos concatenados y verificador módulo 11) | [Ficha técnica SRI, esquema off-line](https://www.sri.gob.ec/web/intersri/facturacion-electronica) | v2.34, julio-2026: §§5.2–5.5; clave: fecha, tipo de comprobante, RUC, ambiente, serie, secuencial, código numérico de 8 dígitos, tipo de emisión y verificador módulo 11 | 2026-12-03 | Verificado en ficha oficial; generador implementado | SRI/Ventas | `SriAccessKeyGeneratorTests` | Int. 3 |
| 7 | Código de impuesto IVA (2) y porcentajes de IVA 0% (0), 15% (4), según tabla 16–17; tipo de identificación comprador | [Ficha técnica SRI v2.34](https://www.sri.gob.ec/o/sri-portlet-biblioteca-alfresco-internet/descargar/f8d9bb36-5632-4f96-b463-b9265b55338c/FICHA%20TE%CC%81CNICA%20COMPROBANTES%20ELECTRO%CC%81NICOS%20ESQUEMA%20OFFLINE%20Versio%CC%81n%202.34.pdf) §§9.12–9.13; portal vigente julio-2026 | v2.34, tabla 17 incluye código 4 para 15% | 2026-12-03 | IVA 0/15 verificados en fuente oficial; otros porcentajes pendientes | Ecuador/Ventas | `SriInvoiceXmlBuilderTests`; tarifa 15% limitada al catálogo fiscal aplicable | Int. 3/4 |
| 8 | Tarifa general de IVA vigente y tarifas diferenciadas | Normativa tributaria vigente / SRI | — | — | **Pendiente** (no codificada como constante) | Ecuador | — | Int. 3 |
| 9 | Retenciones en la fuente IR e IVA (códigos y porcentajes) | Resoluciones SRI vigentes | — | — | **Pendiente** | Compras | — | Int. 4 |
| 10 | Validación de cédula (módulo 10) y estructura de RUC | Registro Civil / SRI | — | — | **Pendiente** de fuente oficial (algoritmo de dominio público implementado) | Ecuador | `EcuadorIdValidatorTests` | Int. 3 |
| 11 | Ficha técnica del ATS | [Ficha técnica oficial](https://www.sri.gob.ec/o/sri-portlet-biblioteca-alfresco-internet/descargar/72d717c2-88ed-47b7-baba-50b87b7198b7/Ficha%20Tecnica%20Transaccional%20Simplificado%20ATS.pdf) | Actualización 2025-02-07 según el portal | 2026-12-05 | Verificado (portal y PDF). La aplicabilidad por tipo de comprobante está pendiente de revisión antes de habilitar la exportación | Reportes / ATS | Comparación con la ficha y el programa del período | Miasoled |
| 11a | Catálogo ATS | [Catálogo oficial XLS](https://www.sri.gob.ec/o/sri-portlet-biblioteca-alfresco-internet/descargar/e6a826af-b22c-40bb-8752-d711f293b8f9/Catalogo_ATS.xls) | Actualización 2026-08-06 según el portal. Copia aportada, SHA-256 `1BDD44CEDD0A2B27113C29D34A0D88DC886E05B7989560173A8670B25DBC9C7D` | 2026-12-05 | La hoja de retenciones contiene una vigencia que comienza el 2026-08-06. Tabla 2 verificada para los tipos del ERP. Queda pendiente incorporar las demás tablas y cotejar la huella contra una descarga directa | Reportes / ATS | `AtsIdentificationCatalogTests` | Miasoled |
| 11b | XSD oficial del ATS | [Esquema oficial](https://descargas.sri.gob.ec/download/anexos/ats/ats.xsd) | Publicación 2020-12-02 según el portal. Copia `sri-ats.xsd`, SHA-256 `4756FE58C139AFF5073137CA3B2E66F7A6A55B096861C682B007D5F99B276A9A` | 2026-12-05 | Copia oficial fijada en el repositorio | Reportes / ATS | `AtsSchemaValidatorTests` | Miasoled |
| 11c | Programa y ejemplo del ATS | [Anexos y guías del SRI](https://www.sri.gob.ec/web/intersri/formularios-e-instructivos1) | Programa ATS v1.19.0 del 2026-09-23 para septiembre de 2026 en adelante. Ejemplo XML publicado el 2016-09-07 | 2026-12-05 | DIMM ATS 1.19.0 aceptó los ejemplos sintéticos de ventas y de compras con retenciones del período 09-2026 | Reportes / ATS | Talones resumen de la validación local del 2026-12-05 | Miasoled |
| 12 | Plan de cuentas / NIIF / Superintendencia de Compañías | Supercias | — | — | **Pendiente** | Contabilidad | — | Int. 2 |
| 13 | Conservación de XML autorizados y RIDE | Normativa SRI | — | — | **Pendiente** | SRI | — | Int. 3 |
| 14 | Facturador Electrónico Gratuito disponible para descarga hasta 31-dic-2026 (referencia de mercado) | Portal SRI | — | 2026-11-13 | Verificado (portal) | — | — | — |

Nada en esta tabla implica cumplimiento u homologación. Actualizar en cada PR tributario.

Para el ATS, las compras del ERP conservan el proveedor y el costo de inventario, pero faltan datos
fiscales del comprobante, sustento tributario y desglose de bases e impuestos. Ventas conserva importes
e IVA y puede generar factura simulada; la simulación no prueba autorización del SRI. No se identificó
un registro transaccional de retenciones en la rama revisada. La vista previa deberá señalar estos
faltantes por documento y bloquear la exportación cuando afecten campos obligatorios. El total de
inventario o un asiento contable, por sí solos, no clasifican un comprobante manual.

El [ejemplo XML del SRI de 2016](https://descargas.sri.gob.ec/download/anexos/ats/Ejemplo%20de%20archivo%20en%20XML.xml)
pasó la validación estructural con la copia del XSD, sin diagnósticos. Su SHA-256 es
`4EAB10E89468F2D5848BBD788441887CE926F678667BA5D0DA981B0E01B5E597`. Esta comparación no verifica las
reglas del programa ATS para septiembre de 2026 en adelante.

El cotejo de campos con el ejemplo oficial de agosto de 2016 confirmó que tres bases de
USD 1000 producen `totalVentas` y `ventasEstab` de USD 3000. El IVA de USD 140 figura por
separado y no aumenta esos totales. El XSD descargado del portal coincide byte por byte con
`sri-ats.xsd`. Se descargó el complemento oficial 1.19.0, distribuido como complemento
de DIMM y se usó para validar el caso sintético de ventas de septiembre de 2026.

Para ese cotejo se incluye el [XML sintético de septiembre de 2026](ejemplos/ats-2026-09-sintetico.xml).
Contiene una factura física con base gravada de USD 100, IVA de USD 15 y ventas del
establecimiento 001 de USD 100. Una prueba reproduce el XML con el generador y lo valida
contra el XSD fijado. Las identificaciones son datos de prueba con dígitos verificadores
consistentes. El archivo se usa para importación local en DIMM, sin presentación al SRI.

DIMM ATS 1.19.0 informó un error y cero advertencias en la primera prueba del ejemplo:
`totalVentas` era USD 100 y el validador sumaba USD 0 cuando el detalle de ventas llevaba
el código de factura `01`. La tabla 4 de la ficha técnica clasifica estas facturas físicas
en el detalle de ventas con el código ATS `18`. El generador aplica ese código al XML y
conserva el tipo `01` en la factura de origen.

El 2026-12-05, DIMM ATS 1.19.0 aceptó el archivo corregido y generó el talón resumen.
Para el período 09-2026, el talón mostró un registro de ventas con código `18`, base
gravada de USD 100, IVA de USD 15 y retenciones recibidas de IVA y renta de USD 0.
La huella SHA-256 del archivo corregido en el repositorio es
`6ED0C32B2C7D3E1D945601BC37C44C9195711376DD1F8273FB78A0365ECD306D`.
El cotejo local corresponde a una factura física sintética y no incluyó compras,
retenciones positivas, devoluciones ni facturación electrónica.

El [XML sintético de compra con retenciones](ejemplos/ats-2026-09-compra-retenciones-sintetico.xml)
amplía el cotejo de septiembre de 2026. La compra tiene base gravada de USD 10 e IVA
de USD 1,50. El mismo comprobante documenta USD 0,20 de retención de renta (código
`312`, 2 %) y USD 0,45 de retención de IVA (30 % sobre USD 1,50).
DIMM ATS 1.19.0 exigió la base de reembolso y advirtió sobre las formas de pago por
debajo del umbral. El XML de facturas ordinarias sin reembolso emite
`totbasesImpReemb` con cero desde marzo de 2015, y las formas de pago se incluyen
solo sobre el umbral aplicable. El generador reproduce el archivo corregido en las
pruebas.

El 2026-12-05, DIMM ATS 1.19.0 generó el talón resumen del XML corregido de compras.
Para el período 09-2026, mostró una factura de compra (código `01`) con
USD 10 de base gravada, USD 1,50 de IVA, USD 0,20 de retención de renta (código
`312`) y USD 0,45 de retención de IVA (30 %). La huella SHA-256 del archivo
validado en la copia de trabajo es
`7C09673FAEBE0F985984C221C1B4F559098510344BFE9AF50A64186A3AC16696`.

La vista previa `GET /api/v1/reporting/ats/preview?year=&month=` requiere `reporting.tax.read`.
Devuelve el intervalo, los documentos fuente con sus observaciones y los bloqueos generales.
Las consultas usan el contexto de la empresa activa. El total de compras indica el costo registrado
por el ERP y el IVA de esas compras se deja vacío mientras no exista el desglose fiscal. Un período
sin documentos se indica con una advertencia y no se interpreta como ausencia de retenciones.
En Orvix se abre desde **Anexo ATS** y se consulta por mes y año. Los bloqueos generales se muestran
encima de los documentos asociados a cada observación.

### Datos que necesita el ATS en el ERP

| Sección del XSD | Información disponible | Información fiscal por incorporar o confirmar |
|---|---|---|
| `iva` | La plataforma registra RUC y razón social del contribuyente | Selección del contribuyente declarante dentro de la empresa, establecimientos aplicables y totales del período. No derivar el declarante del nombre de pantalla |
| `detalleCompras` | Proveedor, identificación en su ficha, fecha de compra y costo de inventario | Datos del comprobante original, fecha de emisión y registro fiscal, establecimiento, punto de emisión, secuencial, autorización, sustento y tipos de identificación/comprobante del catálogo |
| Bases de compras | Costo por línea de inventario | Bases no objeto, tarifa cero, gravadas y exentas, IVA e ICE según el comprobante. El costo contable no reemplaza las bases |
| `detalleVentas` | Venta, datos del cliente, líneas, subtotal, IVA y referencias de emisión simulada cuando existen | Clasificación y agregación fiscal aplicables al período, evidencia del comprobante y de sus correcciones, y retenciones recibidas cuando correspondan |
| `air` y retenciones | Compras registra por API comprobantes de IVA y conceptos AIR de tarifa fija de cobertura inicial | Retenciones recibidas en Ventas y demás conceptos AIR con sus vigencias |

El validador estructural devuelve la ruta del elemento XML. Al construir el anexo, los elementos
pueden anotarse en memoria con el tipo e identificador del documento fuente. La anotación sirve
para diagnosticar el documento con error y no forma parte del archivo XML.

El generador mensual ensambla la cabecera, compras, ventas y totales por establecimiento. Valida
el XML contra el XSD fijado antes de producir los bytes UTF-8. Las pruebas usan datos sintéticos y
comprueban el período vacío, un código obligatorio ausente y un total por establecimiento
inconsistente. La descarga desde Orvix requiere conectar las fuentes fiscales al generador.

La sección de ventas agrupa las facturas físicas con RUC o cédula por identificación del cliente,
tipo de comprobante y emisión. Suma las bases, el IVA y las retenciones recibidas que se pueden
asociar a una factura elegible del mismo mes. En la vista previa, una retención sin factura elegible
del mes conserva su fecha y muestra un error vinculado al registro. Su clasificación para el XML
queda pendiente de cotejo con el programa oficial.

La sección de compras admite inicialmente facturas de proveedores residentes con RUC.
`fiscalDocument.atsClassification` recoge la declaración de parte relacionada, pago a residente
y registro completo de las retenciones aplicables. Para renta e IVA, esta sección admite un
comprobante de retención compartido emitido en el mes de la compra. Los casos de otro mes o
comprobantes distintos se identifican en la vista previa. El formulario de Compras captura la
clasificación de forma explícita.

La descarga usa el único declarante vigente de la empresa y sus establecimientos activos.
El XML omite los puntos de la razón social para ajustarse al patrón del XSD y mantiene el nombre
original en Plataforma. Después del cotejo del período, `periodReviewed=true` habilita la descarga
si los documentos están completos y el XML pasa el XSD. `POST /api/v1/reporting/ats/export` vuelve a
validar y guarda período, versión normativa y huella SHA-256 en `platform.ats_exports` antes de
entregar el archivo. La tabla registra la generación de la respuesta de exportación. La entrega
al SRI y el cotejo con su programa quedan fuera de ese evento.

La vista previa incluye los reversos totales de ventas y los reversos totales o parciales de
compras detectados en Contabilidad. Enlaza el asiento de corrección con el documento original
y bloquea la exportación cuando falta el comprobante fiscal que permite clasificar la operación.
Las devoluciones parciales de venta se leen desde Ventas para evitar duplicarlas.

El tipo de identificación de referencia en la vista previa se obtiene de la ficha actual del
proveedor o cliente, usando la tabla 2 de **TABLAS REFERENCIALES**, filas 23–30. Para el XML se
requiere verificar el tipo y número contra el comprobante fiscal. La tabla diferencia los códigos
de compra y venta, aunque la identificación sea del mismo tipo.

Para compras ordinarias se cotejaron las filas 47–53 de la tabla 4 y 95–112 de la tabla 5 de
**TABLAS REFERENCIALES**. El validador aplica la compatibilidad entre tipo de comprobante y sustento
y la vigencia del sustento a la fecha del comprobante. La cobertura inicial incluye factura, nota o
boleta de venta, liquidación de compra, nota de crédito y nota de débito. Los demás comprobantes
requieren sus reglas específicas. La vista previa señala por separado el tipo y el sustento cuando
faltan en la compra. La validación del par no sustituye la verificación del comprobante completo.

`POST /api/v1/purchases` admite el objeto opcional `fiscalDocument` con tipo, sustento, fecha de
emisión, establecimiento, punto de emisión, secuencial, autorización, bases, IVA, ICE y total.
`purchaseDate` se usa como fecha de registro. Se guarda una copia del tipo y número de identificación
del proveedor en ese momento. Las bases más IVA e ICE deben sumar el total fiscal declarado.
El costo de inventario y el total fiscal se mantienen en campos distintos. La vista previa usa el
IVA capturado en las compras confirmadas y conserva los avisos de faltantes en compras anteriores.
La autorización se valida por formato en esta etapa. La exportación sigue bloqueada por las reglas
y datos pendientes del período.

En Orvix, **Compras → Registrar comprobante fiscal para el ATS** habilita la captura del comprobante
al registrar el borrador. Los importes ausentes se deben declarar expresamente como cero cuando no
apliquen. El documento entra en la vista previa del ATS cuando se confirma la compra.

El comprobante de compra admite varios `paymentMethodCodes` de la tabla 13, filas 240–261
de **TABLAS REFERENCIALES**. Se validan las vigencias a la fecha del comprobante. La
[ficha técnica del SRI](https://www.sri.gob.ec/o/sri-portlet-biblioteca-alfresco-internet/descargar/72d717c2-88ed-47b7-baba-50b87b7198b7/Ficha%20Tecnica%20Transaccional%20Simplificado%20ATS.pdf)
exige informar las formas de pago cuando las bases más los impuestos superan USD 500 desde el
20 de diciembre de 2023, o USD 1000 para fechas anteriores. El sistema no deduce un código
a partir de la condición contado o crédito.

La API de Compras guarda opcionalmente un comprobante de retención de renta en
`fiscalDocument.incomeWithholding`, con fecha de emisión, numeración, autorización y líneas con
código, base, porcentaje y valor. La primera cobertura se limita a los conceptos 311, 312, 312A y
312C de tarifa fija según **TABLAS RETENCIONES**, tabla 3.10, vigencia desde el 2026-08-06.
La vista previa muestra el total registrado de renta asociado a la compra. Una compra sin ese
comprobante no acredita ausencia de retención. Siguen pendientes las retenciones recibidas en
ventas. En Orvix, **Registrar retención de renta (AIR)** aparece al habilitar
el comprobante fiscal de compra. Cada concepto se agrega antes de guardar el borrador.

`fiscalDocument.vatWithholding` conserva el comprobante de retención de IVA con sus líneas.
La validación usa los códigos, porcentajes y fechas de la tabla 11 de **TABLAS REFERENCIALES**,
filas 221–228. Verifica el importe calculado y que la suma de IVA sujeto a retención no supere el
IVA del comprobante. El porcentaje se toma del documento ingresado y se coteja con el catálogo.
La vista previa muestra sus importes por separado de AIR. En Orvix, la opción **Registrar retención
de IVA** permite ingresar el comprobante y agregar uno o más conceptos en la misma compra.

Ventas recibe opcionalmente `fiscalDocument` en `POST /api/v1/sales/confirm`. La captura inicial
admite facturas de tipo `01` con emisión `F` o `E` (tablas 4 y 20), numeración, autorización,
parte relacionada, bases, IVA y formas de cobro. Las bases e IVA se cotejan con la venta y la
identificación del cliente se conserva tal como constaba al confirmarla. La captura es independiente
del simulador de facturación. La autorización electrónica ingresada sigue pendiente de cotejo y
las retenciones recibidas en Ventas se incorporarán como documentos fuente adicionales.
En Orvix, **Registrar factura existente para el ATS** habilita estos campos al confirmar una venta.
