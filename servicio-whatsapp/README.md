# WhatsApp propio de POS 365 — servicio web

La pantalla, los celulares de Contactos, los documentos, la cola y el historial pertenecen a POS 365 en Cloudflare. Este proceso alojado ejecuta la conexión de WhatsApp y transmite las copias de documentos confirmados. No necesita una cuenta de UltraMsg ni una instalación en la PC del usuario.

## Estado de la entrega

Implementación y pruebas locales aprobadas. El 29 de noviembre Carlos publicó la web y el código; la primera imagen real se construyó en Hostless, pero la conexión falló al arrancar Chromium. El diagnóstico reportó ausencia de un aislamiento utilizable. Las imágenes ahora incluyen explícitamente el paquete [chromium-sandbox de Debian](https://packages.debian.org/bookworm/chromium-sandbox) y comprueban su ejecutable durante la construcción. Esta corrección todavía requiere que Carlos la publique y repita la prueba en el alojamiento; instalar el componente no garantiza que el proveedor permita ejecutarlo. No se escaneó un QR ni se envió un mensaje real. Las pruebas locales de conexión utilizan simulaciones; no acreditan entrega por WhatsApp. El conector utiliza whatsapp-web.js, una biblioteca no oficial; cambios de WhatsApp pueden interrumpir su funcionamiento o bloquear una sesión. Véase su [documentación](https://docs.wwebjs.dev/).

La cuenta de Hostless de Carlos mostró un límite gratuito de 0,5 CPU, 1 GiB de memoria y 512 MiB de almacenamiento para bases de datos, sin tarjeta. Se creó el worker de prueba `pos365-whatsapp-prueba`, Standard con una instancia y sin disco, con costo estimado cero. Reutilizarlo; no crear otra instancia. La aplicación de GitHub quedó autorizada únicamente para POS-365.

## Publicación y primera prueba

1. Carlos publica el paquete habitual de POS 365 en GitHub y Cloudflare. Incluye esta carpeta. El envío automático queda desactivado de forma predeterminada.
2. En Hostless, abrir el worker de prueba existente. Usar repositorio `Carlos365cr/POS-365`, rama `main`, directorio `/servicio-whatsapp`, sistema Docker, archivo `Dockerfile` y comando `node host-probe.mjs`. Para publicar la corrección, usar New deployment → From commit y elegir explícitamente el commit recién publicado por Carlos; un formulario abierto puede conservar una versión anterior.
3. Elegir una instancia Standard de 0,5 CPU / 1024 MB, sin disco, sin variables y con despliegue automático desactivado. Antes de crear, comprobar que continúe mostrando costo cero y ningún requisito de tarjeta. Si pide pago, detenerse.
4. Consultar Logs y pulsar Jump to now si el rango quedó en una hora anterior. Un resultado `ok: true` con `reason: qr_generated_without_login` comprueba arranque del navegador, inicialización del conector y generación de QR. Esta prueba no vincula cuentas ni envía mensajes; cierra su navegador y queda en reposo para consultar el resultado. `browser_sandbox_unavailable` o `browser_sandbox_restricted` son fallos, no un QR pendiente. Si falla, conservar el motivo y pausar el worker; no desactivar el aislamiento de Chromium para ocultar el fallo. Hostless no permite editar la configuración de un worker pausado: reanudar antes de cambiar ajustes y verificar el estado actualizado.
5. Solo después de pasar esa prueba, en POS 365 → Administración → Envío por WhatsApp → Conexión → Configuración del servidor, generar la clave. Configurar en Hostless `POS365_URL` con la dirección HTTPS de POS 365 y `POS365_WHATSAPP_TOKEN` con esa clave, como secreto. No poner la clave en GitHub, archivos de publicación, comandos compartidos ni logs.
6. Cambiar el comando a `node runner.mjs` y desplegar manualmente. Mantener una sola instancia. En POS 365, consultar conexión y mostrar el QR; vincularlo desde WhatsApp → Dispositivos vinculados. No se debe exponer el QR en un sitio público independiente.
7. Activar el módulo y usar Enviar prueba con un cliente elegido por Carlos. La pantalla muestra el celular y solicita confirmar el mensaje real. Verificar recepción antes de activar los tipos de documento deseados.

El comando de `host-probe.mjs` es una prueba de infraestructura; `runner.mjs` es el servicio real. No confundir la generación de un QR con un envío confirmado.

## Alojamiento sin disco de pago

El modo predeterminado es `POS365_WHATSAPP_STORAGE=temporary`. Los trabajos y PDFs se mantienen solo en memoria del proceso; después del intento se conserva únicamente la información necesaria de confirmación. La cola y el documento original permanecen en D1, dentro de POS 365. El servicio recupera desde ahí el seguimiento de mensajes que ya tenían identificador confirmado, sin volver a enviarlos.

La sesión del navegador utiliza almacenamiento temporal del alojamiento. **Un reinicio o despliegue puede exigir escanear nuevamente el QR.** Los pendientes siguen en POS 365 hasta restablecer la conexión. Si el servicio se interrumpe después de enviar y antes de confirmar, el resultado queda sin confirmación; no se reenvía automáticamente. Los documentos y saldos no se vuelven a procesar.

El archivo Compose es una alternativa para un servidor con disco persistente ya disponible; no se utiliza para la prueba gratuita de Hostless y no es un instalador de PC. No crear discos de pago ni aumentar recursos por encima del límite gratuito sin una nueva decisión de Carlos.

## Contactos y documentos

- El campo interno `telefono` se muestra como Celular; `telefono2` se muestra como Teléfono. Solo Celular se usa para WhatsApp.
- Ocho dígitos reciben +506 al enviar. Se normalizan comas, puntos y saltos de línea a punto y coma; se validan individualmente y se eliminan duplicados. Se conservan los números internacionales válidos que ya incluyen +.
- Once opciones independientes: facturas/devoluciones internas; recibos CXC; pagos CXP; Control de salidas; compras/devoluciones de compras; NC/ND de clientes y de proveedores.
- Cada copia usa el tipo y el consecutivo original, también en el PDF y el historial. No crea otra factura ni altera inventario, CXC o CXP.
- Consultar, pausar, cancelar o reintentar se hace desde el módulo. No procesar otra vez un documento para intentar el envío.

## Verificación local

`node --test servicio-whatsapp/tests/*.test.mjs`, `tests/whatsapp.mjs` y `tests/whatsapp-ui.mjs` comprueban estados, errores, reinicios, ausencia de archivos de documentos en modo temporal, confirmaciones, contactos y los once tipos. El QR de las pruebas locales es simulado. Las tablas `whatsapp_*` deben incluirse en el respaldo completo de D1; el respaldo JSON de catálogos no las sustituye.
