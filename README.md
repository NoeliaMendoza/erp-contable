<p align="center"><img src="docs/assets/orvix-logo.svg" alt="Orvix" height="72"></p>

# Orvix — ERP contable

Base técnica (*foundation*) de un ERP contable SaaS multi-tenant de escritorio para contribuyentes en Ecuador.
Monolito modular **.NET 10 LTS** · **ASP.NET Core** · **PostgreSQL + RLS** · **Avalonia** · **xUnit v3**.

## Estructura

```text
ERP.slnx
src/Backend/
  ERP.Api                       Host HTTP: composición, seguridad transversal, middleware
  ERP.BuildingBlocks            Abstracciones mínimas (ITenantContext, permisos, errores de dominio)
  ERP.Infrastructure            TenantSession, interceptor RLS, DbContext base, caché segregada, SQL RLS estándar
  ERP.Tributario                Validación RUC/cédula, catálogo tributario por vigencia, contratos SRI
  ERP.Modules.Platform          Integrante 1 — Models/ Controllers/ Services/ Dtos/ Validators/ Data/
  ERP.Modules.Accounting(+.Contracts)   Integrante 2
  ERP.Modules.Sales             Integrante 3
  ERP.Modules.Purchases         Integrante 4
  ERP.Modules.Inventory(+.Contracts)    Integrante 5
  ERP.Modules.Reporting         Integrante 6
  ERP.DbMigrator                Aplica migraciones (rol migrator) y semillas ficticias
src/Frontend/
  ERP.Frontend                   Host Avalonia (Shell + Modules/<Modulo>)
  ERP.Frontend.Shared            Cliente HTTP tipado, sesión, MVVM base, tema
tests/  ERP.UnitTests · ERP.IntegrationTests (PostgreSQL real) · ERP.ArchitectureTests
infrastructure/  docker-compose.yml · postgres/init · neon/01-roles.sql · env.example
scripts/  setup-local.ps1 (entorno local) · configurar-neon.ps1 (rama personal Neon)
docs/   arquitectura, seguridad, contratos, git, decisiones, backlog, ecuador/, adr/
```

## Guía de configuración (clonar y ejecutar)

Pensada para Windows 10/11 con PowerShell. Tiempo estimado: 20–30 minutos la primera vez.

Con los requisitos instalados, desde la raíz del repositorio puedes iniciar el entorno **local** completo:

```powershell
powershell -ExecutionPolicy Bypass -File .\run-local.ps1
```

El script inicia Docker Desktop si está cerrado y conserva los contenedores existentes de PostgreSQL y Redis.
Aplica las migraciones, prepara los datos ficticios y abre Orvix cuando la API está lista. Si Windows pide confiar
en el certificado HTTPS de desarrollo, acepta el aviso. Para ejecutar solo la API, agrega `-ApiOnly`.
Al cerrar Orvix, el script detiene la API que haya iniciado y deja PostgreSQL y Redis en ejecución.
Para usar Neon, sigue la opción B y los pasos de ejecución manual de la API y el front.

### Paso 1 — Instalar requisitos (una vez)

| Herramienta | Para qué | Instalación |
|---|---|---|
| Git | Clonar y versionar | `winget install --id Git.Git -e` |
| .NET SDK 10 | Compilar backend y front | `winget install --id Microsoft.DotNet.SDK.10 -e` |
| Docker Desktop | PostgreSQL/Redis locales y pruebas de integración | `winget install --id Docker.DockerDesktop -e` (luego abrirlo) |
| Editor | Programar | Visual Studio 2026, Rider o VS Code (acepte las extensiones recomendadas del repo) |

Verificar en una terminal **nueva**:

```powershell
git --version
dotnet --list-sdks     # debe aparecer una versión 10.0.x
docker info            # no debe dar error (Docker Desktop abierto)
```

Configure su identidad de Git, con el mismo correo de su cuenta de GitHub:

