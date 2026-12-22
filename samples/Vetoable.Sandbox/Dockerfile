# The public sandbox: one image, the .NET host serves the API and the SPA from wwwroot (one origin, no CORS).
# Build from the repository root:  docker build -f samples/Vetoable.Sandbox/Dockerfile -t vetoable-sandbox .
# Run:                             docker run --rm -p 8080:8080 vetoable-sandbox   (then http://localhost:8080/healthz)
#
# Deployment notes:
# - X-Forwarded-For is NOT trusted by default (a container exposed directly would let anyone pick their "IP" for the
#   per-IP cell limit). On Azure Container Apps, where the ingress is the only way in, set the app setting
#   Sandbox__TrustForwardedFor=true.
# - One replica only: cells live in memory and the Data Protection keys (the vsbx cookie) are in memory too, so a second
#   replica could neither find a visitor's cell nor read their cookie. Scale out needs session affinity and shared keys.

# --- the SPA: node builds samples/Vetoable.Sandbox/web, with the library's windows from web/packages (their source) ---
FROM node:22 AS web
WORKDIR /repo/samples/Vetoable.Sandbox/web
COPY samples/Vetoable.Sandbox/web/package*.json ./
RUN npm ci
COPY web/tsconfig.base.json /repo/web/
COPY web/packages/ /repo/web/packages/
COPY openapi/ /repo/openapi/
COPY samples/Vetoable.Sandbox/web/ ./
RUN npm run build

# --- the host: restore and publish (the snippet cut runs here and fails the build if a marker is missing) ---
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY Vetoable.slnx ./
COPY src/ src/
COPY samples/NorthwindOps.Shop/ samples/NorthwindOps.Shop/
COPY samples/Vetoable.Sandbox/ samples/Vetoable.Sandbox/
RUN dotnet publish samples/Vetoable.Sandbox/Vetoable.Sandbox.csproj -c Release -o /app /p:UseAppHost=false
COPY --from=web /repo/samples/Vetoable.Sandbox/web/dist/ /app/wwwroot/

# --- runtime: chiseled (no shell, no package manager), non-root; no SMTP or mail client in the image ---
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Sandbox__Enabled=true \
    DOTNET_gcServer=0
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Vetoable.Sandbox.dll"]
