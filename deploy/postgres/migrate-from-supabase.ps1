<#
.SYNOPSIS
    Copies the Mod Organizer data from Supabase to the new Postgres server.

.DESCRIPTION
    Needs only Docker on this PC: pg_dump, pg_restore and psql run from the postgres:17
    image, so nothing has to be installed.

    1. Dumps the public schema from Supabase (the app's tables, nothing of Supabase's own).
    2. Installs pg_trgm on the target in the same schema it had on Supabase, so the
       search indexes in the dump find their operator class again.
    3. Restores the dump without owners and grants.
    4. Runs initdb/20-setup.sql: hands everything to mo_app, switches off RLS.

    Afterwards add each person with add-user.sql.

    Refuses to run against a target that already holds the app's tables: restoring twice
    would duplicate every row.

.PARAMETER Dump
    Instead of -Source: a dump made beforehand (pg_dump --schema=public --format=custom),
    e.g. extracted from a Supabase backup download. Use this when the Supabase project is
    paused or unreachable; the dump and schema lookup steps are skipped.

.PARAMETER TrgmSchema
    With -Dump only: the schema pg_trgm lived in on Supabase. Default public.

.PARAMETER Source
    Supabase connection URI. In Supabase: "Connect" > "Session pooler", with the database
    password filled in. The direct db.<ref>.supabase.co address is IPv6-only on the free
    plan and usually unreachable from Docker. A paused project is unreachable either way;
    use -Dump then.

.PARAMETER Target
    Admin URI of the new server, e.g.
    postgresql://postgres:<admin-passwort>@mods.example.de:5432/modorganizer?sslmode=require
    Special characters in the password must be percent-encoded: # as %23, @ as %40,
    : as %3A, / as %2F. An unencoded # cuts the URI off.

.EXAMPLE
    .\migrate-from-supabase.ps1 `
        -Source 'postgresql://postgres.abcd:<pw>@aws-0-eu-central-1.pooler.supabase.com:5432/postgres' `
        -Target 'postgresql://postgres:<pw>@mods.example.de:5432/modorganizer?sslmode=require'