```powershell
git config --global user.name "Su Nombre Apellido"
git config --global user.email "su-correo@ejemplo.com"
```

### Paso 2 — Clonar el repositorio

Primero acepte la invitación al repositorio que llega a su correo de GitHub.

```powershell
git clone https://github.com/NoeliaMendoza/erp-contable.git
cd erp-contable
dotnet build ERP.slnx      # debe terminar sin errores ni advertencias
```

### Paso 3 — Base de datos (elegir una opción)

**Opción A — Local con Docker (recomendada para empezar).** Un solo comando: crea `infrastructure/.env` con contraseñas
aleatorias, levanta PostgreSQL y Redis, guarda las conexiones en User Secrets y carga datos ficticios.

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\setup-local.ps1
```

**Opción B — Su rama personal en Neon (base en la nube del equipo).**
Cada integrante trabaja en **su propia rama** (copia de `development`); nadie comparte base con otro ni toca `production`.

1. **Acepte la invitación de Neon** que llega a su correo. La envía la administradora del proyecto desde
   *Neon → Settings → Project permissions*. Si no le llegó, pídasela.
2. **Pida por mensaje privado** (nunca en GitHub ni en el grupo general) las contraseñas de los usuarios `erp_migrator` y `erp_app`.
3. En [console.neon.tech](https://console.neon.tech) → proyecto **`erp-contable-multitenant`** → **Branches** → **New branch**:
   - Nombre: `dev-<su-nombre>` en minúsculas y sin tildes (ej.: `dev-carlos`).
   - Rama padre (*parent*): **`development`** ⚠️ no `production`.
4. Entre a su rama → **Connect** → copie solo el **host**: el texto que empieza con `ep-` y termina en `.neon.tech`.
   No copie la contraseña ni la cadena completa.
5. En la carpeta del proyecto ejecute (cambie su nombre y el host):

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\configurar-neon.ps1 -Branch dev-<su-nombre> -Endpoint <host-copiado> -Migrate
   ```

   Escriba las dos contraseñas cuando las pida (no se ven al escribir). Debe terminar con
   `Migraciones aplicadas.` y `Semillas de desarrollo cargadas (datos ficticios).`

Si su rama se desordena: Neon → su rama → **Reset from parent**. Más detalle en [docs/neon.md](docs/neon.md).

Puede cambiar entre A y B cuando quiera: cada script reescribe sus User Secrets.

### Paso 4 — Ejecutar la API

```powershell
dotnet dev-certs https --trust                                   # una vez; acepte el aviso
dotnet run --project src/Backend/ERP.Api --launch-profile https  # https://localhost:7180
```

Comprobar en otra terminal:

```powershell
curl.exe https://localhost:7180/health/ready
curl.exe -H "X-Dev-User: carla.contadora@demo.local" https://localhost:7180/api/v1/me
```

La especificación OpenAPI está en `https://localhost:7180/openapi/v1.json`.

### Paso 5 — Front (opcional por ahora)

```powershell
dotnet run --project src/Frontend/ERP.Frontend
```

### Paso 6 — Pruebas

```powershell
dotnet test --solution ERP.slnx    # requiere Docker abierto (crea un PostgreSQL temporal)
```

### Paso 7 — Empezar a trabajar

Lea [la guía de estilo](docs/guia-estilo.md) y [la guía Git](docs/contribucion-git.md), tome su Issue y cree su rama:

```powershell
git switch -c feature/<modulo>-<tarea>
```

### Problemas frecuentes

