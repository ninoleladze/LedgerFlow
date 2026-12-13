# One Dockerfile for every service: docker build --build-arg PROJECT=src/Services/Ledger/LedgerFlow.Ledger.Api ...
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first (cached layer) using only the project files.
COPY Directory.Build.props Directory.Packages.props global.json ./
COPY src/BuildingBlocks/LedgerFlow.Contracts/*.csproj src/BuildingBlocks/LedgerFlow.Contracts/
COPY src/BuildingBlocks/LedgerFlow.ServiceDefaults/*.csproj src/BuildingBlocks/LedgerFlow.ServiceDefaults/
COPY src/Services/Ledger/LedgerFlow.Ledger.Api/*.csproj src/Services/Ledger/LedgerFlow.Ledger.Api/
COPY src/Services/Payments/LedgerFlow.Payments.Api/*.csproj src/Services/Payments/LedgerFlow.Payments.Api/
COPY src/Services/Notifications/LedgerFlow.Notifications.Api/*.csproj src/Services/Notifications/LedgerFlow.Notifications.Api/
COPY src/Gateway/LedgerFlow.Gateway/*.csproj src/Gateway/LedgerFlow.Gateway/
ARG PROJECT
RUN dotnet restore ${PROJECT}

COPY src/ src/
RUN dotnet publish ${PROJECT} -c Release --no-restore -o /app /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
ARG ASSEMBLY
ENV ASSEMBLY=${ASSEMBLY} \
    ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["sh", "-c", "exec dotnet ${ASSEMBLY}.dll"]
