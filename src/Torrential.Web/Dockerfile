# ---------- 0. Runtime base ----------
# VS Container Tools fast-mode debug builds ONLY the stage named "base" (or the
# first stage if none exists), so this must stay first and keep this name — and
# it must be the .NET runtime, not the node frontend stage.
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS base
RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/*
WORKDIR /app
EXPOSE 8080
RUN mkdir -p /app/data /app/torrential

# ---------- 1. Build the Vite frontend ----------
FROM node:20-slim AS frontend
WORKDIR /app
COPY src/torrential-ui-vite/package.json src/torrential-ui-vite/package-lock.json ./
RUN npm ci
COPY src/torrential-ui-vite/ .
ENV VITE_API_BASE_URL=""
RUN npm run build -- --outDir /app/wwwroot

# ---------- 2. Build the .NET backend ----------
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["src/Torrential.Web/Torrential.Web.csproj", "src/Torrential.Web/"]
COPY ["src/Torrential.Extensions.Indexing/Torrential.Extensions.Indexing.csproj", "src/Torrential.Extensions.Indexing/"]
COPY ["src/Torrential.Extensions.SignalR/Torrential.Extensions.SignalR.csproj", "src/Torrential.Extensions.SignalR/"]
COPY ["src/Torrential/Torrential.csproj", "src/Torrential/"]
RUN dotnet restore "./src/Torrential.Web/Torrential.Web.csproj"
COPY . .
# Copy pre-built frontend into wwwroot so the MSBuild ViteBuild target is skipped
COPY --from=frontend /app/wwwroot /src/src/Torrential.Web/wwwroot
WORKDIR "/src/src/Torrential.Web"
RUN dotnet publish "./Torrential.Web.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false /p:SKIP_VITE_BUILD=true

# ---------- 3. Final runtime image ----------
FROM base AS final
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Torrential.Web.dll"]