| Síntoma | Solución |
|---|---|
| `la ejecución de scripts está deshabilitada` | Ejecute los scripts con `powershell -ExecutionPolicy Bypass -File ...` como se muestra arriba |
| `Docker no está en ejecución` / `docker info` falla | Abra Docker Desktop y espere a que diga *Engine running* |
| Puerto 5432 o 6379 ocupado | Cambie `POSTGRES_PORT` / `REDIS_PORT` en `infrastructure/.env` y vuelva a ejecutar `setup-local.ps1` |
| `Falta ConnectionStrings:ErpRuntime` | No se configuró la base: ejecute el Paso 3 |
| Error de certificado HTTPS | `dotnet dev-certs https --clean` y luego `dotnet dev-certs https --trust` |
| `Control de aplicaciones bloqueó este archivo` (0x800711C7) | Smart App Control de Windows; ver la nota más abajo |
| `dotnet --list-sdks` no muestra 10.0.x | Instale el SDK 10 y abra una terminal nueva |

### Configuración manual (sin scripts)

```powershell
Copy-Item infrastructure\env.example infrastructure\.env   # y cambie las contraseñas
docker compose -f infrastructure/docker-compose.yml --env-file infrastructure/.env up -d
dotnet user-secrets set "ConnectionStrings:ErpMigrator" "Host=localhost;Port=5432;Database=erp;Username=erp_migrator;Password=<ERP_MIGRATOR_PASSWORD>" --project src/Backend/ERP.DbMigrator
dotnet user-secrets set "ConnectionStrings:ErpRuntime" "Host=localhost;Port=5432;Database=erp;Username=erp_app;Password=<ERP_APP_PASSWORD>" --project src/Backend/ERP.Api
dotnet user-secrets set "ConnectionStrings:Redis" "localhost:6379" --project src/Backend/ERP.Api
dotnet tool restore
dotnet run --project src/Backend/ERP.DbMigrator -- migrate seed-dev
```

## Datos de prueba

