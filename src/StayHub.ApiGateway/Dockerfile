# =====================================================================
# Лаб. 10: багатоетапний образ API Gateway (YARP).
# Збірка з кореня репозиторію:
#   docker build -t gateway:v1 -f src/StayHub.ApiGateway/Dockerfile .
# =====================================================================
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# 1) .csproj + restore — окремий шар, що кешується
COPY ["Directory.Build.props", "./"]
COPY ["src/StayHub.ApiGateway/StayHub.ApiGateway.csproj", "src/StayHub.ApiGateway/"]
COPY ["src/StayHub.ServiceDefaults/StayHub.ServiceDefaults.csproj", "src/StayHub.ServiceDefaults/"]
COPY ["src/StayHub.Security/StayHub.Security.csproj", "src/StayHub.Security/"]
RUN dotnet restore "src/StayHub.ApiGateway/StayHub.ApiGateway.csproj"

# 2) Код і збірка
COPY ["src/StayHub.ApiGateway/", "src/StayHub.ApiGateway/"]
COPY ["src/StayHub.ServiceDefaults/", "src/StayHub.ServiceDefaults/"]
COPY ["src/StayHub.Security/", "src/StayHub.Security/"]
WORKDIR "/src/src/StayHub.ApiGateway"
RUN dotnet build "StayHub.ApiGateway.csproj" -c Release -o /app/build --no-restore

FROM build AS publish
RUN dotnet publish "StayHub.ApiGateway.csproj" -c Release -o /app/publish --no-restore /p:UseAppHost=false

# 3) Фінальний образ ASP.NET Core runtime; порт 8080
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
COPY --from=publish /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "StayHub.ApiGateway.dll"]
