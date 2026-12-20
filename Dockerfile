FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish BoxieHub/BoxieHub.csproj -c Release -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build --chown=app:app /out .
RUN rm -f appsettings.Development.json && mkdir -p /home/app/.local/share/BoxieHub/DataProtectionKeys && chown -R app:app /home/app
ENV ASPNETCORE_URLS=http://127.0.0.1:8781 \
    ASPNETCORE_ENVIRONMENT=Production \
    HOME=/home/app
USER app
ENTRYPOINT ["/bin/sh","-c","dotnet BoxieHub.dll --migrate=true && exec dotnet BoxieHub.dll"]
