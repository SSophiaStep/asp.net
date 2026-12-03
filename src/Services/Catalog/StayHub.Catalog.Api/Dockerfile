# =====================================================================
# Лаб. 10: багатоетапний образ catalog-api.
#   build   — образ SDK (~800 МБ) лише компілює;
#   final   — образ ASP.NET Core runtime (~200 МБ) отримує тільки результат dotnet publish.
# Збірка з КОРЕНЯ репозиторію (контекст бачить Directory.Build.props і спільні проєкти):
#   docker build -t catalog-api:v1 -f src/Services/Catalog/StayHub.Catalog.Api/Dockerfile .
# =====================================================================
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# 1) Спершу лише Directory.Build.props і .csproj усіх залежних проєктів → restore окремим шаром.
#    Поки залежності не змінюються, цей шар береться з кешу, і пакети NuGet не завантажуються заново.
COPY ["Directory.Build.props", "./"]
COPY ["src/Services/Catalog/StayHub.Catalog.Api/StayHub.Catalog.Api.csproj", "src/Services/Catalog/StayHub.Catalog.Api/"]
COPY ["src/Services/Catalog/StayHub.Catalog.Bll/StayHub.Catalog.Bll.csproj", "src/Services/Catalog/StayHub.Catalog.Bll/"]
COPY ["src/Services/Catalog/StayHub.Catalog.Dal/StayHub.Catalog.Dal.csproj", "src/Services/Catalog/StayHub.Catalog.Dal/"]
COPY ["src/Services/Catalog/StayHub.Catalog.Domain/StayHub.Catalog.Domain.csproj", "src/Services/Catalog/StayHub.Catalog.Domain/"]
COPY ["src/StayHub.ServiceDefaults/StayHub.ServiceDefaults.csproj", "src/StayHub.ServiceDefaults/"]
COPY ["src/StayHub.Security/StayHub.Security.csproj", "src/StayHub.Security/"]
COPY ["src/StayHub.Messaging/StayHub.Messaging.csproj", "src/StayHub.Messaging/"]
RUN dotnet restore "src/Services/Catalog/StayHub.Catalog.Api/StayHub.Catalog.Api.csproj"

# 2) Потім вихідний код (зміна коду інвалідує лише шари нижче)
COPY ["src/Services/Catalog/", "src/Services/Catalog/"]
COPY ["src/StayHub.ServiceDefaults/", "src/StayHub.ServiceDefaults/"]
COPY ["src/StayHub.Security/", "src/StayHub.Security/"]
COPY ["src/StayHub.Messaging/", "src/StayHub.Messaging/"]
WORKDIR "/src/src/Services/Catalog/StayHub.Catalog.Api"
RUN dotnet build "StayHub.Catalog.Api.csproj" -c Release -o /app/build --no-restore

FROM build AS publish
RUN dotnet publish "StayHub.Catalog.Api.csproj" -c Release -o /app/publish --no-restore /p:UseAppHost=false

# 3) Фінальний образ: лише runtime + опублікований застосунок, непривілейований користувач
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
COPY --from=publish /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "StayHub.Catalog.Api.dll"]
