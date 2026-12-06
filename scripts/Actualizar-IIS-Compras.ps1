param(
    [string]$Sitio = 'POS365',
    [switch]$AllowHttpTests
)
$ErrorActionPreference = 'Stop'
Import-Module WebAdministration
# IIS state changes are asynchronous; retry control requests until the pool settles.
function Set-PoolState {
    param(
        [string]$Name,
        [ValidateSet('Started','Stopped')][string]$Target,
        [int]$TimeoutSeconds = 120
    )
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    $lastError = $null
    $state = 'Unknown'
    do {
        try {
            $state = [string](Get-WebAppPoolState -Name $Name -ErrorAction Stop).Value
            if ($state -eq $Target) { return }
            if ($Target -eq 'Stopped' -and $state -eq 'Started') {
                Stop-WebAppPool -Name $Name -ErrorAction Stop
            } elseif ($Target -eq 'Started' -and $state -eq 'Stopped') {
                Start-WebAppPool -Name $Name -ErrorAction Stop
            }
        } catch {
            $lastError = $_.Exception.Message
        }
        Start-Sleep -Seconds 2
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Pool IIS '$Name' no alcanzo $Target en $TimeoutSeconds segundos. Ultimo estado: $state. Ultimo error: $lastError"
}

$root = Split-Path $PSScriptRoot -Parent
$site = Get-Website -Name $Sitio
if (-not $site) { throw "Sitio IIS '$Sitio' no encontrado. Ejecute Get-Website y use -Sitio con el nombre correcto." }
$dest = [IO.Path]::GetFullPath([Environment]::ExpandEnvironmentVariables($site.physicalPath))
$pool = $site.applicationPool
$settings = Join-Path $dest 'appsettings.IIS-Staging.json'
if (-not (Test-Path -LiteralPath $settings)) { throw "No existe la configuracion SQL privada del sitio en $dest. No se ha publicado nada." }
$cfg = Get-Content -LiteralPath $settings -Raw | ConvertFrom-Json
$cs = $cfg.ConnectionStrings.Pos365
if (-not $cs) { throw 'Falta ConnectionStrings:Pos365 en la configuracion del sitio.' }
$builder = [System.Data.SqlClient.SqlConnectionStringBuilder]::new([string]$cs)
if ($builder['Initial Catalog'] -ne 'POS365_DEV') { throw 'La base del sitio no es POS365_DEV.' }
Write-Host "Sitio IIS: $Sitio | Pool: $pool | Ruta real: $dest"
$stage = Join-Path ([IO.Path]::GetTempPath()) ('POS365-Compras-'+[Guid]::NewGuid().ToString('N'))
try {
    & (Join-Path $root 'scripts\Publicar-IIS-Pruebas.ps1') -Destino $stage -AllowHttpTests:$AllowHttpTests
    $html = Join-Path $stage 'wwwroot\pos-original.html'
    if (-not (Test-Path -LiteralPath $html)) { throw 'No se genero pos-original.html.' }
    $source = Get-Content -LiteralPath $html -Raw
    if (-not $source.Contains('sqlCashLoad') -or -not $source.Contains('/api/cash-outs')) { throw 'La interfaz no contiene Control de salidas SQL. No se ha publicado nada.' }
    if (-not $source.Contains('sqlPersistDesigns')) { throw 'La interfaz no contiene Diseños SQL. No se ha publicado nada.' }
    if (-not $source.Contains('data-sp-process') -or -not $source.Contains('window.sqlPurchasesLoad=') -or -not $source.Contains('/api/purchases/original')) { throw 'La interfaz generada no contiene Compras SQL. No se ha publicado nada.' }
    # Verify the actual IIS database, not a separate local connection.
    $db = New-Object System.Data.SqlClient.SqlConnection
    $db.ConnectionString = $cs
    try {
        $db.Open()
        $cmd = $db.CreateCommand()
        $cmd.CommandTimeout = 120
        $cmd.CommandText = 'SELECT ISNULL(MAX(Version),0) FROM dbo.POS365_SchemaVersion'
        $version = [int]$cmd.ExecuteScalar()
        if ($version -lt 8) { throw 'El esquema del sitio es anterior a la version 8. Inicialice esta base antes de publicar Compras.' }
        foreach ($migration in @(@{Version=9;File='009_purchases.sql'},@{Version=10;File='010_purchase_posting.sql'},@{Version=11;File='011_print_designs.sql'},@{Version=12;File='012_cash_out.sql'},@{Version=13;File='013_contacts.sql'},@{Version=14;File='014_categories.sql'},@{Version=15;File='015_warehouses.sql'},@{Version=16;File='016_fix_accents.sql'},@{Version=17;File='017_lots.sql'},@{Version=18;File='018_product_restrictions.sql'},@{Version=19;File='019_app_state.sql'},@{Version=20;File='020_cxc_receipts.sql'},@{Version=21;File='021_cxp_payments.sql'},@{Version=22;File='022_fmg_products.sql'},@{Version=23;File='023_theft_risk.sql'},@{Version=24;File='024_perishables.sql'},@{Version=25;File='025_notices.sql'},@{Version=26;File='026_commercial_notes.sql'},@{Version=27;File='027_pos_sales.sql'},@{Version=28;File='028_pos_returns.sql'},@{Version=29;File='029_pos_closings.sql'},@{Version=30;File='030_dynamic_notices.sql'},@{Version=31;File='031_whatsapp.sql'},@{Version=32;File='032_product_weight.sql'},@{Version=33;File='033_mail_sync_documents.sql'},@{Version=34;File='034_purchase_records.sql'},@{Version=35;File='035_purchase_returns.sql'},@{Version=36;File='036_purchase_cash_outs.sql'},@{Version=37;File='037_purchase_orders.sql'},@{Version=38;File='038_purchase_price_changes.sql'},@{Version=39;File='039_user_directory.sql'},@{Version=40;File='040_cashiers.sql'},@{Version=41;File='041_internal_documents.sql'},@{Version=42;File='042_mail_dispatch.sql'},@{Version=43;File='043_warehouse_codes.sql'},@{Version=44;File='044_warehouse_delete.sql'},@{Version=45;File='045_mail_outlook.sql'},@{Version=46;File='046_inbox_all_xml.sql'},@{Version=47;File='047_mail_sync_folders.sql'},@{Version=48;File='048_product_deleted.sql'},@{Version=49;File='049_supplier_contacts.sql'},@{Version=50;File='050_inbox_source_email.sql'},@{Version=51;File='051_inbox_active.sql'},@{Version=52;File='052_whatsapp_recipients.sql'},@{Version=53;File='053_purchase_service_negative.sql'},@{Version=54;File='054_purchase_attachments.sql'},@{Version=55;File='055_permissions_audit.sql'},@{Version=56;File='056_product_code_optional.sql'})) {
            if ($version -lt $migration.Version) {
                # The .sql files are UTF-8 without BOM; Windows PowerShell 5.1 would read them as ANSI and break accents.
                $cmd.CommandText = Get-Content -LiteralPath (Join-Path $root ('sql\'+$migration.File)) -Raw -Encoding UTF8
                [void]$cmd.ExecuteNonQuery()
            }
        }
        $cmd.CommandText = 'SELECT ISNULL(MAX(Version),0) FROM dbo.POS365_SchemaVersion'
        $version = [int]$cmd.ExecuteScalar()
        if ($version -lt 56) { throw 'La migracion del esquema 56 no ha terminado.' }
        Write-Host "Base del sitio: POS365_DEV | Esquema: $version"
    } finally { $db.Dispose() }
    $wasStarted = (Get-WebAppPoolState -Name $pool).Value -in @('Started','Starting')
    $copyVerified = $false
    try {
        Set-PoolState -Name $pool -Target Stopped
        Write-Host "Pool IIS detenido: $pool"
        # Do not copy the temporary connection settings or replace any private configuration.
        Get-ChildItem -LiteralPath $stage -Force | Where-Object { $_.Name -notlike 'appsettings*' } | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination $dest -Recurse -Force
        }
        $published = Join-Path $dest 'wwwroot\pos-original.html'
        if ((Get-FileHash -LiteralPath $published -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $html -Algorithm SHA256).Hash) {
            throw 'La interfaz publicada no coincide con la compilacion.'
        }
        $copyVerified = $true
        Write-Host 'Compras SQL: interfaz publicada y SHA256 verificado.' -ForegroundColor Green
        # Cargas XML -> Sincronizar cada N minutos runs on a timer inside the site (schema 33):
        # the pool must not stop when nobody uses it, nor recycle on its own every 29 hours.
        Set-ItemProperty "IIS:\AppPools\$pool" -Name processModel.idleTimeout -Value ([TimeSpan]::Zero)
        Set-ItemProperty "IIS:\AppPools\$pool" -Name recycling.periodicRestart.time -Value ([TimeSpan]::Zero)
        Set-ItemProperty "IIS:\AppPools\$pool" -Name startMode -Value 'AlwaysRunning'
        Set-ItemProperty "IIS:\Sites\$Sitio" -Name applicationDefaults.preloadEnabled -Value $true
    } finally {
        if ($copyVerified -or $wasStarted) {
            try {
                Set-PoolState -Name $pool -Target Started
                Write-Host "Pool IIS iniciado y verificado: $pool" -ForegroundColor Green
            } catch {
                if ($copyVerified) { throw }
                Write-Warning ('No fue posible restaurar el pool: ' + $_.Exception.Message)
            }
        }
    }
    # First request: starts the site now so the Cargas XML timer runs without waiting for someone to log in.
    $binding = (Get-WebBinding -Name $Sitio | Select-Object -First 1)
    if ($binding) {
        $port = ($binding.bindingInformation -split ':')[1]
        $scheme = $binding.protocol
        try { [void](Invoke-WebRequest -Uri ($scheme + '://localhost:' + $port + '/login.html') -UseBasicParsing -TimeoutSec 60) } catch { Write-Warning ('El sitio no respondio a la primera visita: ' + $_.Exception.Message) }
    }
    Write-Host 'Inicie sesion como administrador y actualice el navegador con Ctrl+F5.'
    if ($AllowHttpTests) { Write-Warning 'HTTP sin cifrado: solo datos y credenciales desechables, acceso restringido a IP de prueba.' }
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
