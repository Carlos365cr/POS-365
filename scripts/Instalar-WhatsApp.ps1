# Instala el programa de Envio por WhatsApp de POS 365 en esta PC (Windows, siempre encendida).
# - Carpeta privada de datos (solo SYSTEM y Administradores): sesion de WhatsApp, cola local, clave y registro.
# - Clave de conexion con POS 365: se genera aqui, se guarda en esa carpeta y en SQL solo queda su huella SHA-256.
#   Nunca se muestra en pantalla. Con -NuevaClave se reemplaza (el programa vuelve a vincularse con POS 365).
# - Tarea de Windows "POS365 WhatsApp": arranca al encender la PC como SYSTEM y se reinicia si se detiene.
# Requiere: Node.js 22.5 o superior, `npm install --omit=dev` ya ejecutado en servicio-whatsapp y el esquema 31.
[CmdletBinding()]
param(
    [string]$Sitio = 'http://localhost:8096/',
    [string]$Datos = 'C:\ProgramData\POS365\whatsapp',
    [string]$ConfiguracionIIS = 'C:\inetpub\POS365\appsettings.IIS-Staging.json',
    [switch]$NuevaClave
)
$ErrorActionPreference = 'Stop'
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Ejecute este script como administrador.' }
$servicio = Join-Path (Split-Path $PSScriptRoot -Parent) 'servicio-whatsapp'
$runner = Join-Path $servicio 'runner.mjs'
if (-not (Test-Path (Join-Path $servicio 'node_modules\baileys'))) { throw 'Falta ejecutar npm install --omit=dev en servicio-whatsapp.' }
$node = (Get-Command node -ErrorAction Stop).Source
$version = [version]((& $node --version).TrimStart('v'))
if ($version -lt [version]'22.5.0') { throw 'Se requiere Node.js 22.5 o superior.' }

# Carpeta privada: sin herencia, solo SYSTEM y Administradores.
New-Item -ItemType Directory -Force -Path $Datos | Out-Null
$acl = New-Object Security.AccessControl.DirectorySecurity
$acl.SetAccessRuleProtection($true, $false)
# By SID (SYSTEM, Administrators) so it works with Windows in any language.
foreach ($sid in 'S-1-5-18', 'S-1-5-32-544') {
    $cuenta = New-Object Security.Principal.SecurityIdentifier($sid)
    $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($cuenta, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')))
}
Set-Acl -Path $Datos -AclObject $acl

$archivoClave = Join-Path $Datos 'clave.txt'
if ($NuevaClave -or -not (Test-Path $archivoClave)) {
    $bytes = New-Object byte[] 32
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $clave = -join ($bytes | ForEach-Object { $_.ToString('x2') })
    $sha = [Security.Cryptography.SHA256]::Create()
    $huella = -join ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($clave)) | ForEach-Object { $_.ToString('x2') })
    $config = Get-Content $ConfiguracionIIS -Raw | ConvertFrom-Json
    $db = New-Object System.Data.SqlClient.SqlConnection($config.ConnectionStrings.Pos365)
    $db.Open()
    try {
        $cmd = $db.CreateCommand()
        $cmd.CommandText = @'
IF EXISTS(SELECT 1 FROM dbo.POS365_WhatsappJob WHERE State IN ('leased','sending','uncertain','accepted'))
 THROW 51000,'Hay envios en curso o sin confirmacion. Reviselos antes de cambiar la clave.',1;
IF EXISTS(SELECT 1 FROM dbo.POS365_WhatsappDevice WHERE Id=1)
 UPDATE dbo.POS365_WhatsappDevice SET TokenHash=@hash,Name=@name,Installation=NULL,LastSeen=NULL,State='disconnected',Qr=NULL,QrExpires=NULL WHERE Id=1;
ELSE INSERT dbo.POS365_WhatsappDevice(Id,TokenHash,Name,State) VALUES(1,@hash,@name,'disconnected');
INSERT dbo.POS365_WhatsappAudit(Job,Action,Author,CreatedAt) VALUES('device',N'Nueva clave de conexión del programa de esta PC',@author,SYSUTCDATETIME());
'@
        [void]$cmd.Parameters.AddWithValue('@hash', $huella)
        [void]$cmd.Parameters.AddWithValue('@name', 'WhatsApp de esta PC (' + $env:COMPUTERNAME + ')')
        [void]$cmd.Parameters.AddWithValue('@author', 'Instalador en ' + $env:COMPUTERNAME)
        [void]$cmd.ExecuteNonQuery()
    } finally { $db.Close() }
    [IO.File]::WriteAllText($archivoClave, $clave, (New-Object Text.ASCIIEncoding))
    Remove-Variable clave
    Write-Host 'Clave de conexion creada y guardada en la carpeta privada.'
}

# Arranque: variables del programa y registro de mensajes.
$iniciar = Join-Path $Datos 'iniciar.cmd'
@"
@echo off
set POS365_URL=$Sitio
set POS365_WHATSAPP_TOKEN_FILE=$archivoClave
set POS365_WHATSAPP_DATA=$Datos
set POS365_WHATSAPP_STORAGE=persistent
set NODE_NO_WARNINGS=1
cd /d "$servicio"
echo %DATE% %TIME% Inicio del programa de envio >> "$Datos\registro.txt"
"$node" "$runner" >> "$Datos\registro.txt" 2>&1
"@ | Set-Content -Path $iniciar -Encoding ASCII

$nombre = 'POS365 WhatsApp'
$accion = New-ScheduledTaskAction -Execute 'cmd.exe' -Argument ('/c "' + $iniciar + '"')
$disparador = New-ScheduledTaskTrigger -AtStartup
$cuenta = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
$ajustes = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -RestartInterval (New-TimeSpan -Minutes 1) -RestartCount 999 -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName $nombre -Action $accion -Trigger $disparador -Principal $cuenta -Settings $ajustes -Description 'Envia por WhatsApp las copias de documentos confirmados de POS 365.' -Force | Out-Null
Stop-ScheduledTask -TaskName $nombre -ErrorAction SilentlyContinue
Get-CimInstance Win32_Process -Filter "Name='node.exe'" | Where-Object { $_.CommandLine -like "*$runner*" } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
Start-ScheduledTask -TaskName $nombre
Write-Host "Tarea '$nombre' registrada e iniciada. Registro: $Datos\registro.txt"
Write-Host 'Vincule WhatsApp en POS 365: Administracion -> Envio por WhatsApp -> Conexion -> Mostrar QR.'
