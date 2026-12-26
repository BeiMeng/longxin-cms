FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY ["src/Datory/Datory.csproj", "src/Datory/"]
COPY ["src/SSCMS.Web/SSCMS.Web.csproj", "src/SSCMS.Web/"]
COPY ["src/SSCMS.Core/SSCMS.Core.csproj", "src/SSCMS.Core/"]
COPY ["src/SSCMS/SSCMS.csproj", "src/SSCMS/"]
RUN dotnet restore "src/SSCMS.Web/SSCMS.Web.csproj"
COPY ["plugins/Longxin.Publishing/Longxin.Publishing.csproj", "plugins/Longxin.Publishing/"]
COPY ["tools/longxin/migrator/Longxin.Migrator.csproj", "tools/longxin/migrator/"]
RUN dotnet restore "tools/longxin/migrator/Longxin.Migrator.csproj"
COPY src/ ./src/
COPY plugins/Longxin.Publishing/ ./plugins/Longxin.Publishing/
COPY tools/longxin/migrator/*.cs ./tools/longxin/migrator/
COPY tools/longxin/longxin.css tools/longxin/longxin.js ./tools/longxin/
COPY tools/longxin/NativeEditorFields.cs tools/longxin/NativeListTemplates.cs tools/longxin/NativeCatalog.cs tools/longxin/NativePublishing.cs ./tools/longxin/
COPY tools/longxin/templates/*.html ./tools/longxin/templates/
RUN dotnet publish "tools/longxin/migrator/Longxin.Migrator.csproj" \
    -c Release --no-restore -o /opt/longxin-migrator /p:UseAppHost=false
RUN dotnet publish "src/SSCMS.Web/SSCMS.Web.csproj" \
    -c Release --no-restore -o /app/publish /p:UseAppHost=false
# 容器首次启动及升级时，由 InstallUtils 同步后台静态资源到持久化目录。
RUN cp -r /app/publish/wwwroot /app/publish/_wwwroot \
    && date -u +%Y-%m-%dT%H:%M:%SZ > /app/publish/_wwwroot/sitefiles/version.txt

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production
EXPOSE 8080
COPY --from=build /app/publish .
COPY --from=build /opt/longxin-migrator /opt/longxin-migrator
COPY docker/longxin-entrypoint.sh /opt/longxin-entrypoint.sh
ENTRYPOINT ["/bin/sh", "/opt/longxin-entrypoint.sh"]

# docker build -t longxin-cms:latest .
