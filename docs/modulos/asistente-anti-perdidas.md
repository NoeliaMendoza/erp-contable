# Asistente anti-pérdidas y Orvi

<img src="../assets/orvi-bot.svg" width="120" alt="Orvi, asistente anti-pérdidas de Orvix" align="right" />

Un negocio pierde dinero cuando un producto vence en bodega, cuando la mercadería se queda quieta o cuando una fecha
de venta llega sin preparar. El asistente anti-pérdidas revisa esos tres frentes con reglas de negocio y propone qué
hacer. **Orvi** es el chat del asistente: responde en lenguaje natural con los datos de la empresa y prepara ofertas
que el usuario confirma.

Pantalla: *Inventario → Asistente anti-pérdidas*.

## Qué revisa

| Frente | Regla | Resultado |
|---|---|---|
| Lotes por vencer | Ritmo de venta de los últimos 60 días; despacho FEFO (primero lo que vence antes); lotes que vencen en 90 días | Unidades y dinero que no alcanzan a venderse, gravedad y descuento sugerido |
| Mercadería quieta | Sin ventas en 60 días y con existencia desde hace al menos 60 días | Dinero parado y descuento de hasta 15 % |
| Fechas comerciales | Carnaval, San Valentín, Día de la Madre y del Padre, cantonización de Santo Domingo, Black Friday, Navidad, fin de año | Consejo de la fecha y productos con exceso de stock |

Gravedad de un lote: **crítico** si vence en 15 días o menos con unidades en riesgo; **alto** si sobra la mitad o
más; **medio** en los demás casos.

Descuento sugerido: 35 % a 7 días, 25 % a 15 días o si sobra el 60 %, 15 % si sobra el 30 %, 10 % en otro caso.
**Nunca baja del costo promedio**: se recorta al máximo sin pérdida y, si queda bajo 5 %, el asistente propone
combos, traslado entre bodegas o cambio con el proveedor.

## Ofertas

- Se crean desde una fila del panel o desde una propuesta de Orvi, siempre con el botón **Confirmar oferta**.
- Duran como máximo 120 días; no puede haber dos ofertas activas que se crucen para el mismo artículo.
- Se aplican solas al cotizar la venta (`OFERTA` en la línea) cuando dejan al cliente un precio menor que su lista.
- Se terminan, no se borran: queda el historial (RLS por empresa y sin permiso de borrado en la base).

Permisos: `inventory.losses.read` (ver el panel; también el rol Consulta), `inventory.promotions.manage` (crear y
terminar ofertas) y `assistant.use` (conversar con Orvi).

## Cómo funciona Orvi

```
Escritorio ──POST /api/v1/assistant/chat──► API (empresa y permisos del usuario)
                                             │  bucle de herramientas con una IA gratuita (Groq)
                                             ├─ ver_riesgos_de_perdida  ┐
                                             ├─ buscar_producto         │ solo lectura, vía
                                             ├─ ver_ventas_producto     │ ILossPreventionAdvisor
                                             ├─ ver_ofertas_activas     │ (contrato de Inventario)
                                             └─ proponer_oferta ────────┘ vista previa, no guarda
◄── respuesta + propuestas ── botón «Revisar y confirmar» ──► POST /api/v1/promotions (permiso del usuario)
```

- El módulo `ERP.Modules.Assistant` solo conoce `ERP.Modules.Inventory.Contracts`; las pruebas de arquitectura lo
  verifican. No usa SDK de ningún proveedor: habla el formato de chat compatible con OpenAI por HTTP.
- Las herramientas corren en la API con la empresa activa y los permisos del usuario, así que Orvi ve exactamente
  lo que el usuario puede ver. Ninguna herramienta escribe: la oferta existe solo cuando el usuario la confirma.
- Cada número que Orvi menciona sale de una herramienta; la conversación no se guarda en el servidor.
- Si se alcanza el límite gratuito de consultas por minuto, Orvi lo explica y basta con volver a preguntar.

### Configuración

La clave **nunca** va en el repositorio ni en los archivos entregados.

| Ajuste | Por defecto | Para qué |
|---|---|---|
| `Assistant:ApiKey` o `GROQ_API_KEY` | (vacío) | Clave gratuita de console.groq.com, en User Secrets o variable de entorno |
| `Assistant:BaseUrl` | `https://api.groq.com/openai/v1` | Servicio compatible con OpenAI |
| `Assistant:Model` | `llama-3.3-70b-versatile` | Modelo con uso de herramientas |
| `Assistant:MaxToolRounds` | 8 | Consultas máximas por respuesta (1 a 20) |
| `Assistant:Enabled` | true | `false` apaga el chat |

Otros servicios gratuitos funcionan cambiando solo dirección y modelo, sin recompilar: Google Gemini
(`https://generativelanguage.googleapis.com/v1beta/openai`), OpenRouter (`https://openrouter.ai/api/v1`, modelos `:free`)
u Ollama en el propio equipo (`http://localhost:11434/v1`, sin clave). Sin clave, `GET /api/v1/assistant/status`
responde `enabled: false` y la pantalla lo explica; el panel sigue funcionando.

## Datos de demostración

`scripts/seed-demo-local.ps1` carga una agroveterinaria de Santo Domingo en Comercial Andina Demo S.A.:

| Artículo | Caso |
|---|---|
| Vacuna antirrábica canina | Vence en 9 días y casi no se vende: crítico |
| Ivermectina 1 % | El lote viejo vence en 24 días y sobra más de la mitad: alto |
| Balanceado pollos engorde | Rota bien pero el margen es corto: el descuento queda limitado por el costo |
| Bomba de mochila, semilla de maíz | Sin ventas desde la compra: mercadería quieta |

Preguntas para la demostración: «¿Qué me puede hacer perder plata este mes?», «¿Qué pongo en oferta primero?»,
«¿Qué preparo para Carnaval?».