Para revisar las pantallas con operaciones ficticias, inicia Orvix con Docker y ejecuta en otra terminal:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\seed-demo-local.ps1
```

La carga agrega clientes, proveedores, productos, compras, ventas, movimientos de inventario, asientos y una cuenta
bancaria a **Comercial Andina Demo S.A.** en PostgreSQL local. Puedes repetirla sobre la misma base.
Si Orvix ya estaba abierto, vuelve a iniciar sesión como `ana.admin@demo.local` para actualizar el menú de módulos.
También carga una agroveterinaria de ejemplo (productos `AGRO-*`) con lotes por vencer, ventas de los últimos 60 días
y mercadería quieta, para ver el **Asistente anti-pérdidas** en *Inventario*.

### Empresas del equipo para la prueba integral

`seed-dev` crea además una empresa **vacía** por integrante, con todos los módulos activos, los períodos contables
del año abiertos y un usuario administrador propio. La contraseña es la misma de los usuarios de ejemplo
(`Seed:DemoPassword` en User Secrets) y no se versiona. El nombre, la razón social y el RUC son una sugerencia:
cada integrante los cambia a su gusto en *Configuración → Empresa y auditoría*.

| Integrante | Usuario | Empresa sugerida |
|---|---|---|
| Noelia Mendoza | `noelia.mendoza@orvix.local` | Agroveterinaria El Tsáchila |
| Michael Casas | `michael.casas@orvix.local` | Ferretería La Concordia |
| Lisseth Getial | `lisseth.getial@orvix.local` | Distribuidora Colorados del Búa |
| Joel Romero | `joel.romero@orvix.local` | Panadería Valle Hermoso |
| Shadya Reyes | `shadya.reyes@orvix.local` | Servicios Contables Chigüilpe |
| Andy Laglaguano | `andy.laglaguano@orvix.local` | Minimarket Bombolí |

### Orvi, el asistente anti-pérdidas

El panel anti-pérdidas funciona sin configurar nada. El chat con Orvi usa una IA gratuita en la nube
([Groq](https://console.groq.com), modelo `llama-3.3-70b-versatile`, sin tarjeta). Cree una clave gratuita en
console.groq.com y guárdela **solo en su equipo** (nunca en el repositorio ni en el ZIP):

```powershell
dotnet user-secrets set "Assistant:ApiKey" "<su-clave>" --project src/Backend/ERP.Api
```

También sirve la variable de entorno `GROQ_API_KEY`. Sin clave, el chat muestra «Orvi no está configurado».
Detalles en [docs/modulos/asistente-anti-perdidas.md](docs/modulos/asistente-anti-perdidas.md).

Usuarios ficticios. Inician sesión desde el escritorio con la contraseña local `Seed:DemoPassword`
(la genera `setup-local.ps1`; vea [docs/modulos/autenticacion.md](docs/modulos/autenticacion.md)):

| Usuario | Comercial Andina Demo S.A. | Servicios Pacífico Demo |
|---|---|---|
| `ana.admin@demo.local` | Administrador | — |
| `bruno.admin@demo.local` | — | Administrador |
| `carla.contadora@demo.local` | Administrador | Consulta |

Prueba rápida con la API (la cabecera `X-Dev-User` solo funciona en Development; el escritorio usa OIDC):

```powershell
curl.exe -H "X-Dev-User: carla.contadora@demo.local" https://localhost:7180/api/v1/me
curl.exe -H "X-Dev-User: ana.admin@demo.local" -H "X-Tenant-Id: 0195a000-0000-7000-8000-00000000a001" https://localhost:7180/api/v1/tenant/taxpayers
```

## Pruebas

```powershell
dotnet test --solution ERP.slnx          # todas (integración requiere Docker en ejecución)
dotnet test --project tests/ERP.UnitTests
```

Se usa **Microsoft Testing Platform** (configurado en `global.json`), por eso `dotnet test` lleva `--solution`/`--project`.

### Nota: Windows Smart App Control

Si Windows tiene **Smart App Control** activado, puede bloquear DLL compiladas localmente o sin firma
(error `0x800711C7 ... Una directiva de Control de aplicaciones bloqueó este archivo`). Esto ocurrió en el equipo
donde se creó la base (bloqueó `ERP.Modules.Platform.dll` y `Avalonia.Desktop.dll`). Opciones: desactivarlo en
*Seguridad de Windows → Control de aplicaciones y navegador* (decisión personal; revise las implicaciones),
o compilar/probar dentro del contenedor del SDK:

```powershell
docker run --rm -v "${PWD}:/src" -w /src mcr.microsoft.com/dotnet/sdk:10.0 dotnet test --solution ERP.slnx
```

(las pruebas de integración dentro de un contenedor requieren además montar el socket de Docker).

## Migraciones (EF Core)

```powershell
dotnet ef migrations add <Nombre> --project src/Backend/ERP.Modules.<Modulo> --startup-project src/Backend/ERP.DbMigrator --context <Modulo>DbContext --output-dir Data/Migrations
```

Revise el SQL, agregue políticas RLS (`RlsSql.EnableTenantIsolation`) y siga [docs/contribucion-git.md](docs/contribucion-git.md#migraciones).
Neon: [docs/neon.md](docs/neon.md). En su rama `dev-<nombre>` puede migrar libremente; `development` y `production` solo las migra el responsable.

## Documentación

- [Arquitectura y mapa de módulos](docs/arquitectura.md) · [Modelo de datos](docs/modelo-datos.md)
- [Seguridad multi-tenant](docs/seguridad-multitenant.md) · [Contratos entre módulos](docs/contratos-modulos.md)
- [Guía de estilo](docs/guia-estilo.md) · [Guía Git/GitHub](docs/contribucion-git.md) · [Backlog de Issues para 6 integrantes](docs/backlog-issues.md)
- [Decisiones pendientes](docs/decisiones-pendientes.md) · [ADR](docs/adr/)
- Ecuador: [requisitos SRI](docs/ecuador/requisitos-sri.md) · [matriz normativa](docs/ecuador/matriz-normativa.md) · [facturación electrónica](docs/ecuador/facturacion-electronica.md) · [decisiones tributarias pendientes](docs/ecuador/decisiones-tributarias-pendientes.md)