.EXAMPLE
    .\migrate-from-supabase.ps1 -Dump C:\Users\me\Downloads\modorganizer-public.dump `
        -Target 'postgresql://postgres:<pw>@mods.example.de:5432/modorganizer?sslmode=require'
#>
[CmdletBinding(DefaultParameterSetName = 'Live')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Live')] [string] $Source,
    [Parameter(Mandatory, ParameterSetName = 'Dump')] [string] $Dump,
    [Parameter(ParameterSetName = 'Dump')] [string] $TrgmSchema = 'public',
    [Parameter(Mandatory)] [string] $Target,
    [string] $Image = 'postgres:17'
)

# Not 'Stop': Windows PowerShell turns every line a native program writes to stderr into
# an error, and psql reports harmless NOTICEs there. Exit codes are checked instead.
$ErrorActionPreference = 'Continue'

$work = Join-Path $env:TEMP ("mo-migrate-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'initdb\20-setup.sql') (Join-Path $work 'setup.sql')

function Invoke-Pg([string[]] $PgArgs) {
    # --add-host: a target on this same PC is reachable as host.docker.internal.
    & docker run --rm --add-host=host.docker.internal:host-gateway -v "${work}:/work" $Image @PgArgs
    if ($LASTEXITCODE -ne 0) { throw "Fehlgeschlagen: $($PgArgs -join ' ')" }
}

try {
    # Before anything touches the target: a second restore would duplicate every row.
    $existing = (& docker run --rm --add-host=host.docker.internal:host-gateway $Image psql $Target -At -c `
        "SELECT to_regclass('public.mods') IS NOT NULL" | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Ziel nicht erreichbar (siehe oben). Sonderzeichen im Passwort kodiert? # als %23.' }
    if ($existing -eq 't') {
        throw 'Das Ziel enthält schon App-Tabellen. Abgebrochen, damit nichts doppelt eingespielt wird.'
    }

    if ($PSCmdlet.ParameterSetName -eq 'Dump') {
        Write-Host '1/4  Vorhandenen Dump verwenden ...'
        if (-not (Test-Path $Dump)) { throw "Dump nicht gefunden: $Dump" }
        Copy-Item $Dump (Join-Path $work 'supabase-public.dump')

        Write-Host '2/4  pg_trgm auf dem Ziel einrichten ...'
        $schema = $TrgmSchema
    }
    else {
        Write-Host '1/4  Supabase-Daten sichern ...'
        Invoke-Pg @('pg_dump', $Source, '--schema=public', '--no-owner', '--no-privileges',
                    '--format=custom', '--file=/work/supabase-public.dump')

        Write-Host '2/4  pg_trgm auf dem Ziel einrichten ...'
        $schema = (& docker run --rm $Image psql $Source -At -c `
            "SELECT n.nspname FROM pg_extension e JOIN pg_namespace n ON n.oid = e.extnamespace WHERE e.extname = 'pg_trgm'").Trim()
        if ($LASTEXITCODE -ne 0) { throw 'Konnte das pg_trgm-Schema auf Supabase nicht lesen.' }
        if (-not $schema) { $schema = 'public' }
        Write-Host "     pg_trgm lag auf Supabase in Schema '$schema'"
    }

    # Unquoted on purpose: Windows PowerShell mangles double quotes inside arguments to
    # native programs, so only plain identifiers are accepted here.
    if ($schema -notmatch '^[a-z_][a-z0-9_]*$') { throw "Unerwarteter Schemaname '$schema'." }

    # A fresh server already has pg_trgm in public (initdb/20-setup.sql); move it, it is
    # relocatable and nothing depends on it yet.
    $prep = "SET client_min_messages = warning; CREATE SCHEMA IF NOT EXISTS $schema; CREATE EXTENSION IF NOT EXISTS pg_trgm SCHEMA $schema;" +
            " DO `$`$ BEGIN IF (SELECT extnamespace::regnamespace::text FROM pg_extension WHERE extname = 'pg_trgm') <> '$schema' THEN ALTER EXTENSION pg_trgm SET SCHEMA $schema; END IF; END `$`$;"
    if ($schema -ne 'public') {
        # The app's own SQL names the operator classes unqualified.
        $prep += " DO `$`$ BEGIN EXECUTE format('ALTER DATABASE %I SET search_path = public, $schema', current_database()); END `$`$;"
    }
    Invoke-Pg @('psql', $Target, '-v', 'ON_ERROR_STOP=1', '-c', $prep)

    Write-Host '3/4  Daten einspielen ...'
    # Without --exit-on-error: leftovers that only make sense on Supabase (policies for its
    # roles, triggers on auth.users) fail on their own and are reported, the data still
    # arrives. Check the output for anything else.
    & docker run --rm --add-host=host.docker.internal:host-gateway -v "${work}:/work" $Image `
        pg_restore --dbname=$Target --no-owner --no-privileges /work/supabase-public.dump
    if ($LASTEXITCODE -ne 0) {
        Write-Warning 'pg_restore meldete Fehler (siehe oben). Meist sind das Supabase-Reste wie Policies, die hier nicht gebraucht werden.'
    }

    Write-Host '4/4  Besitzer und Rechte setzen ...'
    Invoke-Pg @('psql', $Target, '-v', 'ON_ERROR_STOP=1', '-f', '/work/setup.sql')
    if ($schema -ne 'public') {
        Invoke-Pg @('psql', $Target, '-v', 'ON_ERROR_STOP=1', '-c', "GRANT USAGE ON SCHEMA $schema TO mo_app;")
    }

    Write-Host ''
    Write-Host 'Fertig. Zum Prüfen:'
    Invoke-Pg @('psql', $Target, '-c',
        'SELECT (SELECT count(*) FROM mods) AS mods, (SELECT count(*) FROM categories) AS kategorien, (SELECT count(*) FROM users) AS benutzer, (SELECT max(version) FROM schema_migrations) AS schema_version')
    Write-Host 'Als Nächstes jede Person mit add-user.sql anlegen (siehe README).'
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
