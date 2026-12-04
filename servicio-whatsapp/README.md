# WhatsApp propio de POS 365 — servicio web

La pantalla, los celulares de Contactos, los documentos, la cola y el historial pertenecen a POS 365 en Cloudflare. Este proceso alojado ejecuta la conexión de WhatsApp y transmite las copias de documentos confirmados. No necesita una cuenta de UltraMsg ni una instalación en la PC del usuario.

## Estado de la entrega

La versión web 1.91 y el conector anterior fueron publicados por Carlos. La prueba real de Hostless construyó la imagen correctamente, pero falló con `browser_sandbox_restricted`: el alojamiento no permite las funciones de aislamiento que necesita Chromium. Instalar el paquete faltante no resolvió esa restricción. Se pausó el worker, con cero instancias y sin vincular ninguna cuenta ni enviar mensajes.

La sustitución LOCAL utiliza [Baileys](https://baileys.wiki/), fijado a `7.0.0-rc14`, que establece una conexión WebSocket sin Chromium. Conserva la interfaz, los once tipos, los documentos confirmados y la cola de POS 365. No desactiva el aislamiento del navegador: elimina esa dependencia. El Dockerfile comprueba que las dependencias nuevas pueden importarse antes de crear la imagen. Las treinta pruebas locales pasaron con conexiones simuladas; falta que Carlos publique esta sustitución y ejecutar una nueva prueba real de QR en Hostless. No hay QR disponible ni envío real demostrado. La biblioteca no es oficial y cambios de WhatsApp pueden interrumpir la conexión o bloquear una sesión.

La cuenta de Hostless de Carlos mostró un límite gratuito de 0,5 CPU, 1 GiB de memoria y 512 MiB de almacenamiento para bases de datos, sin tarjeta. Se creó el worker de prueba `pos365-whatsapp-prueba`, Standard con una instancia y sin disco, con costo estimado cero. Reutilizarlo; no crear otra instancia. La aplicación de GitHub quedó autorizada únicamente para POS-365.

## Publicación y primera prueba

1. Carlos publica el paquete habitual de POS 365 en GitHub y Cloudflare. Incluye esta carpeta. El envío automático queda desactivado de forma predeterminada.
2. En Hostless, abrir el worker de prueba existente. Usar repositorio `Carlos365cr/POS-365`, rama `main`, directorio `/servicio-whatsapp`, sistema Docker, archivo `Dockerfile` y comando `node host-probe.mjs`. Para publicar el conector directo, usar New deployment → From commit y elegir explícitamente el commit recién publicado por Carlos; un formulario abierto puede conservar una versión anterior.
3. Elegir una instancia Standard de 0,5 CPU / 1024 MB, sin disco, sin variables y con despliegue automático desactivado. Antes de crear, comprobar que continúe mostrando costo cero y ningún requisito de tarjeta. Si pide pago, detenerse.
4. Consultar Logs y pulsar Jump to now si el rango quedó en una hora anterior. Un resultado `ok: true` con `reason: qr_generated_without_login` comprueba inicialización del conector directo y generación de QR. Esta prueba no vincula cuentas ni envía mensajes; cierra la conexión y queda en reposo para consultar el resultado. Los fallos históricos `browser_sandbox_unavailable` y `browser_sandbox_restricted` pertenecen a la imagen anterior con Chromium. Comprobar que se eligió la versión nueva. Si falla la prueba actual, conservar el motivo y pausar el worker. Hostless no permite editar la configuración de un worker pausado: reanudar antes de cambiar ajustes y verificar el estado actualizado.
5. Solo después de pasar esa prueba, en POS 365 → Administración → Envío por WhatsApp → Conexión → Configuración del servidor, generar la clave. Configurar en Hostless `POS365_URL` con la dirección HTTPS de POS 365 y `POS365_WHATSAPP_TOKEN` con esa clave, como secreto. No poner la clave en GitHub, archivos de publicación, comandos compartidos ni logs.
6. Cambiar el comando a `node runner.mjs` y desplegar manualmente. Mantener una sola instancia. En POS 365, consultar conexión y mostrar el QR; vincularlo desde WhatsApp → Dispositivos vinculados. No se debe exponer el QR en un sitio público independiente.
7. Activar el módulo y usar Enviar prueba con un cliente elegido por Carlos. La pantalla muestra el celular y solicita confirmar el mensaje real. Verificar recepción antes de activar los tipos de documento deseados.

El comando de `host-probe.mjs` es una prueba de infraestructura; `runner.mjs` es el servicio real. No confundir la generación de un QR con un envío confirmado.

## Alojamiento sin disco de pago

El modo predeterminado es `POS365_WHATSAPP_STORAGE=temporary`. Los trabajos y PDFs se mantienen solo en memoria del proceso; después del intento se conserva únicamente la información necesaria de confirmación. La cola y el documento original permanecen en D1, dentro de POS 365. El servicio recupera desde ahí el seguimiento de mensajes que ya tenían identificador confirmado, sin volver a enviarlos.

Las credenciales y claves de protocolo se guardan en una base SQLite privada del alojamiento; no contiene PDFs ni historial de conversaciones. En el plan sin disco ese almacenamiento es temporal. **Un reinicio o despliegue puede exigir escanear nuevamente el QR.** Los pendientes siguen en POS 365 hasta restablecer la conexión. Si el servicio se interrumpe después de enviar y antes de confirmar, el resultado queda sin confirmación; no se reenvía automáticamente. Los documentos y saldos no se vuelven a procesar.

El archivo Compose es una alternativa para un servidor con disco persistente ya disponible; no se utiliza para la prueba gratuita de Hostless y no es un instalador de PC. No crear discos de pago ni aumentar recursos por encima del límite gratuito sin una nueva decisión de Carlos.

## Contactos y documentos

- El campo interno `telefono` se muestra como Celular; `telefono2` se muestra como Teléfono. Solo Celular se usa para WhatsApp.
- Ocho dígitos reciben +506 al enviar. Se normalizan comas, puntos y saltos de línea a punto y coma; se validan individualmente y se eliminan duplicados. Se conservan los números internacionales válidos que ya incluyen +.
- Once opciones independientes: facturas/devoluciones internas; recibos CXC; pagos CXP; Control de salidas; compras/devoluciones de compras; NC/ND de clientes y de proveedores.
- Cada copia usa el tipo y el consecutivo original, también en el PDF y el historial. No crea otra factura ni altera inventario, CXC o CXP.
- Consultar, pausar, cancelar o reintentar se hace desde el módulo. No procesar otra vez un documento para intentar el envío.

## Verificación local

`node --test servicio-whatsapp/tests/*.test.mjs` aprobó treinta pruebas locales (ocho nuevas para el conector directo y la sesión). `tests/whatsapp.mjs` y `tests/whatsapp-ui.mjs` comprueban estados, errores, reinicios, ausencia de archivos de documentos en modo temporal, confirmaciones, contactos y los once tipos. El QR de las pruebas locales es simulado. Las tablas `whatsapp_*` deben incluirse en el respaldo completo de D1; el respaldo JSON de catálogos no las sustituye.


## Alcance del conector directo

La sesión usa transacciones para guardar claves y restringe el archivo al usuario del servicio. No solicita sincronización completa del historial, no archiva chats y no responde a mensajes entrantes. Los PDFs se transmiten desde la copia confirmada, sin crear un segundo documento ni cambiar su consecutivo. La desconexión limpia el QR caducado; un cierre durante un envío conserva el resultado incierto y no lo reintenta automáticamente. Los indicadores de entrega solo avanzan cuando llega una confirmación; no se inventa una entrega después de reiniciar si WhatsApp no la confirma de nuevo.

La imagen nueva no requiere capacidades privilegiadas. El archivo Compose elimina SYS_ADMIN y aplica no-new-privileges. El probe no recibe la clave de POS, no consulta contactos y nunca llama a enviar. La descarga e importación de las dependencias reales y el QR alojado siguen pendientes; este entorno local no dispone de npm/Docker para comprobarlas. No presentar las pruebas simuladas como una conexión real.
