# Deploying the RAG app

The whole app is one ASP.NET Core site: the API answers `/api/*` and serves the built Vue
frontend from `wwwroot` for everything else (same origin, no CORS).

Secrets are **never** in the repo, the published files or the Docker image. Every
deployment supplies them as settings (`__` stands for `:`):

| Setting            | Required | Example / default |
|--------------------|----------|-------------------|
| `OpenAI__ApiKey`   | yes      | `sk-...`          |
| `Chroma__ApiKey`   | yes      | `ck-...`          |
| `Chroma__TenantId` | yes      | your tenant id    |
| `Chroma__Database` | no       | `Development` (must already exist in Chroma Cloud) |
| `Chroma__CollectionName` | no | `knowledge-base` (created automatically on first ingest) |

After deploying, open `/api/health`. It should show `"status":"ok"`.

---

## Option 1: IIS (Windows Server)

### Quick way: the install script
[deploy/install-iis.ps1](deploy/install-iis.ps1) does all the steps below, and is safe to re-run for updates:
```powershell
dotnet publish WebAPI -c Release -o publish
# in an elevated (Run as administrator) PowerShell, from the repo root:
.\deploy\install-iis.ps1 -PublishPath .\publish -EnvFile .\ragapi.env -Port 8081 -InstallHostingBundle
```
- `-InstallHostingBundle` is only needed the first time (it restarts IIS).
- `-EnvFile` stores the keys in applicationHost.config. Leave it out on updates if the keys haven't changed.
- On updates it takes the site offline with `app_offline.htm` while copying, then brings it back.
- Defaults: site `RagSite`, pool `RagSitePool`, folder `C:\inetpub\RagSite`.

The manual steps follow, for reference or for servers where you can't run the script.

### One-time server setup
1. Install the **ASP.NET Core 10.0 Hosting Bundle** (from dot.net) on the server, then restart IIS:
   ```powershell
   net stop was /y; net start w3svc
   ```
2. Create an **application pool** with *.NET CLR version* = **No Managed Code**.
   Under *Advanced Settings*, set **Idle Time-out** to `0` (or e.g. `120`). Upload sessions are
   kept in memory, and an idle shutdown in the middle of a pipeline run makes users reload their documents.
3. Create the **site** with that pool, a physical path such as `C:\inetpub\RagSite`,
   and an HTTPS binding with your certificate.

### Set the secrets (once, stored outside the site folder)
Run in an elevated prompt, replacing `RagSite` with your site name. The values go into IIS's
`applicationHost.config`, so redeploys don't overwrite them:
```powershell
$appcmd = "$env:windir\system32\inetsrv\appcmd.exe"
& $appcmd set config "RagSite" -section:system.webServer/aspNetCore /+"environmentVariables.[name='OpenAI__ApiKey',value='sk-...']" /commit:apphost
& $appcmd set config "RagSite" -section:system.webServer/aspNetCore /+"environmentVariables.[name='Chroma__ApiKey',value='ck-...']" /commit:apphost
& $appcmd set config "RagSite" -section:system.webServer/aspNetCore /+"environmentVariables.[name='Chroma__TenantId',value='your-tenant-id']" /commit:apphost
```
You can also do this in IIS Manager: site → **Configuration Editor** → `system.webServer/aspNetCore`,
choose **From: ApplicationHost.config `<location path="RagSite">`**, then edit `environmentVariables`.

To change a value later, remove it and add it again (`/-"environmentVariables.[name='OpenAI__ApiKey']"`),
then recycle the app pool.

### Publish and deploy
On a machine with the .NET 10 SDK and Node.js:
```powershell
dotnet publish WebAPI -c Release -o publish
```
This builds the Vue app too and puts it in `publish/wwwroot`. Copy the contents of `publish/` to
the site folder.

When updating a running site, first drop an `app_offline.htm` file into the site folder (IIS stops
the app and serves that page), copy the new files over, then delete `app_offline.htm`.

### Upload limit
Uploads are capped at 30 MB in two places that should match:
`WebAPI/web.config` (`maxAllowedContentLength`) and `Ingestion:MaxUploadMegabytes`.

---

## Option 2: Docker

```powershell
copy ragapi.env.example ragapi.env    # then edit ragapi.env and fill in the keys
docker build -t ragsite:latest .
docker compose up -d
```
Open http://localhost:8080. `ragapi.env` is git-ignored and isn't copied into the image.

To deploy a new version, run the same two commands again: Compose replaces the container.
To stop: `docker compose down`.

`docker compose up --build` can fail on Windows with *"additional privileges requested:
--allow=fs.read=Dockerfile"* (a quirk of Compose's bake builder with Windows paths).
Building with `docker build` first, as above, avoids it.

- **HTTPS:** the container serves plain HTTP on port 8080. Put a reverse proxy (Caddy, nginx,
  Traefik) or your cloud platform's TLS in front. Forwarded headers are already trusted
  (`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` in the Dockerfile).
- **Managed hosting:** the same image runs on Azure Container Apps / App Service for Containers.
  Set the three secrets as the platform's secrets/environment variables instead of `ragapi.env`.
- **One replica:** upload sessions are kept in memory, so run a single container. Running several
  needs a shared session store such as Redis (swap the `ISessionStore` implementation).
- **Logs:** `docker compose logs -f`.

---

## Public demo

A public demo should be read-only and cost-capped. Configure it entirely with settings; no code changes:

1. **Prepare the documents locally**, in their own collection, so everyday work never changes the demo:
   ```powershell
   cd WebAPI
   dotnet user-secrets set "Chroma:CollectionName" "demo-kb"
   dotnet run      # then Rebuild Collection with the demo documents (the profile is generated automatically)
   dotnet user-secrets remove "Chroma:CollectionName"
   ```
2. **On the public host**, set:
   ```
   Demo__Enabled          = true
   Chroma__CollectionName = demo-kb
   OpenAI__ApiKey         = <key from a separate OpenAI project with a monthly budget limit>
   ```
   Optional limits (defaults shown): `Demo__QueriesPerMinutePerVisitor=10`, `Demo__QueriesPerDayPerVisitor=50`,
   `Demo__QueriesPerDayTotal=500`, `Demo__AnswerModel=gpt-4o-mini`.
3. **Behind a reverse proxy or on Azure App Service (Linux)**, also set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`
   so per-visitor limits see real client IPs (the Docker image already sets it).

To update the demo content safely, load the new documents into another collection (e.g. `demo-kb-v2`),
test it locally, then switch `Chroma__CollectionName` on the host and restart.

The OpenAI budget limit is the final safety net: per-visitor limits can be dodged with many IPs,
but the daily cap and the budget limit bound the cost.

---

## Local development
```powershell
cd WebAPI; dotnet run          # API on http://localhost:5080 (secrets from user-secrets)
cd VueApp; npm run dev         # second terminal: Vite on http://localhost:5173, proxies /api to the API
```
