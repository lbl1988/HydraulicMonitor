# 液压站监控系统 Web 端（Blazor Server）
# 构建：docker build -t hydraulic-monitor .
# 运行：docker run -d -p 8080:8080 -v hydraulic-data:/app/Data --name hydraulic hydraulic-monitor
# 访问：http://服务器IP:8080 （默认账号 admin / Admin@123，首次登录后请修改）

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/HydraulicMonitor.Web/HydraulicMonitor.Web.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .

# 数据库 / 导出 / 归档 / 日志持久化目录
VOLUME ["/app/Data"]
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "HydraulicMonitor.Web.dll"]
