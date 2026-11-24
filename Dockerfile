# syntax=docker/dockerfile:1
# One image for the whole app: ASP.NET Core API serving the Vue frontend from wwwroot (same origin).
# Secrets are NOT baked in — pass OpenAI__ApiKey, Chroma__ApiKey, Chroma__TenantId at run time.

# ─── 1) Build the Vue frontend (VueApp/) ──────────────────────────────────────
FROM node:22-alpine AS web
WORKDIR /src/VueApp
COPY VueApp/package.json VueApp/package-lock.json ./
RUN npm ci
COPY VueApp/ ./
RUN npm run build

# ─── 2) Build and publish the .NET API (WebAPI/) ──────────────────────────────
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS api
WORKDIR /src
COPY WebAPI/WebAPI.csproj WebAPI/
RUN dotnet restore WebAPI/WebAPI.csproj
COPY WebAPI/ WebAPI/
# The frontend comes from stage 1, so skip the csproj's npm build step
RUN dotnet publish WebAPI/WebAPI.csproj -c Release -o /app --no-restore -p:SkipFrontend=true

# ─── 3) Runtime image ─────────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=api /app .
COPY --from=web /src/VueApp/dist ./wwwroot

# Trust X-Forwarded-* from a reverse proxy (Caddy/nginx/cloud load balancer) that terminates HTTPS
ENV ASPNETCORE_FORWARDEDHEADERS_ENABLED=true
# The aspnet image listens on 8080 by default
EXPOSE 8080

# Run as the image's built-in non-root user
USER $APP_UID
ENTRYPOINT ["dotnet", "WebAPI.dll"]
