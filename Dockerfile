FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY ComunicadorInterno.sln ./
COPY src/ComunicadorInterno.Shared/ComunicadorInterno.Shared.csproj src/ComunicadorInterno.Shared/
COPY src/ComunicadorInterno.Server/ComunicadorInterno.Server.csproj src/ComunicadorInterno.Server/
# prisma/migrations referenciado pelo .csproj (CopyToPublishDirectory)
COPY prisma/ prisma/
RUN dotnet restore src/ComunicadorInterno.Server/ComunicadorInterno.Server.csproj
COPY src/ComunicadorInterno.Shared/ src/ComunicadorInterno.Shared/
COPY src/ComunicadorInterno.Server/ src/ComunicadorInterno.Server/
RUN dotnet publish src/ComunicadorInterno.Server/ComunicadorInterno.Server.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
ENV COMUNICADOR_DATA_DIR=/data
ENV COMUNICADOR_MIGRATIONS_DIR=/app/prisma/migrations
EXPOSE 8080
EXPOSE 5051/udp
COPY --from=build /app/publish .
VOLUME ["/data"]
ENTRYPOINT ["dotnet", "ComunicadorInterno.Server.dll"]
